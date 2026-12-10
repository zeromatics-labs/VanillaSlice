using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using {{ProjectName}}.Server.Data;
using {{ProjectName}}.Server.DataServices.Identity;

namespace {{ProjectName}}.WebAPI.Identity;

/// <summary>
/// Social sign-in for the mobile apps (spec §5.4): the system browser runs the provider flow against
/// this API, which hands the app a one-time code on its custom-scheme callback; the app trades the code
/// plus its PKCE verifier for the same bearer tokens <c>/identity/login</c> returns.
/// <list type="number">
/// <item><c>GET external/{provider}?redirect_uri=…&amp;code_challenge=…</c> — validates the provider and
/// the redirect, stores both values in the (data-protected) authentication properties, and challenges.</item>
/// <item><c>GET external/callback</c> — reads the external identity, applies the shared linking policy
/// (<see cref="ExternalAccountLinker"/>), and redirects to the app with <c>?code=…</c> or <c>?error=…</c>.</item>
/// <item><c>POST external/exchange</c> — <c>{ code, codeVerifier }</c>: redeems the code once, checks
/// PKCE (S256), and signs in with the bearer scheme.</item>
/// </list>
/// Tokens are only ever in the exchange response body: never in a URL, a redirect or a log line.
/// Every rejected request gets the same empty 400; the reason is logged at Warning.
/// </summary>
public static class IdentityExternalEndpoints
{
    /// <summary>Body of <c>POST external/exchange</c>.</summary>
    public sealed record ExchangeRequest(string Code, string CodeVerifier);

    private const string CallbackEndpointName = "IdentityExternalLoginCallback";

    // AuthenticationProperties items: protected by the remote handler's state and then by the external
    // cookie, so the callback reads back exactly what the start request validated.
    private const string RedirectUriItem = "mobile_redirect_uri";
    private const string CodeChallengeItem = "mobile_code_challenge";

    /// <summary>Base64url(SHA-256) without padding is always 43 characters.</summary>
    private const int S256ChallengeLength = 43;

    /// <summary>
    /// The <c>OnRemoteFailure</c> handler for every provider registered on this host. A provider-side
    /// failure (the user denied consent, the provider returned an error, the state was invalid) would
    /// otherwise throw into a 500 page inside the system browser, which never returns to the app. WebAPI's
    /// external schemes serve only the mobile flow, so the browser goes back to the app with
    /// <c>?error=sign_in_failed</c>. Only the reason code and the provider are logged: the failure's message
    /// can carry the provider's raw response.
    /// </summary>
    public static Func<RemoteFailureContext, Task> RemoteFailureToApp(string allowedRedirectUri)
    {
        EnsureAbsolute(allowedRedirectUri);
        var target = QueryHelpers.AddQueryString(allowedRedirectUri, "error", "sign_in_failed");
        return context =>
        {
            Logger(context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()).LogWarning(
                "Mobile external sign-in ended with {Error} ({Reason}) for provider {Provider}.",
                "sign_in_failed", "remote_failure", context.Scheme.Name);
            context.Response.Redirect(target);
            context.HandleResponse();
            return Task.CompletedTask;
        };
    }

