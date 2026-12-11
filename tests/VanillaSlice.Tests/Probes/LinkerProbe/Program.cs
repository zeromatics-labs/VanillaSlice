// Test asset, NOT compiled into VanillaSlice.Tests (see <Compile Remove="Probes\**" />).
// ExternalAccountLinkerPolicyTests copies this file into a throwaway console project next to a
// generated "LinkProbe" solution, so it runs the GENERATED ExternalAccountLinker against a real
// ASP.NET Core Identity store (EF Core + SQLite). One scenario per process: `LinkerProbe <scenario>`.
// Exit 0 = pass, 1 = assertion failed, 2 = unknown scenario.

using System.Security.Claims;
using LinkProbe.Server.Data;
using LinkProbe.Server.DataServices.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

const string Secret = "SECRET-ACCESS-TOKEN-a1b2c3";

if (args.Length != 1)
{
    Console.Error.WriteLine("usage: LinkerProbe <scenario>");
    return 2;
}

var scenarios = new Dictionary<string, Func<Probe, Task>>(StringComparer.Ordinal)
{
    // Rule 1: an already-linked login signs in, whatever its email claims say.
    ["rule1_linked_login_signs_in"] = async p =>
    {
        var user = await p.CreateUserAsync("linked@example.test", confirmed: true);
        await p.Users.AddLoginAsync(user, new UserLoginInfo("Microsoft", "ms-1", "Microsoft"));
        var r = await p.ResolveAsync(Info("Microsoft", "ms-1", "someone-else@example.test", null), ExternalLinkMode.Web);
        p.Expect(r is ExternalLinkResult.SignedIn s && s.User.Id == user.Id, $"expected SignedIn(existing), got {r}");
    },

    // Rule 2: verified email matching an existing (confirmed) user links and signs in.
    ["rule2_verified_google_links_existing_user"] = async p =>
    {
        var user = await p.CreateUserAsync("alice@example.test", confirmed: true, password: true);
        var r = await p.ResolveAsync(Info("Google", "g-1", "Alice@Example.test", "true"), ExternalLinkMode.Web);
        p.Expect(r is ExternalLinkResult.SignedIn s && s.User.Id == user.Id, $"expected SignedIn(alice), got {r}");
        await p.ExpectLoginsAsync(user, "Google:g-1");
        var reloaded = await p.ReloadAsync(user);
        p.Expect(await p.Users.HasPasswordAsync(reloaded), "a confirmed account keeps its password");
        await p.ExpectUserCountAsync(1);
    },

    // Rule 2 for Apple, whose id_token claim arrives as a JSON boolean ("True" once stringified).
    ["rule2_verified_apple_links_existing_user"] = async p =>
    {
        var user = await p.CreateUserAsync("relay@privaterelay.appleid.com", confirmed: true);
        var r = await p.ResolveAsync(Info("Apple", "001.apple", "relay@privaterelay.appleid.com", "True"), ExternalLinkMode.Mobile);
        p.Expect(r is ExternalLinkResult.SignedIn s && s.User.Id == user.Id, $"expected SignedIn(existing), got {r}");
        await p.ExpectLoginsAsync(user, "Apple:001.apple");
    },

    // Rule 2 hardening: an UNCONFIRMED account matching a verified email may have been pre-registered
    // by someone else. The verified login reclaims it: password and other logins are removed.
    ["rule2_verified_email_reclaims_unconfirmed_account"] = async p =>
    {
        var squatter = await p.CreateUserAsync("victim@example.test", confirmed: false, password: true);
        await p.Users.AddLoginAsync(squatter, new UserLoginInfo("Microsoft", "attacker-ms", "Microsoft"));
        var r = await p.ResolveAsync(Info("Google", "g-victim", "victim@example.test", "true"), ExternalLinkMode.Web);
        p.Expect(r is ExternalLinkResult.SignedIn s && s.User.Id == squatter.Id, $"expected SignedIn, got {r}");
        var user = await p.ReloadAsync(squatter);
        p.Expect(user.EmailConfirmed, "email is confirmed by the verified provider");
        p.Expect(!await p.Users.HasPasswordAsync(user), "the unproven password must be removed");
        await p.ExpectLoginsAsync(user, "Google:g-victim");
    },

    // Rule 3: verified email with no match creates a confirmed user, linked.
    ["rule3_verified_email_creates_confirmed_user"] = async p =>
    {
        var r = await p.ResolveAsync(Info("Google", "g-new", "new@example.test", "true"), ExternalLinkMode.Web);
        p.Expect(r is ExternalLinkResult.SignedIn, $"expected SignedIn, got {r}");
        var user = ((ExternalLinkResult.SignedIn)r).User;
        var stored = await p.Users.FindByEmailAsync("new@example.test");
        p.Expect(stored is not null && stored.Id == user.Id, "user stored under the provider email");
        p.Expect(stored!.EmailConfirmed, "EmailConfirmed must be true");
        p.Expect(!await p.Users.HasPasswordAsync(stored), "no password is set");
        await p.ExpectLoginsAsync(stored, "Google:g-new");
    },

    // Rule 3 via the test-harness override (Task 7 registers one for its fake provider).
    ["rule3_override_verifies_custom_provider"] = async p =>
    {
        var r = await p.ResolveAsync(Info("Fake", "f-1", "fake@example.test", null), ExternalLinkMode.Mobile,
            new FixedOverride(true));
        p.Expect(r is ExternalLinkResult.SignedIn s && s.User.EmailConfirmed, $"expected SignedIn(confirmed), got {r}");
    },

    // Rule 4 (web): unverified email, no match -> NeedsEmail; nothing is created.
    ["rule4_web_unverified_needs_email"] = async p =>
    {
        var info = Info("Microsoft", "ms-2", "nobody@example.test", null);
        var r = await p.ResolveAsync(info, ExternalLinkMode.Web);
        p.Expect(r is ExternalLinkResult.NeedsEmail n && ReferenceEquals(n.Info, info), $"expected NeedsEmail, got {r}");
        await p.ExpectUserCountAsync(0);
    },

    ["rule4_web_google_unverified_flag_needs_email"] = async p =>
    {
        var r = await p.ResolveAsync(Info("Google", "g-2", "unverified@example.test", "false"), ExternalLinkMode.Web);
        p.Expect(r is ExternalLinkResult.NeedsEmail, $"expected NeedsEmail, got {r}");
        await p.ExpectUserCountAsync(0);
    },

    ["rule4_web_no_email_needs_email"] = async p =>
    {
        var r = await p.ResolveAsync(Info("Google", "g-3", null, null), ExternalLinkMode.Web);
        p.Expect(r is ExternalLinkResult.NeedsEmail, $"expected NeedsEmail, got {r}");
        await p.ExpectUserCountAsync(0);
    },

    // Rule 4 (mobile), ruling R17: an unverified email creates an unconfirmed user under the placeholder
    // {providerKey}@{provider}.invalid - never under the unverified address - and signs in.
    ["rule4_mobile_unverified_creates_unconfirmed_user"] = async p =>
    {
        var r = await p.ResolveAsync(Info("Microsoft", "ms-3", "mobile@example.test", null), ExternalLinkMode.Mobile);
        p.Expect(r is ExternalLinkResult.SignedIn, $"expected SignedIn, got {r}");
        var user = ((ExternalLinkResult.SignedIn)r).User;
        p.Expect(user.Email == "ms-3@microsoft.invalid", $"expected placeholder email, got {user.Email}");
        p.Expect(user.UserName == "ms-3@microsoft.invalid", $"expected placeholder user name, got {user.UserName}");
        p.Expect(!user.EmailConfirmed, "EmailConfirmed must be false");
        await p.ExpectUsersWithEmailAsync("mobile@example.test", 0);
        await p.ExpectLoginsAsync(user, "Microsoft:ms-3");
    },

    // R17: the nOAuth squat. An unverified mobile sign-in claiming x@y.test (e.g. an Entra account whose
    // unverified "mail" is someone else's address) must not create any account under that address, so its
    // owner can still register it and no confirmation or reset flow can hand the attacker's login an account.
    ["rule4_mobile_unverified_email_is_never_stored"] = async p =>
    {
        foreach (var (provider, key, verifiedClaim) in new[] { ("Microsoft", "entra-attacker", (string?)null), ("Google", "g-unverified", "false"), ("GitHub", "gh-unverified", "true") })
        {
            var r = await p.ResolveAsync(Info(provider, key, "x@y.test", verifiedClaim), ExternalLinkMode.Mobile);
            p.Expect(r is ExternalLinkResult.SignedIn { User.EmailConfirmed: false }, $"{provider}: expected SignedIn(unconfirmed), got {r}");
            p.Expect(await p.Users.FindByEmailAsync("x@y.test") is null, $"{provider}: a user was stored with Email x@y.test");
            p.Expect(await p.Users.FindByNameAsync("x@y.test") is null, $"{provider}: a user was stored with UserName x@y.test");
            await p.ExpectUsersWithEmailAsync("x@y.test", 0);
        }
        await p.ExpectUserCountAsync(3);

        // The address's owner can still register it.
        var owner = await p.CreateUserAsync("x@y.test", confirmed: false, password: true);
        await p.ExpectLoginsAsync(owner);
    },

    // Rule 4 (mobile): no email -> placeholder {providerKey}@{provider}.invalid.
    ["rule4_mobile_no_email_uses_placeholder"] = async p =>
    {
        var r = await p.ResolveAsync(Info("Apple", "001.xyz", null, null), ExternalLinkMode.Mobile);
        p.Expect(r is ExternalLinkResult.SignedIn, $"expected SignedIn, got {r}");
        var user = ((ExternalLinkResult.SignedIn)r).User;
        p.Expect(user.Email == "001.xyz@apple.invalid", $"expected placeholder email, got {user.Email}");
        p.Expect(!user.EmailConfirmed, "EmailConfirmed must be false");
        await p.ExpectLoginsAsync(user, "Apple:001.xyz");
    },

    // Rule 5: unverified email matching an existing user -> Conflict; never link, never create.
    ["rule5_web_unverified_match_conflicts"] = async p =>
    {
        var user = await p.CreateUserAsync("bob@example.test", confirmed: true, password: true);
        var r = await p.ResolveAsync(Info("Microsoft", "ms-4", "bob@example.test", null), ExternalLinkMode.Web);
        p.Expect(r is ExternalLinkResult.Conflict { Email: "bob@example.test", ProviderDisplayName: "Microsoft" },
            $"expected Conflict(bob, Microsoft), got {r}");
        await p.ExpectLoginsAsync(user);
        await p.ExpectUserCountAsync(1);
    },

    ["rule5_mobile_unverified_match_conflicts"] = async p =>
    {
        var user = await p.CreateUserAsync("carol@example.test", confirmed: false);
        var r = await p.ResolveAsync(Info("Google", "g-4", "carol@example.test", "false"), ExternalLinkMode.Mobile);
        p.Expect(r is ExternalLinkResult.Conflict, $"expected Conflict, got {r}");
        await p.ExpectLoginsAsync(user);
        await p.ExpectUserCountAsync(1);
    },

    // Microsoft is never trusted, even if a claim says otherwise (nOAuth).
    ["microsoft_email_verified_claim_is_ignored"] = async p =>
    {
        var user = await p.CreateUserAsync("dave@example.test", confirmed: true);
        var r = await p.ResolveAsync(Info("Microsoft", "ms-5", "dave@example.test", "true"), ExternalLinkMode.Web);
        p.Expect(r is ExternalLinkResult.Conflict, $"expected Conflict, got {r}");
        await p.ExpectLoginsAsync(user);
    },

    // Unknown providers are unverified unless an override says otherwise.
    ["unknown_provider_is_unverified"] = async p =>
    {
        await p.CreateUserAsync("erin@example.test", confirmed: true);
        var r = await p.ResolveAsync(Info("GitHub", "gh-1", "erin@example.test", "true"), ExternalLinkMode.Web);
        p.Expect(r is ExternalLinkResult.Conflict, $"expected Conflict, got {r}");
    },

    // The first non-null override wins, including a denial.
    ["override_can_deny_verification"] = async p =>
    {
        var user = await p.CreateUserAsync("frank@example.test", confirmed: true);
        var r = await p.ResolveAsync(Info("Google", "g-5", "frank@example.test", "true"), ExternalLinkMode.Web,
            new FixedOverride(null), new FixedOverride(false), new FixedOverride(true));
        p.Expect(r is ExternalLinkResult.Conflict, $"expected Conflict, got {r}");
        await p.ExpectLoginsAsync(user);
    },

    // R13: a verified email must not auto-link an account protected by two-factor; otherwise the next
    // sign-in (already-linked fast path, which bypasses 2FA) would skip the second factor for good.
    ["rule2_two_factor_account_conflicts"] = async p =>
    {
        var user = await p.CreateUserAsync("tfa@example.test", confirmed: true, password: true);
        p.Expect((await p.Users.SetTwoFactorEnabledAsync(user, true)).Succeeded, "enable 2FA");
        var info = Info("Google", "g-tfa", "tfa@example.test", "true");
        foreach (var mode in new[] { ExternalLinkMode.Web, ExternalLinkMode.Web, ExternalLinkMode.Mobile })
        {
            var r = await p.ResolveAsync(info, mode);
            p.Expect(r is ExternalLinkResult.Conflict { ProviderDisplayName: "Google" }, $"{mode}: expected Conflict, got {r}");
            await p.ExpectLoginsAsync(user);
        }
        await p.ExpectLoginRowCountAsync(0);
    },

    // R13: likewise for a locked-out account.
    ["rule2_locked_out_account_conflicts"] = async p =>
    {
        var user = await p.CreateUserAsync("locked@example.test", confirmed: true, password: true);
        p.Expect((await p.Users.SetLockoutEnabledAsync(user, true)).Succeeded, "enable lockout");
        p.Expect((await p.Users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddHours(1))).Succeeded, "lock out");
        var info = Info("Apple", "001.locked", "locked@example.test", "true");
        foreach (var mode in new[] { ExternalLinkMode.Web, ExternalLinkMode.Web, ExternalLinkMode.Mobile })
        {
            var r = await p.ResolveAsync(info, mode);
            p.Expect(r is ExternalLinkResult.Conflict, $"{mode}: expected Conflict, got {r}");
            await p.ExpectLoginsAsync(user);
        }
        await p.ExpectLoginRowCountAsync(0);
    },

    // R13a: an UNCONFIRMED account's 2FA was never proven to belong to the address owner (a squatter
    // signed in on mobile can enable it), so a verified email reclaims the account instead of Conflict.
    ["rule2_unconfirmed_two_factor_account_is_reclaimed"] = async p =>
    {
        var squatter = await p.CreateUserAsync("squat2fa@example.test", confirmed: false, password: true);
        p.Expect((await p.Users.AddLoginAsync(squatter, new UserLoginInfo("Microsoft", "squatter-ms", "Microsoft"))).Succeeded, "seed login");
        p.Expect((await p.Users.SetTwoFactorEnabledAsync(squatter, true)).Succeeded, "enable 2FA");
        p.Expect((await p.Users.ResetAuthenticatorKeyAsync(squatter)).Succeeded, "authenticator key");
        p.Expect((await p.Users.GenerateNewTwoFactorRecoveryCodesAsync(squatter, 5))?.Count() == 5, "recovery codes");
        var stampBefore = (await p.ReloadAsync(squatter)).SecurityStamp;

        var r = await p.ResolveAsync(Info("Google", "g-owner-2fa", "squat2fa@example.test", "true"), ExternalLinkMode.Web);
        p.Expect(r is ExternalLinkResult.SignedIn s && s.User.Id == squatter.Id, $"expected SignedIn(reclaimed), got {r}");

        var user = await p.ReloadAsync(squatter);
        p.Expect(user.EmailConfirmed, "email confirmed by the verified provider");
        p.Expect(!await p.Users.HasPasswordAsync(user), "the squatter's password must be removed");
        p.Expect(!await p.Users.GetTwoFactorEnabledAsync(user), "2FA must be disabled");
        p.Expect(await p.Users.CountRecoveryCodesAsync(user) == 0, "recovery codes must be cleared");
        p.Expect(user.SecurityStamp != stampBefore, "the security stamp must change");
        await p.ExpectLoginsAsync(user, "Google:g-owner-2fa");
    },

    // R13a: likewise for an unconfirmed account with an active lockout; the lockout is cleared too.
    ["rule2_unconfirmed_locked_out_account_is_reclaimed"] = async p =>
    {
        var squatter = await p.CreateUserAsync("squatlock@example.test", confirmed: false, password: true);
        p.Expect((await p.Users.AddLoginAsync(squatter, new UserLoginInfo("Microsoft", "squatter-ms-2", "Microsoft"))).Succeeded, "seed login");
        p.Expect((await p.Users.SetLockoutEnabledAsync(squatter, true)).Succeeded, "enable lockout");
        p.Expect((await p.Users.AccessFailedAsync(squatter)).Succeeded, "failed attempt");
        p.Expect((await p.Users.SetLockoutEndDateAsync(squatter, DateTimeOffset.UtcNow.AddHours(1))).Succeeded, "lock out");
        var stampBefore = (await p.ReloadAsync(squatter)).SecurityStamp;

        var r = await p.ResolveAsync(Info("Apple", "001.owner-lock", "squatlock@example.test", "true"), ExternalLinkMode.Mobile);
        p.Expect(r is ExternalLinkResult.SignedIn s && s.User.Id == squatter.Id, $"expected SignedIn(reclaimed), got {r}");

        var user = await p.ReloadAsync(squatter);
        p.Expect(user.EmailConfirmed, "email confirmed by the verified provider");
        p.Expect(!await p.Users.IsLockedOutAsync(user), "the lockout must be cleared");
        p.Expect(await p.Users.GetAccessFailedCountAsync(user) == 0, "failed-attempt count must be reset");
        p.Expect(!await p.Users.HasPasswordAsync(user), "the squatter's password must be removed");
        p.Expect(user.SecurityStamp != stampBefore, "the security stamp must change");
        await p.ExpectLoginsAsync(user, "Apple:001.owner-lock");
    },

    // Concurrency, real: two first sign-ins for the same new login run at the same time in separate
    // scopes (separate DbContexts and connections). Each must return SignedIn or throw
    // ExternalLinkException - nothing else - and exactly one user and one login row may exist.
    ["concurrent_first_login_real"] = async p =>
    {
        const int Rounds = 20;
        int bothSignedIn = 0, oneLinkException = 0;
        for (var i = 0; i < Rounds; i++)
        {
            var email = $"race{i}@example.test";
            var info = Info("Google", $"g-race-{i}", email, "true");
            var mode = i % 2 == 0 ? ExternalLinkMode.Web : ExternalLinkMode.Mobile;
            using var gate = new ManualResetEventSlim(false);
            var calls = Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
            {
                gate.Wait();
                try { return (Result: await p.ResolveAsync(info, mode), Error: (ExternalLinkException?)null); }
                catch (ExternalLinkException ex) { return (Result: (ExternalLinkResult?)null, Error: ex); }
            })).ToArray();
            gate.Set();
            var outcomes = await Task.WhenAll(calls);

            var signedIn = outcomes.Where(o => o.Result is ExternalLinkResult.SignedIn).Select(o => ((ExternalLinkResult.SignedIn)o.Result!).User.Id).ToList();
            p.Expect(signedIn.Count >= 1, $"round {i}: no call signed in ({string.Join("; ", outcomes.Select(o => o.Error?.ReasonCode ?? o.Result?.GetType().Name))})");
            p.Expect(signedIn.Distinct().Count() == 1, $"round {i}: the calls signed in to different users");
            p.Expect(outcomes.All(o => o.Result is ExternalLinkResult.SignedIn || o.Error is not null), $"round {i}: unexpected result");
            await p.ExpectUsersWithEmailAsync(email, 1);
            await p.ExpectLoginRowCountAsync(i + 1);
            if (signedIn.Count == 2) bothSignedIn++; else oneLinkException++;
        }
        Console.WriteLine($"  concurrent rounds: {Rounds}, both signed in: {bothSignedIn}, one ExternalLinkException: {oneLinkException}");
    },

    // Concurrency, deterministic (test seam): the winner finishes create+link inside this request's
    // check-then-insert window and this request's INSERT then hits the unique user-name index
    // (DbUpdateException). The loser returns the winner's account, and its DbContext stays usable.
    ["race_create_db_conflict_joins_linked_winner"] = async p =>
    {
        var info = Info("Google", "g-race-db", "racedb@example.test", "true");
        var hook = new RaceHook { BypassChecks = true, BeforeCreate = () => p.ResolveAsync(info, ExternalLinkMode.Web) };
        var r = await p.ResolveRacingAsync(info, ExternalLinkMode.Web, hook, async (users, result) =>
        {
            // A later SaveChanges in the same request must not retry the losing INSERT.
            var user = ((ExternalLinkResult.SignedIn)result).User;
            p.Expect((await users.UpdateSecurityStampAsync(user)).Succeeded, "the request's DbContext must remain usable");
        });
        p.Expect(r is ExternalLinkResult.SignedIn, $"expected SignedIn, got {r}");
        p.Expect(hook.Fired, "the race seam did not fire");
        await p.ExpectUsersWithEmailAsync("racedb@example.test", 1);
        await p.ExpectLoginRowCountAsync(1);
    },

    // Same window, but Identity's own duplicate check sees the winner first (failed IdentityResult).
    ["race_create_duplicate_result_joins_linked_winner"] = async p =>
    {
        var info = Info("Apple", "001.race-dup", "racedup@example.test", "true");
        var hook = new RaceHook { BypassChecks = false, BeforeCreate = () => p.ResolveAsync(info, ExternalLinkMode.Mobile) };
        var r = await p.ResolveRacingAsync(info, ExternalLinkMode.Mobile, hook);
        p.Expect(r is ExternalLinkResult.SignedIn, $"expected SignedIn, got {r}");
        p.Expect(hook.Fired, "the race seam did not fire");
        await p.ExpectUsersWithEmailAsync("racedup@example.test", 1);
        await p.ExpectLoginRowCountAsync(1);
    },

    // Rule 2 race: the winner links the login to the existing user just before this request does.
    ["race_add_login_joins_linked_winner"] = async p =>
    {
        await p.CreateUserAsync("racelink@example.test", confirmed: true);
        var info = Info("Google", "g-race-link", "racelink@example.test", "true");
        var hook = new RaceHook { BypassChecks = true, BeforeAddLogin = () => p.ResolveAsync(info, ExternalLinkMode.Web) };
        var r = await p.ResolveRacingAsync(info, ExternalLinkMode.Web, hook);
        p.Expect(r is ExternalLinkResult.SignedIn, $"expected SignedIn, got {r}");
        p.Expect(hook.Fired, "the race seam did not fire");
        await p.ExpectLoginRowCountAsync(1);
    },

    // The winner has created the user but not linked the login yet: the loser cannot name an owner,
    // so it throws ExternalLinkException (callers show a retry message) - never a raw DbUpdateException.
    ["race_lost_before_winner_links_throws_link_exception"] = async p =>
    {
        var info = Info("Google", "g-race-early", "raceearly@example.test", "true");
        var hook = new RaceHook { BypassChecks = true, BeforeCreate = () => p.CreateUserAsync("raceearly@example.test", confirmed: true) };
        try
        {
            var r = await p.ResolveRacingAsync(info, ExternalLinkMode.Web, hook);
            p.Expect(false, $"expected ExternalLinkException, got {r}");
        }
        catch (ExternalLinkException ex)
        {
            p.Expect(ex.ReasonCode.StartsWith("concurrent_first_login", StringComparison.Ordinal), $"reason code: {ex.ReasonCode}");
        }
        p.Expect(hook.Fired, "the race seam did not fire");
        await p.ExpectUsersWithEmailAsync("raceearly@example.test", 1);
        await p.ExpectLoginRowCountAsync(0);
    },
};

