using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using {{ProjectName}}.Server.Data;

namespace {{ProjectName}}.Server.DataServices.Identity;

/// <summary>Who is asking: the web portal (which can ask the user for an email) or the mobile callback.</summary>
public enum ExternalLinkMode
{
    Web,
    Mobile,
}

/// <summary>What <see cref="ExternalAccountLinker.ResolveAsync"/> decided for an external login.</summary>
public abstract record ExternalLinkResult
{
    private ExternalLinkResult() { }

    /// <summary>
    /// The login belongs to <paramref name="User"/> (rules 1–3, and rule 4 on mobile). The caller still
    /// applies its own sign-in checks (lockout, confirmed account) before issuing a cookie or token.
    /// </summary>
    public sealed record SignedIn(ApplicationUser User) : ExternalLinkResult;

    /// <summary>
    /// Rule 5: an account with this email exists but the provider did not verify the email, so the
    /// login is neither linked nor used to create an account.
    /// </summary>
    public sealed record Conflict(string Email, string ProviderDisplayName) : ExternalLinkResult;

    /// <summary>Rule 4 on the web: no usable verified email; ask the user for one (scaffold flow).</summary>
    public sealed record NeedsEmail(ExternalLoginInfo Info) : ExternalLinkResult;
}

/// <summary>
/// Lets a host vouch for (or reject) a provider's email. The first non-null answer wins.
/// Generated projects register none; test harnesses register one for their fake provider.
/// </summary>
/// <remarks>
/// Test seam — do not register in production. An implementation that answers <c>true</c> makes the
/// linker trust that email: it links the login to an existing account with that address (rule 2).
/// </remarks>
public interface IExternalVerificationOverride
{
    bool? IsVerified(ExternalLoginInfo info);
}

/// <summary>
/// Raised when Identity refuses a write the linking policy needs, including a lost race with a concurrent
/// first sign-in for the same login that has not linked it yet. Callers show a generic retry message.
/// </summary>
public sealed class ExternalLinkException(string reasonCode)
    : Exception($"The external login could not be linked ({reasonCode}).")
{
    public string ReasonCode { get; } = reasonCode;
}

/// <summary>
/// Decides whether a provider vouched for the email it sent (spec §5.5).
/// </summary>
public static class ExternalEmailVerification
{
    /// <summary>
    /// Claim carrying the provider's verification signal. Apple's handler copies it from the ID token;
    /// the Google registration in Program.cs maps it from the userinfo response.
    /// </summary>
    public const string EmailVerifiedClaimType = "email_verified";

    public static bool IsVerified(ExternalLoginInfo info, IEnumerable<IExternalVerificationOverride> overrides)
    {
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(overrides);

        foreach (var verificationOverride in overrides)
        {
            if (verificationOverride.IsVerified(info) is { } answer)
            {
                return answer;
            }
        }

        switch (info.LoginProvider)
        {
            case "Google":
            case "Apple":
                // A JSON boolean arrives as "true" or "True" depending on the handler; every copy must agree.
                var signals = info.Principal.FindAll(EmailVerifiedClaimType).ToList();
                return signals.Count > 0 &&
                       signals.All(c => string.Equals(c.Value, "true", StringComparison.OrdinalIgnoreCase));

            case "Microsoft":
                // Never trusted: Microsoft accounts expose no verification claim, and trusting their
                // email is the "nOAuth" account-takeover pattern. Link Microsoft from Manage → External logins.
                return false;

            default:
                // Unknown providers are unverified unless an override says otherwise.
                return false;
        }
    }
}