    public static IEndpointRouteBuilder MapExternalIdentityEndpoints(this IEndpointRouteBuilder identityGroup, string allowedRedirectUri)
    {
        ArgumentNullException.ThrowIfNull(identityGroup);
        EnsureAbsolute(allowedRedirectUri);

        identityGroup.MapGet("external/{provider}", async (string provider, HttpContext context,
            SignInManager<ApplicationUser> signInManager, LinkGenerator links, ILoggerFactory loggers) =>
        {
            var log = Logger(loggers);
            var query = context.Request.Query;

            // Only schemes registered as external providers (configured keys); never Identity's own
            // cookie or bearer schemes. Scheme names are compared ordinally, as ASP.NET Core does.
            var scheme = (await signInManager.GetExternalAuthenticationSchemesAsync())
                .FirstOrDefault(s => string.Equals(s.Name, provider, StringComparison.Ordinal));
            if (scheme is null)
            {
                return Reject(log, "unknown_provider");
            }

            // Allow-list of one, exact ordinal match: no prefix, case or path normalization.
            if (query["redirect_uri"] is not { Count: 1 } redirectUri ||
                !string.Equals(redirectUri[0], allowedRedirectUri, StringComparison.Ordinal))
            {
                return Reject(log, "bad_redirect");
            }

            if (query["code_challenge"] is not { Count: 1 } challenge || !IsS256Challenge(challenge[0]) ||
                (query.ContainsKey("code_challenge_method") &&
                 !(query["code_challenge_method"] is { Count: 1 } method && string.Equals(method[0], "S256", StringComparison.Ordinal))))
            {
                return Reject(log, "bad_challenge");
            }

            var callback = links.GetPathByName(context, CallbackEndpointName)
                ?? throw new InvalidOperationException("The external sign-in callback endpoint is not mapped.");
            var properties = signInManager.ConfigureExternalAuthenticationProperties(scheme.Name, callback);
            properties.Items[RedirectUriItem] = allowedRedirectUri;
            properties.Items[CodeChallengeItem] = challenge[0];
            return Results.Challenge(properties, [scheme.Name]);
        }).AllowAnonymous();

        identityGroup.MapGet("external/callback", async (HttpContext context,
            SignInManager<ApplicationUser> signInManager, UserManager<ApplicationUser> users,
            ExternalAccountLinker linker, ExternalLoginCodeStore codes, ILoggerFactory loggers) =>
        {
            var log = Logger(loggers);
            var info = await signInManager.GetExternalLoginInfoAsync();

            // The external cookie has done its job, whatever happens next.
            await context.SignOutAsync(IdentityConstants.ExternalScheme);

            if (info is null)
            {
                return Reject(log, "no_external_info");
            }

            // Re-check the redirect from server-protected state; the query is never consulted, and the
            // redirect below goes to the configured value itself.
            var items = info.AuthenticationProperties?.Items;
            if (items is null ||
                !items.TryGetValue(RedirectUriItem, out var storedRedirect) ||
                !string.Equals(storedRedirect, allowedRedirectUri, StringComparison.Ordinal))
            {
                return Reject(log, "bad_redirect");
            }

            if (!items.TryGetValue(CodeChallengeItem, out var challenge) || !IsS256Challenge(challenge))
            {
                return Reject(log, "bad_challenge");
            }

            ExternalLinkResult link;
            try
            {
                link = await linker.ResolveAsync(info, ExternalLinkMode.Mobile);
            }
            catch (ExternalLinkException ex)
            {
                return RedirectWithError("sign_in_failed", ex.ReasonCode);
            }

            switch (link)
            {
                case ExternalLinkResult.SignedIn { User: var user }:
                    // Mobile has no second-factor or lockout UI: such accounts get no code (rule 1's
                    // already-linked logins included). Rule 4 deliberately signs in unconfirmed accounts.
                    if (await users.IsLockedOutAsync(user))
                    {
                        return RedirectWithError("sign_in_not_allowed", "locked_out");
                    }

                    if (users.SupportsUserTwoFactor && await users.GetTwoFactorEnabledAsync(user))
                    {
                        return RedirectWithError("sign_in_not_allowed", "two_factor_enabled");
                    }

                    var code = await codes.IssueAsync(user.Id, challenge!);
                    log.LogInformation("Mobile external sign-in issued a one-time code for user {UserId} ({Provider}).",
                        user.Id, info.LoginProvider);
                    return RedirectToApp(QueryHelpers.AddQueryString(allowedRedirectUri, "code", code));

                case ExternalLinkResult.Conflict:
                    return RedirectWithError("account_exists", "account_exists");

                default:
                    // NeedsEmail is a web-only outcome; the linker never returns it in mobile mode.
                    return RedirectWithError("sign_in_failed", "unexpected_link_result");
            }

            IResult RedirectWithError(string error, string reason)
            {
                log.LogWarning("Mobile external sign-in ended with {Error} ({Reason}).", error, reason);
                return RedirectToApp(QueryHelpers.AddQueryString(allowedRedirectUri, "error", error));
            }

            // Not Results.Redirect: RedirectHttpResult logs its destination at Information, and this
            // destination carries the one-time code. HttpResponse.Redirect logs nothing.
            IResult RedirectToApp(string destination)
            {
                context.Response.Redirect(destination);
                return Results.Empty;
            }
        }).AllowAnonymous().WithName(CallbackEndpointName);

        identityGroup.MapPost("external/exchange", async (HttpContext context,
            SignInManager<ApplicationUser> signInManager, UserManager<ApplicationUser> users,
            ExternalLoginCodeStore codes, ILoggerFactory loggers) =>
        {
            var log = Logger(loggers);
            var request = await ReadExchangeRequestAsync(context);
            if (request is not { Code.Length: > 0 })
            {
                return Reject(log, "code_invalid");
            }

            // Consumed before the verifier is checked: a wrong verifier burns the code.
            var redeemed = await codes.RedeemAsync(request.Code);
            if (redeemed is not { } entry)
            {
                return Reject(log, "code_invalid");
            }

            if (!PkceMatches(request.CodeVerifier, entry.CodeChallenge))
            {
                return Reject(log, "pkce_mismatch");
            }

            var user = await users.FindByIdAsync(entry.UserId);
            if (user is null)
            {
                return Reject(log, "code_invalid");
            }

            // The account may have changed in the code's lifetime.
            if (await users.IsLockedOutAsync(user) ||
                (users.SupportsUserTwoFactor && await users.GetTwoFactorEnabledAsync(user)))
            {
                return Reject(log, "sign_in_not_allowed");
            }

            // The bearer handler writes the AccessTokenResponse body, exactly as /identity/login does.
            signInManager.AuthenticationScheme = IdentityConstants.BearerScheme;
            await signInManager.SignInAsync(user, isPersistent: false);
            return Results.Empty;
        }).AllowAnonymous().Produces<AccessTokenResponse>();

        return identityGroup;
    }