var name = args[0];
if (!scenarios.TryGetValue(name, out var run))
{
    Console.Error.WriteLine($"unknown scenario '{name}'. Known: {string.Join(", ", scenarios.Keys)}");
    return 2;
}

var dbPath = Path.Combine(Path.GetTempPath(), $"linkprobe-{Guid.NewGuid():N}.db");
var logs = new ListLoggerProvider();
try
{
    var probe = new Probe(dbPath, logs);
    await probe.InitializeAsync();
    await run(probe);

    // No log line may carry a token or the user's email (reason codes only).
    foreach (var line in logs.Lines)
    {
        probe.Expect(!line.Contains(Secret, StringComparison.Ordinal), $"a log line contains a token: {line}");
        probe.Expect(!line.Contains("@example.test", StringComparison.OrdinalIgnoreCase)
                     && !line.Contains("@privaterelay", StringComparison.OrdinalIgnoreCase),
            $"a log line contains an email address: {line}");
    }

    Console.WriteLine($"PASS {name}");
    foreach (var line in logs.Lines) Console.WriteLine($"  log: {line}");
    return 0;
}
catch (ProbeFailure ex)
{
    Console.Error.WriteLine($"FAIL {name}: {ex.Message}");
    foreach (var line in logs.Lines) Console.Error.WriteLine($"  log: {line}");
    return 1;
}
finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    try { File.Delete(dbPath); } catch { /* best effort */ }
}

