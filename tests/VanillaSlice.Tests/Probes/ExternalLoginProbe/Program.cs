// Test asset, NOT compiled into VanillaSlice.Tests (see <Compile Remove="Probes\**" />).
// ExternalLoginClientTests copies this file into a throwaway console project next to the GENERATED
// ClientShared Identity sources (ExternalLoginClient, IdentityClient, ...), so it runs the real
// generated client against fake browsers and fake servers. `ExternalLoginProbe <scenario>`;
// exit 0 = pass, 1 = assertion failed, 2 = unknown scenario.

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ExtProbe.ClientShared.Identity;
using ExtProbe.Framework;

if (args.Length != 1)
{
    Console.Error.WriteLine("usage: ExternalLoginProbe <scenario>");
    return 2;
}

var scenarios = new Dictionary<string, Func<Task>>(StringComparer.Ordinal)
{
    // Review Focus 3: the user closes the system browser mid-flow.
    ["user_cancels_browser"] = async () =>
    {
        var h = new Harness { Browser = (_, _) => Task.FromResult<Uri?>(null) };
        var result = await h.Client.SignInAsync("Google");
        Check(!result.Succeeded, "cancel must not succeed");
        Check(result.Error is null, $"cancel must carry no message, got '{result.Error}'");
        Check(h.BrowserCalls == 1, "browser opened once");
        Check(h.ExchangeCalls == 0, "no exchange after cancel");
        Check(h.Storage.Values.Count == 0, "no tokens stored");
    },
    ["browser_task_canceled_is_a_cancel"] = async () =>
    {
        var h = new Harness { Browser = (_, _) => throw new TaskCanceledException() };
        var result = await h.Client.SignInAsync("Google");
        Check(!result.Succeeded && result.Error is null, "TaskCanceledException from the browser is a silent cancel");
    },
    ["not_configured_precheck_400"] = async () =>
    {
        var h = new Harness { PrecheckStatus = HttpStatusCode.BadRequest };
        var result = await h.Client.SignInAsync("Microsoft");
        Check(!result.Succeeded && result.Error == "This sign-in option isn't configured on the server.", $"got '{result.Error}'");
        Check(h.BrowserCalls == 0, "the browser must not open when the provider is not configured");
    },
    ["account_exists"] = async () =>
    {
        var h = new Harness { Browser = (_, _) => Task.FromResult<Uri?>(new Uri("extprobe.auth://auth?error=account_exists")) };
        var result = await h.Client.SignInAsync("Google");
        Check(!result.Succeeded && result.Error ==
            "An account with this email already exists. Sign in with your password, then add Google under Manage → External logins.", $"got '{result.Error}'");
    },
    ["sign_in_not_allowed"] = async () =>
    {
        var h = new Harness { Browser = (_, _) => Task.FromResult<Uri?>(new Uri("extprobe.auth://auth?error=sign_in_not_allowed")) };
        var result = await h.Client.SignInAsync("Google");
        Check(!result.Succeeded && result.Error ==
            "This account can't use social sign-in in the app. Sign in with your email and password.", $"got '{result.Error}'");
    },
    ["unknown_error_and_missing_code_are_generic"] = async () =>
    {
        foreach (var callback in new[] { "extprobe.auth://auth?error=sign_in_failed", "extprobe.auth://auth?error=weird", "extprobe.auth://auth", "other.scheme://auth?code=x" })
        {
            var h = new Harness { Browser = (_, _) => Task.FromResult<Uri?>(new Uri(callback)) };
            var result = await h.Client.SignInAsync("Google");
            Check(!result.Succeeded && result.Error == "Sign-in didn't complete. Please try again.", $"{callback} -> '{result.Error}'");
            Check(h.ExchangeCalls == 0, $"{callback} must not reach the exchange");
        }
    },
    ["success_exchanges_code_with_matching_pkce_and_stores_tokens"] = async () =>
    {
        Uri? start = null;
        var h = new Harness
        {
            Browser = (s, _) => { start = s; return Task.FromResult<Uri?>(new Uri("extprobe.auth://auth?code=one-time-code")); },
        };
        var result = await h.Client.SignInAsync("Google");
        Check(result.Succeeded && result.Error is null, $"success expected, got '{result.Error}'");
        Check(start is not null, "browser got a start URI");

        var query = start!.Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        Check(start.AbsolutePath == "/identity/external/Google", $"start path was {start.AbsolutePath}");
        Check(query["redirect_uri"] == "extprobe.auth://auth", $"redirect_uri was {query["redirect_uri"]}");
        Check(query["code_challenge"].Length == 43, "challenge must be 43 chars");

        using var body = JsonDocument.Parse(h.ExchangeBody!);
        Check(body.RootElement.GetProperty("code").GetString() == "one-time-code", "code posted");
        var verifier = body.RootElement.GetProperty("codeVerifier").GetString()!;
        Check(verifier.Length == 43 && verifier.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'), "verifier is 43 base64url chars");
        var expected = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Check(expected == query["code_challenge"], "challenge must be S256(verifier)");

        Check(h.Storage.Values.ContainsKey("identity_access_token") && h.Storage.Values["identity_access_token"] == "access-1", "access token stored");
        Check(h.Storage.Values.ContainsKey("identity_refresh_token"), "refresh token stored");
    },
    ["failed_exchange_is_generic"] = async () =>
    {
        var h = new Harness
        {
            ExchangeStatus = HttpStatusCode.BadRequest,
            Browser = (_, _) => Task.FromResult<Uri?>(new Uri("extprobe.auth://auth?code=x")),
        };
        var result = await h.Client.SignInAsync("Google");
        Check(!result.Succeeded && result.Error == "Sign-in didn't complete. Please try again.", $"got '{result.Error}'");
        Check(h.Storage.Values.Count == 0, "no tokens stored");
    },
};

if (!scenarios.TryGetValue(args[0], out var scenario))
{
    Console.Error.WriteLine($"unknown scenario {args[0]}");
    return 2;
}

try
{
    await scenario();
    Console.WriteLine($"PASS {args[0]}");
    return 0;
}
catch (CheckFailed ex)
{
    Console.Error.WriteLine($"FAIL {args[0]}: {ex.Message}");
    return 1;
}

static void Check(bool condition, string message)
{
    if (!condition) throw new CheckFailed(message);
}

sealed class CheckFailed(string message) : Exception(message);

sealed class FakeStorage : ILocalStorageService
{
    public Dictionary<string, string> Values { get; } = new();
    public Task<string?> GetValue(string key) => Task.FromResult(Values.TryGetValue(key, out var v) ? v : null);
    public Task SetValue(string value, string key) { Values[key] = value; return Task.CompletedTask; }
    public Task RemoveValue(string key) { Values.Remove(key); return Task.CompletedTask; }
}

sealed class FakeBrowser(Func<Uri, Uri, Task<Uri?>> run, Action onCall) : IExternalBrowserAuthenticator
{
    public Task<Uri?> AuthenticateAsync(Uri start, Uri callback, CancellationToken ct = default)
    {
        onCall();
        return run(start, callback);
    }
}

sealed class FakeHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => respond(request);
}

