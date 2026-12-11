using System.Security.Cryptography;
using System.Text;

namespace {{ProjectName}}.ClientShared.Identity;

/// <summary>
/// Social sign-in for the MAUI apps: system browser to the API's /identity/external/{provider},
/// back to <c>{callbackScheme}://auth</c> with a one-time code, then a PKCE exchange for the
/// standard Identity token response. Tokens and the code are never logged or shown.
/// </summary>
public sealed class ExternalLoginClient
{
    private readonly IExternalBrowserAuthenticator _browser;
    private readonly IdentityClient _identity;
    private readonly Uri _apiBase;
    private readonly string _callbackScheme;
    private readonly HttpMessageHandler? _precheckHandler;

    /// <param name="precheckHandler">
    /// Handler for the configured-provider pre-check. Test seam — do not pass one in production: the
    /// default handler is what disables redirects for the pre-check.
    /// </param>
    public ExternalLoginClient(
        IExternalBrowserAuthenticator browser, IdentityClient identity, Uri apiBase, string callbackScheme,
        HttpMessageHandler? precheckHandler = null)
    {
        _browser = browser;
        _identity = identity;
        _apiBase = apiBase;
        _callbackScheme = callbackScheme;
        _precheckHandler = precheckHandler;
    }

    public async Task<IdentityResultDto> SignInAsync(string provider, CancellationToken ct = default)
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

        var callback = new Uri($"{_callbackScheme}://auth");
        var start = new Uri(_apiBase,
            $"{HttpClientHelper.IdentityBasePath}/external/{Uri.EscapeDataString(provider)}" +
            $"?redirect_uri={Uri.EscapeDataString(callback.OriginalString)}&code_challenge={challenge}");

        // The system browser would just show an empty 400 page and never return to the app, so ask
        // the server first. The endpoint is a plain GET route (HEAD is not mapped), so this is a GET
        // with redirects off: a 302 means the provider is configured, a 400 means it is not.
        var precheck = await PrecheckAsync(start, ct);
        if (precheck is not null) return precheck;

        Uri? returned;
        try
        {
            returned = await _browser.AuthenticateAsync(start, callback, ct);
        }
        catch (OperationCanceledException)
        {
            returned = null;
        }

        // The user closed the browser: not an error, nothing to show.
        if (returned is null) return new IdentityResultDto(false, null);

        if (!string.Equals(returned.Scheme, callback.Scheme, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(returned.Host, callback.Host, StringComparison.OrdinalIgnoreCase))
        {
            return new IdentityResultDto(false, ExternalLoginMessages.SignInFailed);
        }

        var query = ParseQuery(returned.Query);
        if (query.TryGetValue("error", out var error))
        {
            return new IdentityResultDto(false, error switch
            {
                "account_exists" => ExternalLoginMessages.AccountExists(provider),
                "sign_in_not_allowed" => ExternalLoginMessages.SignInNotAllowed,
                _ => ExternalLoginMessages.SignInFailed,
            });
        }

        if (!query.TryGetValue("code", out var code) || string.IsNullOrEmpty(code))
        {
            return new IdentityResultDto(false, ExternalLoginMessages.SignInFailed);
        }

        return await _identity.ExchangeExternalCodeAsync(code, verifier);
    }

    private async Task<IdentityResultDto?> PrecheckAsync(Uri start, CancellationToken ct)
    {
        try
        {
            using var handler = _precheckHandler is null
                ? new HttpClientHandler { AllowAutoRedirect = false }
                : null;
            using var http = _precheckHandler is null
                ? new HttpClient(handler!, disposeHandler: false)
                : new HttpClient(_precheckHandler, disposeHandler: false);
            using var response = await http.GetAsync(start, HttpCompletionOption.ResponseHeadersRead, ct);
            return response.StatusCode == System.Net.HttpStatusCode.BadRequest
                ? new IdentityResultDto(false, ExternalLoginMessages.NotConfigured)
                : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new IdentityResultDto(false, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new IdentityResultDto(false, IdentityClient.OfflineError);
        }
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            var key = Uri.UnescapeDataString((eq < 0 ? pair : pair[..eq]).Replace('+', ' '));
            var value = eq < 0 ? string.Empty : Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
            result.TryAdd(key, value);
        }
        return result;
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