static ExternalLoginInfo Info(string provider, string key, string? email, string? emailVerified)
{
    var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, key) };
    if (email is not null) claims.Add(new Claim(ClaimTypes.Email, email));
    if (emailVerified is not null) claims.Add(new Claim("email_verified", emailVerified));
    var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, provider));
    return new ExternalLoginInfo(principal, provider, key, provider)
    {
        AuthenticationTokens = [new AuthenticationToken { Name = "access_token", Value = Secret }],
    };
}

sealed class Probe(string dbPath, ListLoggerProvider logs)
{
    private ServiceProvider _root = null!;
    private IServiceScope _scope = null!;

    public UserManager<ApplicationUser> Users => _scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

    public async Task InitializeAsync()
    {
        _root = Build([]);
        using var scope = _root.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
        _scope = _root.CreateScope();
    }

    private ServiceProvider Build(IExternalVerificationOverride[] overrides, Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        services.AddDbContext<AppDbContext>(o => o.UseSqlite($"Data Source={dbPath};Pooling=False"));
        services.AddIdentityCore<ApplicationUser>(o => o.SignIn.RequireConfirmedAccount = true)
            .AddEntityFrameworkStores<AppDbContext>();
        foreach (var o in overrides) services.AddSingleton(o);
        services.AddScoped<ExternalAccountLinker>();
        configure?.Invoke(services);
        return services.BuildServiceProvider(validateScopes: true);
    }