sealed class Harness
{
    public Func<Uri, Uri, Task<Uri?>> Browser { get; init; } = (_, _) => Task.FromResult<Uri?>(null);
    public HttpStatusCode PrecheckStatus { get; init; } = HttpStatusCode.Redirect;
    public HttpStatusCode ExchangeStatus { get; init; } = HttpStatusCode.OK;
    public FakeStorage Storage { get; } = new();
    public int BrowserCalls { get; private set; }
    public int ExchangeCalls { get; private set; }
    public string? ExchangeBody { get; private set; }

    public ExternalLoginClient Client
    {
        get
        {
            var api = new Uri("https://localhost:7202");
            var identityHttp = new HttpClient(new FakeHandler(async request =>
            {
                if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/identity/external/exchange")
                {
                    ExchangeCalls++;
                    ExchangeBody = await request.Content!.ReadAsStringAsync();
                    return ExchangeStatus == HttpStatusCode.OK
                        ? new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new StringContent("""{"tokenType":"Bearer","accessToken":"access-1","expiresIn":3600,"refreshToken":"refresh-1"}""", Encoding.UTF8, "application/json"),
                        }
                        : new HttpResponseMessage(ExchangeStatus);
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            })) { BaseAddress = api };
            var identity = new IdentityClient(identityHttp, new TokenStorage(Storage));
            var precheck = new FakeHandler(request =>
                Task.FromResult(new HttpResponseMessage(request.Method == HttpMethod.Get ? PrecheckStatus : HttpStatusCode.MethodNotAllowed)));
            return new ExternalLoginClient(new FakeBrowser(Browser, () => BrowserCalls++), identity, api, "extprobe.auth", precheck);
        }
    }
}
