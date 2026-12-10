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

    // Rule 4 (mobile): create an unconfirmed user with the provider email and sign in.
    ["rule4_mobile_unverified_creates_unconfirmed_user"] = async p =>
    {
        var r = await p.ResolveAsync(Info("Microsoft", "ms-3", "mobile@example.test", null), ExternalLinkMode.Mobile);
        p.Expect(r is ExternalLinkResult.SignedIn, $"expected SignedIn, got {r}");
        var stored = await p.Users.FindByEmailAsync("mobile@example.test");
        p.Expect(stored is not null && !stored.EmailConfirmed, "EmailConfirmed must be false");
        await p.ExpectLoginsAsync(stored!, "Microsoft:ms-3");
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

    private ServiceProvider Build(IExternalVerificationOverride[] overrides)
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        services.AddDbContext<AppDbContext>(o => o.UseSqlite($"Data Source={dbPath};Pooling=False"));
        services.AddIdentityCore<ApplicationUser>(o => o.SignIn.RequireConfirmedAccount = true)
            .AddEntityFrameworkStores<AppDbContext>();
        foreach (var o in overrides) services.AddSingleton(o);
        services.AddScoped<ExternalAccountLinker>();
        return services.BuildServiceProvider(validateScopes: true);
    }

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