    /// <summary>
    /// Resolves with <see cref="RacingUserManager"/> (the test seam) in place of UserManager, then runs
    /// <paramref name="after"/> in the same scope, i.e. with the same DbContext the linker used.
    /// </summary>
    public async Task<ExternalLinkResult> ResolveRacingAsync(ExternalLoginInfo info, ExternalLinkMode mode, RaceHook hook,
        Func<UserManager<ApplicationUser>, ExternalLinkResult, Task>? after = null)
    {
        await using var root = Build([], s =>
        {
            s.AddSingleton(hook);
            s.AddScoped<UserManager<ApplicationUser>, RacingUserManager>();
        });
        using var scope = root.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<ExternalAccountLinker>().ResolveAsync(info, mode);
        if (after is not null)
            await after(scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(), result);
        return result;
    }

    public async Task ExpectLoginRowCountAsync(int expected)
    {
        await using var db = NewDb();
        var count = await db.UserLogins.CountAsync();
        Expect(count == expected, $"expected {expected} AspNetUserLogins row(s), found {count}");
    }

    public async Task ExpectUsersWithEmailAsync(string email, int expected)
    {
        await using var db = NewDb();
        var normalized = email.ToUpperInvariant();
        var count = await db.Users.CountAsync(u => u.NormalizedEmail == normalized);
        Expect(count == expected, $"expected {expected} user(s) with the email, found {count}");
    }