/// <summary>
/// The single account-linking policy shared by the web portal and the mobile callback (spec §5.5):
/// <list type="number">
/// <item>An already-linked login signs in.</item>
/// <item>A verified email matching an existing user is linked to that user — unless that confirmed
/// account has two-factor enabled or is locked out, which is a conflict (the owner links it from Manage → External
/// logins after a full sign-in), so a provider account can never become a way around 2FA or a lockout.</item>
/// <item>A verified email with no match creates a confirmed user.</item>
/// <item>An unverified or missing email with no match: web asks for an email; mobile creates an unconfirmed user
/// whose user name and email are the placeholder <c>{providerKey}@{provider}.invalid</c>, never the unverified address.</item>
/// <item>An unverified email matching an existing user is a conflict: never linked, never created.</item>
/// </list>
/// Two simultaneous first sign-ins with the same login race on the database's unique indexes; the
/// loser returns the winner's account when the winner has already linked it, and otherwise throws
/// <see cref="ExternalLinkException"/> (never a raw database exception).
/// Logs carry reason codes and the provider name only — never tokens, claims or email addresses.
/// </summary>
public sealed class ExternalAccountLinker(
    UserManager<ApplicationUser> users,
    IEnumerable<IExternalVerificationOverride> verificationOverrides,
    ILogger<ExternalAccountLinker> log)
{
    // Identity's answers when another request wrote the same user name, email or login first.
    private static readonly HashSet<string> RaceErrorCodes =
        ["DuplicateUserName", "DuplicateEmail", "LoginAlreadyAssociated", "ConcurrencyFailure"];

    public async Task<ExternalLinkResult> ResolveAsync(ExternalLoginInfo info, ExternalLinkMode mode)
    {
        ArgumentNullException.ThrowIfNull(info);
        var provider = info.LoginProvider;

        // Rule 1: already linked.
        var linked = await users.FindByLoginAsync(info.LoginProvider, info.ProviderKey);
        if (linked is not null)
        {
            Log("already_linked", provider, mode, linked);
            return new ExternalLinkResult.SignedIn(linked);
        }

        var email = info.Principal.FindFirstValue(ClaimTypes.Email)?.Trim();
        if (string.IsNullOrEmpty(email))
        {
            email = null;
        }

        var verified = email is not null && ExternalEmailVerification.IsVerified(info, verificationOverrides);
        var existing = email is null ? null : await users.FindByEmailAsync(email);

        if (existing is not null)
        {
            if (!verified)
            {
                // Rule 5: someone else may own this address. Never link, never create.
                return Conflict("conflict_unverified_email", email!, info, mode, existing);
            }

            // Rule 2 exceptions, for CONFIRMED accounts only: linking now would let the provider account
            // skip the owner's second factor (later sign-ins of a linked login bypass 2FA) or lockout.
            // An unconfirmed account's 2FA or lockout was never proven to belong to the address owner
            // (a squatter can set them), so it is reclaimed below instead, which wipes both.
            if (existing.EmailConfirmed)
            {
                if (users.SupportsUserTwoFactor && await users.GetTwoFactorEnabledAsync(existing))
                {
                    return Conflict("conflict_two_factor_enabled", email!, info, mode, existing);
                }

                if (await users.IsLockedOutAsync(existing))
                {
                    return Conflict("conflict_locked_out", email!, info, mode, existing);
                }
            }

            // Rule 2: the provider proved the address, so this login belongs to the account.
            var owner = await WriteOrJoinWinnerAsync(info, mode, async () =>
            {
                if (!existing.EmailConfirmed)
                {
                    await ReclaimUnconfirmedAccountAsync(existing);
                    Log("reclaimed_unconfirmed_account", provider, mode, existing);
                }

                Ensure(await users.AddLoginAsync(existing, info), "add_login");
                Log("linked_verified_email", provider, mode, existing);
                return existing;
            });
            return new ExternalLinkResult.SignedIn(owner);
        }

        if (verified)
        {
            // Rule 3: new account, confirmed by the provider.
            var created = await WriteOrJoinWinnerAsync(info, mode, async () =>
            {
                var user = await CreateUserAsync(email!, emailConfirmed: true, info);
                Log("created_verified", provider, mode, user);
                return user;
            });
            return new ExternalLinkResult.SignedIn(created);
        }

        // Rule 4: unverified or absent email, no match.
        if (mode == ExternalLinkMode.Web)
        {
            Log("needs_email", provider, mode, user: null);
            return new ExternalLinkResult.NeedsEmail(info);
        }

        // Mobile cannot ask for an email. The account works, but stays unconfirmed under the placeholder
        // {providerKey}@{provider}.invalid - never the unverified provider email (ruling R17). An account
        // stored under someone else's address would squat it: that address's owner could not register,
        // yet could later confirm the account and reset its password while this provider login still
        // signs in to it.
        var mobileUser = await WriteOrJoinWinnerAsync(info, mode, async () =>
        {
            var user = await CreateUserAsync(PlaceholderEmail(info), emailConfirmed: false, info);
            Log("created_placeholder_mobile", provider, mode, user);
            return user;
        });
        return new ExternalLinkResult.SignedIn(mobileUser);
    }

    private ExternalLinkResult Conflict(string outcome, string email, ExternalLoginInfo info, ExternalLinkMode mode, ApplicationUser existing)
    {
        Log(outcome, info.LoginProvider, mode, existing);
        return new ExternalLinkResult.Conflict(email, info.ProviderDisplayName ?? info.LoginProvider);
    }

    /// <summary>
    /// Runs the writes for rules 2–4. If a concurrent request for the same login won the race (a unique
    /// index on the user name or on the login rejected this request's write), the login's owner is
    /// re-read: when the winner has linked it, both requests resolve to the same account.
    /// </summary>
    private async Task<ApplicationUser> WriteOrJoinWinnerAsync(
        ExternalLoginInfo info, ExternalLinkMode mode, Func<Task<ApplicationUser>> write)
    {
        string reason;
        try
        {
            return await write();
        }
        catch (DbUpdateException ex)
        {
            // The failed rows stay tracked by this request's DbContext; detach them so a later
            // SaveChanges in the same request (e.g. the sign-in) does not retry the losing insert.
            foreach (var entry in ex.Entries)
            {
                entry.State = EntityState.Detached;
            }
            reason = "db_unique_violation";
        }
        catch (RaceLostException ex)
        {
            reason = ex.Codes;
        }

        var winner = await users.FindByLoginAsync(info.LoginProvider, info.ProviderKey);
        if (winner is not null)
        {
            Log("joined_concurrent_first_login", info.LoginProvider, mode, winner);
            return winner;
        }

        log.LogWarning("External login linking lost a concurrent write ({Reason}) and no linked account exists yet.", reason);
        throw new ExternalLinkException($"concurrent_first_login:{reason}");
    }

    /// <summary>
    /// An unconfirmed account whose address a provider has just verified may have been registered
    /// by someone else ("pre-account takeover"): its password, other logins, 2FA setup and lockout were never
    /// proven to belong to the address owner, so they are removed before the verified login is linked.
    /// </summary>
    private async Task ReclaimUnconfirmedAccountAsync(ApplicationUser user)
    {
        if (await users.HasPasswordAsync(user))
        {
            Ensure(await users.RemovePasswordAsync(user), "reclaim_remove_password");
        }

        foreach (var login in await users.GetLoginsAsync(user))
        {
            Ensure(await users.RemoveLoginAsync(user, login.LoginProvider, login.ProviderKey), "reclaim_remove_login");
        }

        if (users.SupportsUserTwoFactor)
        {
            Ensure(await users.SetTwoFactorEnabledAsync(user, false), "reclaim_disable_2fa");
        }

        if (users.SupportsUserAuthenticatorKey)
        {
            Ensure(await users.ResetAuthenticatorKeyAsync(user), "reclaim_reset_authenticator");
        }

        if (users.SupportsUserTwoFactorRecoveryCodes)
        {
            // Generating zero codes replaces the stored set with an empty one.
            await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 0);
        }

        if (users.SupportsUserLockout)
        {
            // A lockout earned by failed password attempts on credentials that are being removed.
            Ensure(await users.SetLockoutEndDateAsync(user, null), "reclaim_clear_lockout");
            Ensure(await users.ResetAccessFailedCountAsync(user), "reclaim_reset_access_failed");
        }

        user.EmailConfirmed = true;
        Ensure(await users.UpdateAsync(user), "reclaim_confirm_email");

        // Invalidates any cookie or refresh token issued to the previous holder.
        Ensure(await users.UpdateSecurityStampAsync(user), "reclaim_security_stamp");
    }

    private async Task<ApplicationUser> CreateUserAsync(string email, bool emailConfirmed, ExternalLoginInfo info)
    {
        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = emailConfirmed,
        };

        Ensure(await users.CreateAsync(user), "create_user");
        Ensure(await users.AddLoginAsync(user, info), "add_login");
        return user;
    }

    /// <summary><c>{providerKey}@{provider}.invalid</c>, restricted to characters Identity accepts in a user name.</summary>
    private static string PlaceholderEmail(ExternalLoginInfo info) =>
        $"{UserNameSafe(info.ProviderKey)}@{UserNameSafe(info.LoginProvider).ToLowerInvariant()}.invalid";

    private static string UserNameSafe(string value) =>
        new(value.Select(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '.' or '_' ? ch : '-').ToArray());

    private void Ensure(IdentityResult result, string step)
    {
        if (result.Succeeded)
        {
            return;
        }

        // Error codes only: Identity's descriptions embed the user name (an email address).
        var codes = string.Join(",", result.Errors.Select(e => e.Code));
        if (result.Errors.Any(e => RaceErrorCodes.Contains(e.Code)))
        {
            // Another request wrote first; WriteOrJoinWinnerAsync decides what this one returns.
            throw new RaceLostException($"{step}:{codes}");
        }

        log.LogWarning("External login linking failed at {Step} with {ErrorCodes}.", step, codes);
        throw new ExternalLinkException($"{step}:{codes}");
    }

    private void Log(string outcome, string provider, ExternalLinkMode mode, ApplicationUser? user) =>
        log.LogInformation("External login {Outcome} for provider {Provider} ({Mode}), user {UserId}.",
            outcome, provider, mode, user?.Id ?? "-");

    private sealed class RaceLostException(string codes) : Exception(codes)
    {
        public string Codes { get; } = codes;
    }
}