    private static void EnsureAbsolute(string allowedRedirectUri)
    {
        if (!Uri.TryCreate(allowedRedirectUri, UriKind.Absolute, out _))
        {
            throw new ArgumentException("The mobile redirect URI must be an absolute URI such as myapp.auth://auth.", nameof(allowedRedirectUri));
        }
    }

    private static ILogger Logger(ILoggerFactory loggers) =>
        loggers.CreateLogger(typeof(IdentityExternalEndpoints).FullName!);

    private static IResult Reject(ILogger log, string reason)
    {
        log.LogWarning("Mobile external sign-in request rejected: {Reason}.", reason);
        return Results.BadRequest();
    }

    /// <summary>Parses the exchange body; any malformed request is <c>null</c> (a 400), never an exception.</summary>
    private static async Task<ExchangeRequest?> ReadExchangeRequestAsync(HttpContext context)
    {
        if (!context.Request.HasJsonContentType())
        {
            return null;
        }

        try
        {
            return await context.Request.ReadFromJsonAsync<ExchangeRequest>(context.RequestAborted);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (BadHttpRequestException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            // A JSON content type whose charset names no known encoding.
            return null;
        }
    }

    private static bool IsS256Challenge(string? challenge) =>
        challenge is { Length: S256ChallengeLength } && challenge.All(ExternalLoginCodeStore.IsBase64UrlChar);

    /// <summary>RFC 7636 S256: BASE64URL(SHA256(ASCII(code_verifier))) == code_challenge, in constant time.</summary>
    private static bool PkceMatches(string? verifier, string challenge)
    {
        // RFC 7636 §4.1: 43–128 unreserved characters.
        if (verifier is not { Length: >= 43 and <= 128 } ||
            !verifier.All(ch => ExternalLoginCodeStore.IsBase64UrlChar(ch) || ch is '.' or '~'))
        {
            return false;
        }

        var computed = Encoding.ASCII.GetBytes(Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
        var expected = Encoding.ASCII.GetBytes(challenge);
        return computed.Length == expected.Length && CryptographicOperations.FixedTimeEquals(computed, expected);
    }
}