    private AppDbContext NewDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={dbPath};Pooling=False").Options);

    public async Task<ApplicationUser> CreateUserAsync(string email, bool confirmed, bool password = false)
    {
        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = confirmed };
        var result = password ? await Users.CreateAsync(user, "Passw0rd!") : await Users.CreateAsync(user);
        Expect(result.Succeeded, $"seed user failed: {string.Join(",", result.Errors.Select(e => e.Code))}");
        return user;
    }

    /// <summary>Resolves in a fresh scope (a fresh DbContext), as a real request would.</summary>
    public async Task<ExternalLinkResult> ResolveAsync(ExternalLoginInfo info, ExternalLinkMode mode,
        params IExternalVerificationOverride[] overrides)
    {
        await using var root = Build(overrides);
        using var scope = root.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ExternalAccountLinker>().ResolveAsync(info, mode);
    }

    public async Task<ApplicationUser> ReloadAsync(ApplicationUser user)
    {
        _scope.Dispose();
        _scope = _root.CreateScope();
        return (await Users.FindByIdAsync(user.Id))!;
    }

    public async Task ExpectLoginsAsync(ApplicationUser user, params string[] expected)
    {
        var fresh = await ReloadAsync(user);
        var actual = (await Users.GetLoginsAsync(fresh)).Select(l => $"{l.LoginProvider}:{l.ProviderKey}").Order().ToArray();
        Expect(actual.SequenceEqual(expected.Order()),
            $"logins: expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}]");
    }

    public async Task ExpectUserCountAsync(int expected)
    {
        _scope.Dispose();
        _scope = _root.CreateScope();
        var count = await Users.Users.CountAsync();
        Expect(count == expected, $"expected {expected} user(s), found {count}");
    }

    public void Expect(bool condition, string message)
    {
        if (!condition) throw new ProbeFailure(message);
    }
}

/// <summary>Test seam: what the "winner" request does inside this request's check-then-write window.</summary>
sealed class RaceHook
{
    public Func<Task>? BeforeCreate { get; set; }
    public Func<Task>? BeforeAddLogin { get; set; }
    /// <summary>Skip Identity's own duplicate checks so the write reaches the database's unique indexes.</summary>
    public bool BypassChecks { get; set; }
    public bool Fired { get; set; }
}

/// <summary>
/// UserManager whose CreateAsync/AddLoginAsync first let a concurrent "winner" run to completion,
/// reproducing the window between the linker's lookups and its writes.
/// </summary>
sealed class RacingUserManager(
    RaceHook hook,
    IUserStore<ApplicationUser> store,
    Microsoft.Extensions.Options.IOptions<IdentityOptions> optionsAccessor,
    IPasswordHasher<ApplicationUser> passwordHasher,
    IEnumerable<IUserValidator<ApplicationUser>> userValidators,
    IEnumerable<IPasswordValidator<ApplicationUser>> passwordValidators,
    ILookupNormalizer keyNormalizer,
    IdentityErrorDescriber errors,
    IServiceProvider services,
    ILogger<UserManager<ApplicationUser>> logger)
    : UserManager<ApplicationUser>(store, optionsAccessor, passwordHasher, userValidators, passwordValidators,
        keyNormalizer, errors, services, logger)
{
    public override async Task<IdentityResult> CreateAsync(ApplicationUser user)
    {
        if (hook.BeforeCreate is { } winner)
        {
            hook.BeforeCreate = null;
            hook.Fired = true;
            await winner();
        }
        if (!hook.BypassChecks) return await base.CreateAsync(user);

        // What base.CreateAsync does, minus the validators' duplicate check.
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        await UpdateNormalizedUserNameAsync(user);
        await UpdateNormalizedEmailAsync(user);
        return await Store.CreateAsync(user, CancellationToken);
    }

    public override async Task<IdentityResult> AddLoginAsync(ApplicationUser user, UserLoginInfo login)
    {
        if (hook.BeforeAddLogin is { } winner)
        {
            hook.BeforeAddLogin = null;
            hook.Fired = true;
            await winner();
        }
        if (!hook.BypassChecks) return await base.AddLoginAsync(user, login);

        // What base.AddLoginAsync does, minus its "already associated" lookup.
        await ((IUserLoginStore<ApplicationUser>)Store).AddLoginAsync(user, login, CancellationToken);
        return await UpdateUserAsync(user);
    }
}

sealed class FixedOverride(bool? answer) : IExternalVerificationOverride
{
    public bool? IsVerified(ExternalLoginInfo info) => answer;
}

sealed class ProbeFailure(string message) : Exception(message);

sealed class ListLoggerProvider : ILoggerProvider
{
    private readonly List<string> _lines = [];
    public IReadOnlyList<string> Lines { get { lock (_lines) return _lines.ToArray(); } }
    public ILogger CreateLogger(string categoryName) => new ListLogger(this, categoryName);
    public void Dispose() { }

    private sealed class ListLogger(ListLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!category.Contains("ExternalAccountLinker", StringComparison.Ordinal)) return;
            lock (owner._lines) owner._lines.Add($"{logLevel} {category}: {formatter(state, exception)}");
        }
    }
}
