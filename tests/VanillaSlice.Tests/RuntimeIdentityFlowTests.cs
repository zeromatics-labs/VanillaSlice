using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Sdk;
using ZKnow.VanillaStudio.Models;

namespace VanillaSlice.Tests;

/// <summary>
/// End-to-end checks that drive generated tooling rather than inspecting templates.
/// Needs the .NET 10 and .NET 11 SDKs; slow, so it carries the Runtime trait.
///
/// The flow tests generate and build a project once per configuration (see
/// <see cref="RuntimeProjectFixture"/>), then start its WebAPI and WebPortal hosts against a
/// fresh, per-test database and sign a user in over HTTP.
/// </summary>
[Trait("Category", "Runtime")]
public class RuntimeIdentityFlowTests : IClassFixture<RuntimeProjectFixture>
{
    private const string Password = "Passw0rd!";
    private const string SqlServerEnvVar = "VANILLASLICE_TEST_SQLSERVER";

    private readonly RuntimeProjectFixture _projects;

    public RuntimeIdentityFlowTests(RuntimeProjectFixture projects) => _projects = projects;

    public static TheoryData<DotNetVersion, DatabaseProvider> FlowCases()
    {
        var cases = new TheoryData<DotNetVersion, DatabaseProvider>
        {
            { DotNetVersion.Net10, DatabaseProvider.SQLite },
            { DotNetVersion.Net11, DatabaseProvider.SQLite },
        };
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SqlServerEnvVar)))
            cases.Add(DotNetVersion.Net11, DatabaseProvider.SqlServer);
        return cases;
    }

    // Bearer logout is client-side token disposal; access tokens stay valid until expiry (spec §9.3),
    // so no assertion is made about a 401 after a bearer "logout".
    [Theory]
    [MemberData(nameof(FlowCases))]
    public async Task Api_email_password_flow(DotNetVersion dotNetVersion, DatabaseProvider databaseProvider)
    {
        var project = await _projects.GetAsync(dotNetVersion, databaseProvider, includeAuthentication: true);
        await using var app = await RunningApp.StartAsync(project, databaseProvider);

        await app.WithHostOutputOnFailureAsync(async () =>
        {
            using var api = NewClient(app.Api.BaseAddress);
            var email = $"api-{Guid.NewGuid():N}@example.test";
            var emailsBefore = SentEmails(app.Api);

            // 1. Register.
            using (var register = await api.PostAsJsonAsync("identity/register", new { email, password = Password }))
                await AssertStatusAsync(HttpStatusCode.OK, register, "POST /identity/register");

            // 2. Confirm through the link the dev email sender wrote.
            var confirmUrl = RebaseOnto(app.Api.BaseAddress, ReadSingleNewConfirmationLink(app.Api, emailsBefore));
            using (var confirm = await api.GetAsync(confirmUrl))
                await AssertStatusAsync(HttpStatusCode.OK, confirm, "GET confirmation link");

            // 3. Log in for bearer tokens.
            var tokens = await LoginForTokensAsync(api, email);

            // 4. A protected controller lets the bearer through, and rejects a caller without one.
            using (var withToken = new HttpRequestMessage(HttpMethod.Post, "api/ProductForm") { Content = JsonContent.Create(new { }) })
            {
                withToken.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
                using var response = await api.SendAsync(withToken);
                // The empty body may fail validation (4xx), but the bearer must get past authorization
                // and the controller must not fault.
                Assert.True(response.StatusCode != HttpStatusCode.Unauthorized && (int)response.StatusCode < 500,
                    $"POST /api/ProductForm with a bearer token returned {(int)response.StatusCode}.{Environment.NewLine}{await response.Content.ReadAsStringAsync()}");
            }
            using (var anonymous = await api.PostAsJsonAsync("api/ProductForm", new { }))
                await AssertStatusAsync(HttpStatusCode.Unauthorized, anonymous, "POST /api/ProductForm without a token");

            // 5. Refresh issues a new access token.
            using (var refresh = await api.PostAsJsonAsync("identity/refresh", new { refreshToken = tokens.RefreshToken }))
            {
                await AssertStatusAsync(HttpStatusCode.OK, refresh, "POST /identity/refresh");
                var refreshed = await ReadTokensAsync(refresh);
                Assert.False(string.IsNullOrEmpty(refreshed.AccessToken), "Refresh returned no accessToken.");
                Assert.NotEqual(tokens.AccessToken, refreshed.AccessToken);
            }

            // 6. The public listing needs no token. MVC trims the "Async" suffix from action names
            //    (MvcOptions.SuppressAsyncSuffixInActionNames), so the C# method GetPaginatedItemsAsync
            //    is routed as .../GetPaginatedItems - the URL the generated client service calls.
            using (var listing = await api.GetAsync("api/ProductListing/GetPaginatedItems"))
                await AssertStatusAsync(HttpStatusCode.OK, listing, "GET /api/ProductListing/GetPaginatedItems anonymously");
        });
    }

    [Theory]
    [MemberData(nameof(FlowCases))]
    public async Task Web_cookie_flow(DotNetVersion dotNetVersion, DatabaseProvider databaseProvider)
    {
        var project = await _projects.GetAsync(dotNetVersion, databaseProvider, includeAuthentication: true);
        await using var app = await RunningApp.StartAsync(project, databaseProvider);

        await app.WithHostOutputOnFailureAsync(async () =>
        {
            var cookies = new CookieContainer();
            using var web = NewClient(app.Portal.BaseAddress, cookies);
            var email = $"web-{Guid.NewGuid():N}@example.test";
            var emailsBefore = SentEmails(app.Portal);

            // 1. Register through the SSR form.
            using (var register = await SubmitFormAsync(web, "Account/Register", HasInput("Input.Email"), new()
                   {
                       ["Input.Email"] = email,
                       ["Input.Password"] = Password,
                       ["Input.ConfirmPassword"] = Password,
                   }))
            {
                await AssertStatusAsync(HttpStatusCode.Redirect, register, "POST /Account/Register");
                Assert.Contains("Account/RegisterConfirmation", register.Headers.Location?.OriginalString ?? "");
            }

            // 2. Confirm through the link the dev email sender wrote.
            var confirmUrl = RebaseOnto(app.Portal.BaseAddress, ReadSingleNewConfirmationLink(app.Portal, emailsBefore));
            using (var confirm = await web.GetAsync(confirmUrl))
            {
                var body = await AssertStatusAsync(HttpStatusCode.OK, confirm, "GET confirmation link");
                Assert.Contains("Thank you for confirming your email.", body);
            }

            // 3. Log in through the SSR form.
            using (var login = await SubmitFormAsync(web, "Account/Login", HasInput("Input.Email"), new()
                   {
                       ["Input.Email"] = email,
                       ["Input.Password"] = Password,
                   }))
            {
                await AssertStatusAsync(HttpStatusCode.Redirect, login, "POST /Account/Login");
            }

            // 4. The cookie opens the account pages.
            string managePage;
            using (var manage = await web.GetAsync("Account/Manage"))
                managePage = await AssertStatusAsync(HttpStatusCode.OK, manage, "GET /Account/Manage after login");

            // 5. Protected API on the portal answers 401, not a redirect to the login page.
            using (var anonymousClient = NewClient(app.Portal.BaseAddress))
            using (var anonymous = await anonymousClient.GetAsync($"api/ProductForm/{Guid.NewGuid()}"))
                await AssertStatusAsync(HttpStatusCode.Unauthorized, anonymous, "GET /api/ProductForm/{id} anonymously on WebPortal");

            // 6. Log out with the nav menu's form, then the account pages redirect to login.
            var logoutFields = ReadForm(managePage, HasAction("Account/Logout"), "the logout form on /Account/Manage", out var logoutAction);
            using (var logout = await web.PostAsync(logoutAction ?? "Account/Logout", new FormUrlEncodedContent(logoutFields)))
                await AssertStatusAsync(HttpStatusCode.Redirect, logout, "POST /Account/Logout");

            using (var afterLogout = await web.GetAsync("Account/Manage"))
            {
                await AssertStatusAsync(HttpStatusCode.Redirect, afterLogout, "GET /Account/Manage after logout");
                var location = afterLogout.Headers.Location;
                Assert.NotNull(location);
                var path = (location!.IsAbsoluteUri ? location : new Uri(app.Portal.BaseAddress, location)).AbsolutePath;
                Assert.Equal("/Account/Login", path);
            }
        });
    }

    [Fact]
    public async Task Auth_off_app_starts_and_serves_home()
    {
        var project = await _projects.GetAsync(DotNetVersion.Net11, DatabaseProvider.SQLite, includeAuthentication: false);
        await using var app = await RunningApp.StartAsync(project, DatabaseProvider.SQLite);

        await app.WithHostOutputOnFailureAsync(async () =>
        {
            using var portal = NewClient(app.Portal.BaseAddress);
            using var api = NewClient(app.Api.BaseAddress);

            using (var health = await portal.GetAsync("health"))
                await AssertStatusAsync(HttpStatusCode.OK, health, "WebPortal GET /health");
            using (var home = await portal.GetAsync(""))
                await AssertStatusAsync(HttpStatusCode.OK, home, "WebPortal GET /");
            using (var health = await api.GetAsync("health"))
                await AssertStatusAsync(HttpStatusCode.OK, health, "WebAPI GET /health");
        });
    }

    // Review focus 4: providers selected at generation time but no keys configured. The generated
    // appsettings.Development.json ships every Authentication:* value empty and the project's
    // user-secrets id is fresh, so neither host registers a provider - and both must still start.
    [Fact]
    public async Task App_starts_with_providers_selected_but_unconfigured()
    {
        var project = await _projects.GetAsync(DotNetVersion.Net11, DatabaseProvider.SQLite, includeAuthentication: true,
            ExternalProviders.Google | ExternalProviders.Microsoft | ExternalProviders.Apple);
        await using var app = await RunningApp.StartAsync(project, DatabaseProvider.SQLite);

        await app.WithHostOutputOnFailureAsync(async () =>
        {
            using var portal = NewClient(app.Portal.BaseAddress);
            using var api = NewClient(app.Api.BaseAddress);

            using (var health = await portal.GetAsync("health"))
                await AssertStatusAsync(HttpStatusCode.OK, health, "WebPortal GET /health");
            using (var health = await api.GetAsync("health"))
                await AssertStatusAsync(HttpStatusCode.OK, health, "WebAPI GET /health");

            using var login = await portal.GetAsync("Account/Login");
            var html = await AssertStatusAsync(HttpStatusCode.OK, login, "WebPortal GET /Account/Login");
            Assert.DoesNotContain("Google", html);
            Assert.DoesNotContain("value=\"Microsoft\"", html);
            Assert.DoesNotContain("value=\"Apple\"", html);
            Assert.DoesNotContain("Account/PerformExternalLogin", html);
        });
    }

    // Positive control for the test above: the same build, given keys for one provider through
    // configuration, registers exactly that provider and the login page offers it.
    [Fact]
    public async Task Configured_provider_appears_on_login_page()
    {
        var project = await _projects.GetAsync(DotNetVersion.Net11, DatabaseProvider.SQLite, includeAuthentication: true,
            ExternalProviders.Google | ExternalProviders.Microsoft | ExternalProviders.Apple);
        await using var app = await RunningApp.StartAsync(project, DatabaseProvider.SQLite, new Dictionary<string, string>
        {
            ["Authentication__Google__ClientId"] = "test-client-id",
            ["Authentication__Google__ClientSecret"] = "test-client-secret",
        });

        await app.WithHostOutputOnFailureAsync(async () =>
        {
            using var portal = NewClient(app.Portal.BaseAddress);
            using var login = await portal.GetAsync("Account/Login");
            var html = await AssertStatusAsync(HttpStatusCode.OK, login, "WebPortal GET /Account/Login");
            Assert.Contains("value=\"Google\"", html);
            Assert.DoesNotContain("value=\"Microsoft\"", html);
            Assert.DoesNotContain("value=\"Apple\"", html);
        });
    }

    // ---- Mobile external sign-in: one-time code + PKCE (spec §5.4, review focus 1, 2, 4) ------------
    //
    // The WebAPI host runs with Fakes/FakeExternalAuthStartup injected: scheme "Fake", whose challenge
    // signs the query's fake_email / fake_verified into the external cookie and redirects to the callback.

    private static readonly string CallbackScheme = RuntimeProjectFixture.ProjectName.ToLowerInvariant() + ".auth";
    private static readonly string MobileRedirect = CallbackScheme + "://auth";

    [Fact]
    public async Task External_exchange_happy_path()
    {
        await using var app = await StartExternalAppAsync();
        await app.WithHostOutputOnFailureAsync(async () =>
        {
            using var api = NewClient(app.Api.BaseAddress);
            var pkce = Pkce.Create();
            var flow = await RunExternalFlowAsync(app.Api, "happy@x.test", verified: true, pkce.Challenge);
            var code = flow.Code;

            var tokens = await ExchangeForTokensAsync(api, code, pkce.Verifier);
            Assert.Equal("happy@x.test", await ManageInfoEmailAsync(api, tokens.AccessToken));

            // Nothing secret reaches the host's log: not the tokens, not the one-time code. The host runs
            // with every category at Trace (StartExternalAppAsync), so a framework component that logs a
            // redirect destination or a response would show up here. Console logging is asynchronous and
            // ordered: wait until the line for the last request has been written, so every earlier line
            // (the callback's redirect included) is already captured.
            var output = await WaitForOutputAsync(app.Api, o =>
                o.Contains("issued a one-time code", StringComparison.Ordinal) &&
                Regex.IsMatch(o, @"Request finished [^\r\n]*/identity/manage/info"));
            Assert.Contains("Request finished", output); // the Trace/Information pipeline is really on
            Assert.DoesNotContain(tokens.AccessToken, output);
            Assert.DoesNotContain(tokens.RefreshToken, output);
            Assert.DoesNotContain(code, output);
            Assert.DoesNotContain(Uri.EscapeDataString(code), output);
        });
    }

    /// <summary>Polls the host's captured output until <paramref name="ready"/> holds (10 s max).</summary>
    private static async Task<string> WaitForOutputAsync(GeneratedAppHost host, Func<string, bool> ready)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var output = host.Output;
            if (ready(output)) return output;
            await Task.Delay(100);
        }

        throw new XunitException("The host never logged the expected marker lines within 10 s.");
    }

    [Fact]
    public async Task No_token_in_any_redirect()
    {
        await using var app = await StartExternalAppAsync();
        await app.WithHostOutputOnFailureAsync(async () =>
        {
            using var api = NewClient(app.Api.BaseAddress);
            var pkce = Pkce.Create();
            var flow = await RunExternalFlowAsync(app.Api, "redirects@x.test", verified: true, pkce.Challenge);
            var tokens = await ExchangeForTokensAsync(api, flow.Code, pkce.Verifier);

            Assert.NotEmpty(flow.Locations);
            foreach (var location in flow.Locations)
            {
                Assert.DoesNotContain("accessToken", location, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("refreshToken", location, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("access_token", location, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(tokens.AccessToken, location);
                Assert.DoesNotContain(tokens.RefreshToken, location);
            }
        });
    }

    [Fact]
    public async Task External_code_is_single_use()
    {
        await using var app = await StartExternalAppAsync();
        await app.WithHostOutputOnFailureAsync(async () =>
        {
            using var api = NewClient(app.Api.BaseAddress);
            var pkce = Pkce.Create();
            var flow = await RunExternalFlowAsync(app.Api, "once@x.test", verified: true, pkce.Challenge);

            await ExchangeForTokensAsync(api, flow.Code, pkce.Verifier);
            using var second = await PostExchangeAsync(api, flow.Code, pkce.Verifier);
            await AssertGenericBadRequestAsync(second, "second exchange of the same code");
        });
    }

    // Review focus 1: a raced code yields exactly one success.
    [Fact]
    public async Task External_code_concurrent_redeem_single_winner()
    {
        await using var app = await StartExternalAppAsync();
        await app.WithHostOutputOnFailureAsync(async () =>
        {
            using var api = NewClient(app.Api.BaseAddress);
            var pkce = Pkce.Create();
            var flow = await RunExternalFlowAsync(app.Api, "race@x.test", verified: true, pkce.Challenge);

            using var gate = new SemaphoreSlim(0);
            var attempts = Enumerable.Range(0, 10).Select(async _ =>
            {
                await gate.WaitAsync();
                using var response = await PostExchangeAsync(api, flow.Code, pkce.Verifier);
                return response.StatusCode;
            }).ToList();
            gate.Release(attempts.Count);
            var statuses = await Task.WhenAll(attempts);

            Assert.Equal(1, statuses.Count(s => s == HttpStatusCode.OK));
            Assert.Equal(9, statuses.Count(s => s == HttpStatusCode.BadRequest));
        });
    }

    [Fact]
    public async Task External_wrong_verifier_rejected()
    {
        await using var app = await StartExternalAppAsync();
        await app.WithHostOutputOnFailureAsync(async () =>
        {
            using var api = NewClient(app.Api.BaseAddress);
            var pkce = Pkce.Create();
            var flow = await RunExternalFlowAsync(app.Api, "verifier@x.test", verified: true, pkce.Challenge);

            using (var wrong = await PostExchangeAsync(api, flow.Code, Pkce.Create().Verifier))
                await AssertGenericBadRequestAsync(wrong, "exchange with another verifier");

            // A failed attempt burns the code, so a stolen code cannot be retried against guesses.
            using (var retry = await PostExchangeAsync(api, flow.Code, pkce.Verifier))
                await AssertGenericBadRequestAsync(retry, "exchange after a failed attempt");

            await AssertRejectionsLoggedAsync(app.Api, "pkce_mismatch", 1);
            await AssertRejectionsLoggedAsync(app.Api, "code_invalid", 1);
        });
    }

    [Fact]
    public async Task External_exchange_rejects_malformed_requests()
    {
        await using var app = await StartExternalAppAsync();
        await app.WithHostOutputOnFailureAsync(async () =>
        {
            using var api = NewClient(app.Api.BaseAddress);

            using (var notJson = await api.PostAsync("identity/external/exchange",
                       new StringContent("{not json", System.Text.Encoding.UTF8, "application/json")))
                await AssertGenericBadRequestAsync(notJson, "exchange with a malformed JSON body");
            using (var plain = await api.PostAsync("identity/external/exchange", new StringContent("code=x")))
                await AssertGenericBadRequestAsync(plain, "exchange with a text/plain body");
            using (var empty = await api.PostAsJsonAsync("identity/external/exchange", new { }))
                await AssertGenericBadRequestAsync(empty, "exchange with no code");
            using (var unknown = await PostExchangeAsync(api, Pkce.Create().Verifier, Pkce.Create().Verifier))
                await AssertGenericBadRequestAsync(unknown, "exchange with a code that was never issued");

            // A JSON content type with a charset that names no encoding (ReadFromJsonAsync throws
            // InvalidOperationException for it).
            var badCharset = new StringContent("{\"code\":\"x\",\"codeVerifier\":\"y\"}");
            badCharset.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json; charset=no-such-charset");
            using (var unknownCharset = await api.PostAsync("identity/external/exchange", badCharset))
                await AssertGenericBadRequestAsync(unknownCharset, "exchange with an unknown charset");

            await AssertRejectionsLoggedAsync(app.Api, "code_invalid", 5);
        });
    }

    // Review focus 2: exact ordinal match only.
    [Fact]
    public async Task External_redirect_must_match_exactly()
    {
        await using var app = await StartExternalAppAsync();
        await app.WithHostOutputOnFailureAsync(async () =>
        {
            using var api = NewClient(app.Api.BaseAddress);
            var challenge = Pkce.Create().Challenge;
            string[] rejected =
            [
                $"{CallbackScheme}://auth.evil",
                $"{CallbackScheme}://auth/x",
                $"{CallbackScheme}://auth/../x",
                $"{CallbackScheme}://auth/",
                $"{CallbackScheme.ToUpperInvariant()}://auth",
                $"{CallbackScheme}://AUTH",
                $" {MobileRedirect}",
                "https://evil.example/auth",
                "",
            ];

            foreach (var redirect in rejected)
            {
                using var response = await api.GetAsync(StartUrl("Fake", redirect, challenge, "evil@x.test", verified: true));
                await AssertGenericBadRequestAsync(response, $"start with redirect_uri '{redirect}'");
            }

            using (var missing = await api.GetAsync($"identity/external/Fake?code_challenge={challenge}"))
                await AssertGenericBadRequestAsync(missing, "start without redirect_uri");

            // Positive control: the exact value is accepted.
            using (var exact = await api.GetAsync(StartUrl("Fake", MobileRedirect, challenge, "ok@x.test", verified: true)))
                await AssertStatusAsync(HttpStatusCode.Redirect, exact, "start with the exact redirect_uri");

            await AssertRejectionsLoggedAsync(app.Api, "bad_redirect", rejected.Length + 1);
        });
    }

    [Fact]
    public async Task External_start_requires_well_formed_code_challenge()
    {
        await using var app = await StartExternalAppAsync();
        await app.WithHostOutputOnFailureAsync(async () =>
        {
            using var api = NewClient(app.Api.BaseAddress);
            var valid = Pkce.Create().Challenge;
            string?[] rejected = [null, "", "short", valid + "A", valid[..42] + "+", valid[..42] + "="];

            foreach (var challenge in rejected)
            {
                var url = $"identity/external/Fake?redirect_uri={Uri.EscapeDataString(MobileRedirect)}" +
                          (challenge is null ? "" : $"&code_challenge={Uri.EscapeDataString(challenge)}");
                using var response = await api.GetAsync(url);
                await AssertGenericBadRequestAsync(response, $"start with code_challenge '{challenge ?? "(none)"}'");
            }

            using (var plainMethod = await api.GetAsync(StartUrl("Fake", MobileRedirect, valid, "m@x.test", true) + "&code_challenge_method=plain"))
                await AssertGenericBadRequestAsync(plainMethod, "start with code_challenge_method=plain");
            using (var s256 = await api.GetAsync(StartUrl("Fake", MobileRedirect, valid, "m@x.test", true) + "&code_challenge_method=S256"))
                await AssertStatusAsync(HttpStatusCode.Redirect, s256, "start with code_challenge_method=S256");

            await AssertRejectionsLoggedAsync(app.Api, "bad_challenge", rejected.Length + 1);
        });
    }

    // Review focus 4: an unknown provider, a provider selected at generation time but not configured
    // (Google here), and Identity's own non-external schemes are all a 400, never a 500 or a challenge.
    [Fact]
    public async Task External_unknown_provider_rejected()
    {
        await using var app = await StartExternalAppAsync();
        await app.WithHostOutputOnFailureAsync(async () =>
        {
            using var api = NewClient(app.Api.BaseAddress);
            var challenge = Pkce.Create().Challenge;
            foreach (var provider in new[] { "Nope", "Google", "fake", "Identity.Application", "Identity.External", "Identity.Bearer", "Identity.BearerAndApplication" })
            {
                using var response = await api.GetAsync(StartUrl(provider, MobileRedirect, challenge, "p@x.test", verified: true));
                await AssertGenericBadRequestAsync(response, $"start for provider '{provider}'");
            }

            await AssertRejectionsLoggedAsync(app.Api, "unknown_provider", 7);
        });
    }

    [Fact]
    public async Task External_callback_without_external_sign_in_rejected()
    {
        await using var app = await StartExternalAppAsync();
        await app.WithHostOutputOnFailureAsync(async () =>
        {
            using var api = NewClient(app.Api.BaseAddress);
            using var response = await api.GetAsync($"identity/external/callback?redirect_uri={Uri.EscapeDataString("https://evil.example/")}");
            await AssertGenericBadRequestAsync(response, "callback with no external cookie");
            await AssertRejectionsLoggedAsync(app.Api, "no_external_info", 1);
        });
    }

    [Fact]
    public async Task External_unverified_email_collision_redirects_account_exists()
    {
        await using var app = await StartExternalAppAsync();
        await app.WithHostOutputOnFailureAsync(async () =>
        {
            using var api = NewClient(app.Api.BaseAddress);
            await RegisterAndConfirmAsync(app.Api, api, "a@x.test");

            var flow = await RunExternalFlowAsync(app.Api, "a@x.test", verified: false, Pkce.Create().Challenge, expectCode: false);
            Assert.Equal($"{MobileRedirect}?error=account_exists", flow.Final);
        });
    }

    [Fact]
    public async Task External_verified_email_links_existing_account()
    {
        await using var app = await StartExternalAppAsync();
        await app.WithHostOutputOnFailureAsync(async () =>
        {
            using var api = NewClient(app.Api.BaseAddress);
            await RegisterAndConfirmAsync(app.Api, api, "a@x.test");

            var pkce = Pkce.Create();
            var flow = await RunExternalFlowAsync(app.Api, "a@x.test", verified: true, pkce.Challenge);
            var tokens = await ExchangeForTokensAsync(api, flow.Code, pkce.Verifier);
            Assert.Equal("a@x.test", await ManageInfoEmailAsync(api, tokens.AccessToken));
        });
    }

    // Mobile 2FA is a non-goal: an already-linked login whose account turned on two-factor gets no code.
    [Fact]
    public async Task External_two_factor_user_gets_sign_in_not_allowed()
    {
        await using var app = await StartExternalAppAsync();
        await app.WithHostOutputOnFailureAsync(async () =>
        {
            using var api = NewClient(app.Api.BaseAddress);
            var pkce = Pkce.Create();
            var first = await RunExternalFlowAsync(app.Api, "tfa@x.test", verified: true, pkce.Challenge);
            var tokens = await ExchangeForTokensAsync(api, first.Code, pkce.Verifier);

            await EnableTwoFactorAsync(api, tokens.AccessToken);

            var second = await RunExternalFlowAsync(app.Api, "tfa@x.test", verified: true, Pkce.Create().Challenge, expectCode: false);
            Assert.Equal($"{MobileRedirect}?error=sign_in_not_allowed", second.Final);
            Assert.DoesNotContain("code=", second.Final);
            Assert.Contains("sign_in_not_allowed", app.Api.Output);
        });
    }

    // Ruling R14: a provider-side failure (denied consent, provider error, bad state) runs the scheme's
    // OnRemoteFailure, which must send the browser back to the app instead of throwing into a 500.
    [Fact]
    public async Task External_remote_failure_redirects_sign_in_failed()
    {
        await using var app = await StartExternalAppAsync();
        await app.WithHostOutputOnFailureAsync(async () =>
        {
            var flow = await RunExternalFlowAsync(app.Api, "fail@x.test", verified: true, Pkce.Create().Challenge,
                expectCode: false, fail: true);

            Assert.Equal($"{MobileRedirect}?error=sign_in_failed", flow.Final);
            Assert.Contains(flow.Locations, l => l.Contains("/signin-fake", StringComparison.Ordinal));
            // Our Warning carries the reason code and provider only. (ASP.NET Core's handler base logs the
            // failure message itself at Information, "Error from RemoteAuthentication: ..."; that is framework
            // behavior, not this handler's.)
            var ours = app.Api.Output.Split('\n').Where(l => l.Contains("(remote_failure)", StringComparison.Ordinal)).ToList();
            Assert.Single(ours);
            Assert.Contains("for provider Fake.", ours[0]);
            Assert.DoesNotContain("reported an error", ours[0]);
        });
    }

    // Ruling R17: an unverified mobile sign-in with no matching account gets an account under the
    // placeholder {providerKey}@{provider}.invalid, so the claimed address stays free for its owner.
    [Fact]
    public async Task External_unverified_email_is_never_the_account_email()
    {
        await using var app = await StartExternalAppAsync();
        await app.WithHostOutputOnFailureAsync(async () =>
        {
            using var api = NewClient(app.Api.BaseAddress);
            var pkce = Pkce.Create();
            var flow = await RunExternalFlowAsync(app.Api, "squat@x.test", verified: false, pkce.Challenge);
            var tokens = await ExchangeForTokensAsync(api, flow.Code, pkce.Verifier);
            Assert.Equal("fake-squat-x.test@fake.invalid", await ManageInfoEmailAsync(api, tokens.AccessToken));

            // The address's owner can still register and confirm it.
            await RegisterAndConfirmAsync(app.Api, api, "squat@x.test");
        });
    }

    // ---- Web external sign-in (spec §5.3, ExternalLogin.razor scaffold patch) --------------------
    //
    // The WebPortal host runs with the same fake provider (FakeExternalAuthPortalEnvironment). The flow
    // starts where the login page's provider button posts: POST /Account/PerformExternalLogin.

    private const string WebConflictCopy = "An account with this email already exists.";

    [Fact]
    public async Task Web_external_verified_new_email_signs_in()
    {
        await using var app = await StartWebExternalAppAsync();
        await app.WithHostOutputOnFailureAsync(async () =>
        {
            var cookies = new CookieContainer();
            using var web = NewClient(app.Portal.BaseAddress, cookies);

            var flow = await RunWebExternalFlowAsync(web, "web-new@x.test", verified: true);
            Assert.Equal(HttpStatusCode.OK, flow.Status);
            Assert.Equal("/Account/Manage", flow.FinalPath);
            Assert.DoesNotContain(flow.Locations, l => l.Contains("LoginWith2fa", StringComparison.OrdinalIgnoreCase));

            using var manage = await web.GetAsync("Account/Manage");
            await AssertStatusAsync(HttpStatusCode.OK, manage, "GET /Account/Manage after a verified external sign-in");
        });
    }

    [Fact]
    public async Task Web_external_unverified_email_of_existing_account_conflicts_without_linking()
    {
        await using var app = await StartWebExternalAppAsync();
        await app.WithHostOutputOnFailureAsync(async () =>
        {
            using var api = NewClient(app.Api.BaseAddress);
            await RegisterAndConfirmAsync(app.Api, api, "web-owner@x.test");

            // Twice: had the first attempt linked the login, the second would sign in (rule 1).
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                var cookies = new CookieContainer();
                using var web = NewClient(app.Portal.BaseAddress, cookies);
                var flow = await RunWebExternalFlowAsync(web, "web-owner@x.test", verified: false);

                Assert.Equal(HttpStatusCode.OK, flow.Status);
                Assert.Equal("/Account/ExternalLogin", flow.FinalPath);
                Assert.Contains(WebConflictCopy, flow.Body);
                Assert.DoesNotContain("Associate your", flow.Body);
                await AssertNotSignedInAsync(web, $"attempt {attempt}");
            }
        });
    }

    // R13: a verified email must not auto-link a confirmed account that has two-factor on.
    [Fact]
    public async Task Web_external_verified_email_of_two_factor_account_conflicts()
    {
        await using var app = await StartWebExternalAppAsync();
        await app.WithHostOutputOnFailureAsync(async () =>
        {
            using var api = NewClient(app.Api.BaseAddress);
            await RegisterAndConfirmAsync(app.Api, api, "web-tfa@x.test");
            await EnableTwoFactorAsync(api, (await LoginForTokensAsync(api, "web-tfa@x.test")).AccessToken);

            var cookies = new CookieContainer();
            using var web = NewClient(app.Portal.BaseAddress, cookies);
            var flow = await RunWebExternalFlowAsync(web, "web-tfa@x.test", verified: true);

            Assert.Equal(HttpStatusCode.OK, flow.Status);
            Assert.Equal("/Account/ExternalLogin", flow.FinalPath);
            Assert.Contains(WebConflictCopy, flow.Body);
            await AssertNotSignedInAsync(web, "after the conflict");
        });
    }

    // R18: a login linked BEFORE its owner turned two-factor on must not skip the second factor later.
    [Fact]
    public async Task Web_external_linked_login_requires_two_factor_once_enabled()
    {
        await using var app = await StartWebExternalAppAsync();
        await app.WithHostOutputOnFailureAsync(async () =>
        {
            const string email = "web-linked-tfa@x.test";
            using var api = NewClient(app.Api.BaseAddress);
            await RegisterAndConfirmAsync(app.Api, api, email);

            // 1. Link: a verified email matching an account without 2FA links (rule 2) and signs in.
            using (var first = NewClient(app.Portal.BaseAddress, new CookieContainer()))
            {
                var linked = await RunWebExternalFlowAsync(first, email, verified: true);
                Assert.Equal("/Account/Manage", linked.FinalPath);
            }

            // 2. The owner turns on two-factor.
            var sharedKey = await EnableTwoFactorAsync(api, (await LoginForTokensAsync(api, email)).AccessToken);

            // 3. The already-linked login now stops at the second factor instead of signing in.
            var cookies = new CookieContainer();
            using var web = NewClient(app.Portal.BaseAddress, cookies);
            var flow = await RunWebExternalFlowAsync(web, email, verified: true);
            Assert.Equal(HttpStatusCode.OK, flow.Status);
            Assert.Equal("/Account/LoginWith2fa", flow.FinalPath);
            Assert.Contains("Two-factor authentication", flow.Body);
            await AssertNotSignedInAsync(web, "before the second factor");

            // 4. The second factor completes the sign-in and lands on the original ReturnUrl.
            using (var twoFactor = await SubmitFormAsync(web, flow.FinalPathAndQuery.TrimStart('/'), HasInput("Input.TwoFactorCode"), new()
                   {
                       // Next time step: a code the earlier enable call did not use.
                       ["Input.TwoFactorCode"] = Totp(sharedKey, DateTimeOffset.UtcNow.AddSeconds(30)),
                   }))
            {
                await AssertStatusAsync(HttpStatusCode.Redirect, twoFactor, "POST /Account/LoginWith2fa");
                Assert.EndsWith("Account/Manage", twoFactor.Headers.Location?.OriginalString ?? "");
            }

            using var manage = await web.GetAsync("Account/Manage");
            await AssertStatusAsync(HttpStatusCode.OK, manage, "GET /Account/Manage after the second factor");
        });
    }

    // R14 (web): a provider-side failure lands on the login page with a message, never a 500.
    [Fact]
    public async Task Web_external_remote_failure_returns_to_login_with_message()
    {
        await using var app = await StartWebExternalAppAsync();
        await app.WithHostOutputOnFailureAsync(async () =>
        {
            var cookies = new CookieContainer();
            using var web = NewClient(app.Portal.BaseAddress, cookies);
            var flow = await RunWebExternalFlowAsync(web, "web-fail@x.test", verified: true, fail: true);

            Assert.Equal(HttpStatusCode.OK, flow.Status);
            Assert.Equal("/Account/Login", flow.FinalPath);
            Assert.Contains(flow.Locations, l => l.Contains("/signin-fake", StringComparison.Ordinal));
            Assert.Contains(flow.Locations, l => l.Contains("Account/ExternalLogin?RemoteError=", StringComparison.Ordinal));
            Assert.Contains("Error from external provider: Sign-in was cancelled or could not be completed.", flow.Body);
            Assert.DoesNotContain("reported an error", flow.Body);
            await AssertNotSignedInAsync(web, "after a remote failure");

            var output = await WaitForOutputAsync(app.Portal, o => o.Contains("(remote_failure)", StringComparison.Ordinal));
            Assert.Contains("External sign-in failed at the provider (remote_failure) for provider Fake.", output);
        });
    }

    private async Task<RunningApp> StartWebExternalAppAsync()
    {
        var project = await _projects.GetAsync(DotNetVersion.Net11, DatabaseProvider.SQLite, includeAuthentication: true,
            ExternalProviders.Google, withFakeExternalAuth: true);
        return await RunningApp.StartAsync(project, DatabaseProvider.SQLite,
            portalOnlyEnvironment: RuntimeProjectFixture.FakeExternalAuthPortalEnvironment);
    }

    private sealed record WebExternalFlow(IReadOnlyList<string> Locations, HttpStatusCode Status, string FinalPath,
        string FinalPathAndQuery, string Body);

    /// <summary>
    /// Plays the browser on the portal: GET the login page (ReturnUrl=Account/Manage), post its external
    /// login form for the Fake provider (the fake reads fake_* from the query), then follow redirects -
    /// every hop must be a 302 - to the first page that answers. Returns every Location seen.
    /// </summary>
    private static async Task<WebExternalFlow> RunWebExternalFlowAsync(HttpClient web, string email, bool verified, bool fail = false)
    {
        string loginPage;
        using (var get = await web.GetAsync("Account/Login?ReturnUrl=Account%2FManage"))
            loginPage = await AssertStatusAsync(HttpStatusCode.OK, get, "GET /Account/Login");

        var fields = ReadForm(loginPage, HasAction("Account/PerformExternalLogin"), "the external login form on /Account/Login", out var action);
        Assert.Contains("value=\"Fake\"", loginPage);
        fields["provider"] = "Fake";
        var fakeQuery = $"?fake_email={Uri.EscapeDataString(email)}&fake_verified={(verified ? "true" : "false")}" + (fail ? "&fake_fail=1" : "");

        var locations = new List<string>();
        var response = await web.PostAsync((action ?? "Account/PerformExternalLogin") + fakeQuery, new FormUrlEncodedContent(fields));
        var current = new Uri(web.BaseAddress!, "Account/PerformExternalLogin");
        try
        {
            for (var hop = 0; hop < 10; hop++)
            {
                if (response.StatusCode != HttpStatusCode.Redirect)
                {
                    var status = response.StatusCode;
                    var body = await response.Content.ReadAsStringAsync();
                    Assert.True((int)status < 500, $"{current.PathAndQuery} answered {(int)status}.{Environment.NewLine}{Truncate(body, 4000)}");
                    return new WebExternalFlow(locations, status, current.AbsolutePath, current.PathAndQuery, body);
                }

                var location = response.Headers.Location!;
                locations.Add(location.OriginalString);
                current = location.IsAbsoluteUri ? location : new Uri(current, location);
                Assert.Equal(web.BaseAddress!.Authority, current.Authority);
                response.Dispose();
                response = await web.GetAsync(current);
            }
        }
        finally
        {
            response.Dispose();
        }

        throw new XunitException($"The web external sign-in did not settle within 10 hops: {string.Join(" -> ", locations)}");
    }

    private static async Task AssertNotSignedInAsync(HttpClient web, string when)
    {
        using var manage = await web.GetAsync("Account/Manage");
        await AssertStatusAsync(HttpStatusCode.Redirect, manage, $"GET /Account/Manage {when} (must not be signed in)");
        Assert.Contains("Account/Login", manage.Headers.Location?.OriginalString ?? "");
    }

    private async Task<RunningApp> StartExternalAppAsync()
    {
        var project = await _projects.GetAsync(DotNetVersion.Net11, DatabaseProvider.SQLite, includeAuthentication: true,
            ExternalProviders.Google, withFakeExternalAuth: true);
        // Most verbose logging everywhere, so the "no secret in a log line" checks see what a production
        // host would emit (the generated appsettings.Development.json quiets Microsoft.AspNetCore to Warning).
        var env = new Dictionary<string, string>(RuntimeProjectFixture.FakeExternalAuthEnvironment)
        {
            ["Logging__LogLevel__Default"] = "Trace",
            ["Logging__LogLevel__Microsoft.AspNetCore"] = "Trace",
        };
        return await RunningApp.StartAsync(project, DatabaseProvider.SQLite, env, apiOnly: true);
    }

    private static string StartUrl(string provider, string redirectUri, string challenge, string email, bool verified,
        bool fail = false) =>
        $"identity/external/{Uri.EscapeDataString(provider)}?redirect_uri={Uri.EscapeDataString(redirectUri)}" +
        $"&code_challenge={Uri.EscapeDataString(challenge)}" +
        $"&fake_email={Uri.EscapeDataString(email)}&fake_verified={(verified ? "true" : "false")}" +
        (fail ? "&fake_fail=1" : "");

    private sealed record ExternalFlow(IReadOnlyList<string> Locations, string Final, string Code);

    /// <summary>
    /// Plays the system browser: GET the start URL, then follow redirects on the API host (carrying
    /// cookies) until one leaves for the app's callback scheme. Returns every Location seen.
    /// </summary>
    private static async Task<ExternalFlow> RunExternalFlowAsync(GeneratedAppHost api, string email, bool verified,
        string challenge, bool expectCode = true, bool fail = false)
    {
        var cookies = new CookieContainer();
        using var browser = NewClient(api.BaseAddress, cookies);
        var locations = new List<string>();
        var next = new Uri(api.BaseAddress, StartUrl("Fake", MobileRedirect, challenge, email, verified, fail));

        for (var hop = 0; hop < 5; hop++)
        {
            using var response = await browser.GetAsync(next);
            await AssertStatusAsync(HttpStatusCode.Redirect, response, $"GET {next.PathAndQuery}");
            var location = response.Headers.Location!;
            locations.Add(location.OriginalString);

            var absolute = location.IsAbsoluteUri ? location : new Uri(api.BaseAddress, location);
            if (absolute.Scheme == CallbackScheme)
            {
                var final = location.OriginalString;
                var code = Regex.Match(final, @"[?&]code=([^&]+)") is { Success: true } m ? Uri.UnescapeDataString(m.Groups[1].Value) : "";
                if (expectCode)
                    Assert.True(code.Length > 0, $"The callback redirect carried no code: {final}");

                // The external cookie must not outlive the callback.
                Assert.DoesNotContain(cookies.GetCookies(api.BaseAddress).Cast<Cookie>(),
                    c => c.Name.Contains("External", StringComparison.OrdinalIgnoreCase) && !c.Expired && c.Value.Length > 0);
                return new ExternalFlow(locations, final, code);
            }

            next = absolute;
        }

        throw new XunitException($"No redirect to {CallbackScheme}:// within 5 hops: {string.Join(" -> ", locations)}");
    }

    private static Task<HttpResponseMessage> PostExchangeAsync(HttpClient api, string code, string verifier) =>
        api.PostAsJsonAsync("identity/external/exchange", new { code, codeVerifier = verifier });

    private static async Task<Tokens> ExchangeForTokensAsync(HttpClient api, string code, string verifier)
    {
        using var response = await PostExchangeAsync(api, code, verifier);
        await AssertStatusAsync(HttpStatusCode.OK, response, "POST /identity/external/exchange");
        var tokens = await ReadTokensAsync(response);
        Assert.False(string.IsNullOrEmpty(tokens.AccessToken), "Exchange returned no accessToken.");
        Assert.False(string.IsNullOrEmpty(tokens.RefreshToken), "Exchange returned no refreshToken.");
        return tokens;
    }

    /// <summary>Every failure is the same generic 400 with an empty body: no reason leaks to the client.</summary>
    private static async Task AssertGenericBadRequestAsync(HttpResponseMessage response, string what)
    {
        var body = await AssertStatusAsync(HttpStatusCode.BadRequest, response, what);
        Assert.True(body.Length == 0, $"{what}: expected an empty 400 body, got: {Truncate(body, 1000)}");
    }

    /// <summary>
    /// Proves which check produced the 400s: the host logs each rejection's reason code at Warning.
    /// Console logging is asynchronous, so the output is polled briefly.
    /// </summary>
    private static async Task AssertRejectionsLoggedAsync(GeneratedAppHost host, string reason, int expected)
    {
        var marker = $"rejected: {reason}.";
        var actual = 0;
        for (var attempt = 0; attempt < 50; attempt++)
        {
            actual = Regex.Matches(host.Output, Regex.Escape(marker)).Count;
            if (actual >= expected) break;
            await Task.Delay(100);
        }

        Assert.True(actual == expected, $"Expected {expected} rejection(s) logged as '{reason}', found {actual}.");
    }

    private static async Task<string> ManageInfoEmailAsync(HttpClient api, string accessToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "identity/manage/info");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await api.SendAsync(request);
        var body = await AssertStatusAsync(HttpStatusCode.OK, response, "GET /identity/manage/info");
        using var json = JsonDocument.Parse(body);
        return json.RootElement.GetProperty("email").GetString() ?? "";
    }

    private static async Task RegisterAndConfirmAsync(GeneratedAppHost host, HttpClient api, string email)
    {
        var emailsBefore = SentEmails(host);
        using (var register = await api.PostAsJsonAsync("identity/register", new { email, password = Password }))
            await AssertStatusAsync(HttpStatusCode.OK, register, "POST /identity/register");
        using (var confirm = await api.GetAsync(RebaseOnto(host.BaseAddress, ReadSingleNewConfirmationLink(host, emailsBefore))))
            await AssertStatusAsync(HttpStatusCode.OK, confirm, "GET confirmation link");
    }

    /// <summary>
    /// Turns on authenticator 2FA through the bearer manage API (shared key, then a TOTP code).
    /// Returns the shared key, for computing later codes.
    /// </summary>
    private static async Task<string> EnableTwoFactorAsync(HttpClient api, string accessToken)
    {
        async Task<JsonDocument> PostTwoFactorAsync(object body)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "identity/manage/2fa") { Content = JsonContent.Create(body) };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await api.SendAsync(request);
            return JsonDocument.Parse(await AssertStatusAsync(HttpStatusCode.OK, response, "POST /identity/manage/2fa"));
        }

        string sharedKey;
        using (var state = await PostTwoFactorAsync(new { }))
            sharedKey = state.RootElement.GetProperty("sharedKey").GetString()!;

        using var enabled = await PostTwoFactorAsync(new { enable = true, twoFactorCode = Totp(sharedKey, DateTimeOffset.UtcNow) });
        Assert.True(enabled.RootElement.GetProperty("isTwoFactorEnabled").GetBoolean(), "2FA was not enabled.");
        return sharedKey;
    }

    /// <summary>RFC 6238 TOTP (SHA-1, 30 s, 6 digits) over a base32 key, as authenticator apps compute it.</summary>
    private static string Totp(string base32Key, DateTimeOffset now)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bits = 0;
        var value = 0;
        var key = new List<byte>();
        foreach (var ch in base32Key.ToUpperInvariant().Where(c => c is not ' ' and not '='))
        {
            value = (value << 5) | alphabet.IndexOf(ch);
            bits += 5;
            if (bits >= 8)
            {
                key.Add((byte)(value >> (bits - 8)));
                bits -= 8;
            }
        }

        var counter = BitConverter.GetBytes(now.ToUnixTimeSeconds() / 30);
        if (BitConverter.IsLittleEndian) Array.Reverse(counter);
        var hash = System.Security.Cryptography.HMACSHA1.HashData(key.ToArray(), counter);
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString("D6");
    }

    private sealed record Pkce(string Verifier, string Challenge)
    {
        public static Pkce Create()
        {
            var verifier = System.Buffers.Text.Base64Url.EncodeToString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
            var challenge = System.Buffers.Text.Base64Url.EncodeToString(
                System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(verifier)));
            return new Pkce(verifier, challenge);
        }
    }

    [Fact]
    public async Task Generated_SliceFactory_emits_public_and_protected_controllers()
    {
        var outputDirectory = Path.Combine(Path.GetTempPath(), $"vs-sf-{Guid.NewGuid():N}");
        Directory.CreateDirectory(outputDirectory);
        var keepForInspection = false;

        try
        {
            var config = new ProjectConfiguration
            {
                ProjectName = "SfProbe",
                RootNamespace = "SfProbe",
                OutputDirectory = outputDirectory,
                DotNetVersion = DotNetVersion.Net11,
                DatabaseProvider = DatabaseProvider.SQLite,
                UIFramework = UIFramework.Bootstrap,
                RenderingMode = RenderingMode.Auto,
                IncludeAuthentication = true,
                EmailProvider = EmailProvider.Dev,
                IncludeWebProject = true,
                IncludeHybridMaui = false,
                IncludeMauiNative = false,
                UseAspireOrchestration = false,
            };

            await GeneratedProjectHarness.GenerateToDiskAsync(config);

            var solution = Directory.GetFiles(outputDirectory, "*.sln", SearchOption.TopDirectoryOnly).Single();
            var sliceFactoryCsproj = Path.Combine(outputDirectory, "SfProbe.SliceFactory", "SfProbe.SliceFactory.csproj");
            Assert.True(File.Exists(sliceFactoryCsproj), $"Missing {sliceFactoryCsproj}");

            var build = await DotNetProcessRunner.RunAsync("dotnet",
                $"build \"{sliceFactoryCsproj}\" --nodereuse:false", outputDirectory);
            Assert.True(build.ExitCode == 0, $"SliceFactory build failed:{Environment.NewLine}{build.Output}");

            // The CLI finds the solution root by walking up from the working directory.
            var gen1 = await DotNetProcessRunner.RunAsync("dotnet",
                $"run --no-build --project \"{sliceFactoryCsproj}\" -- generate --form Widget --namespace Widgets --directory Features/Widgets",
                outputDirectory);
            Assert.True(gen1.ExitCode == 0, $"generate (protected) failed:{Environment.NewLine}{gen1.Output}");

            var gen2 = await DotNetProcessRunner.RunAsync("dotnet",
                $"run --no-build --project \"{sliceFactoryCsproj}\" -- generate --listing Gadgets --public --namespace Gadgets --directory Features/Gadgets",
                outputDirectory);
            Assert.True(gen2.ExitCode == 0, $"generate (public) failed:{Environment.NewLine}{gen2.Output}");

            var widget = Directory.GetFiles(outputDirectory, "*WidgetFormController.cs", SearchOption.AllDirectories).Single();
            var gadget = Directory.GetFiles(outputDirectory, "*GadgetListingController.cs", SearchOption.AllDirectories).Single();
            var widgetSrc = await File.ReadAllTextAsync(widget);
            var gadgetSrc = await File.ReadAllTextAsync(gadget);

            Assert.Contains("[Authorize]", widgetSrc);
            Assert.DoesNotContain("[AllowAnonymous]", widgetSrc);
            Assert.Contains("[AllowAnonymous]", gadgetSrc);
            Assert.DoesNotContain("[Authorize]", gadgetSrc);
            Assert.DoesNotContain("__authorizeAttribute__", widgetSrc + gadgetSrc);

            var solutionBuild = await DotNetProcessRunner.RunAsync("dotnet",
                $"build \"{solution}\" --nodereuse:false", outputDirectory);
            if (solutionBuild.ExitCode != 0) keepForInspection = true;
            Assert.True(solutionBuild.ExitCode == 0,
                $"Solution failed to build after generating slices. Left at {outputDirectory}{Environment.NewLine}{solutionBuild.Output}");
        }
        catch
        {
            keepForInspection = true;
            throw;
        }
        finally
        {
            if (!keepForInspection)
            {
                try { Directory.Delete(outputDirectory, recursive: true); } catch { /* best effort */ }
            }
        }
    }

    // ---- HTTP helpers -------------------------------------------------------------------------

    private static HttpClient NewClient(Uri baseAddress, CookieContainer? cookies = null)
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = cookies is not null,
            CookieContainer = cookies ?? new CookieContainer(),
        };
        return new HttpClient(handler) { BaseAddress = baseAddress, Timeout = TimeSpan.FromSeconds(60) };
    }

    /// <summary>Asserts the status code and returns the body; the body is in the message on failure.</summary>
    private static async Task<string> AssertStatusAsync(HttpStatusCode expected, HttpResponseMessage response, string what)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected,
            $"{what}: expected {(int)expected} {expected}, got {(int)response.StatusCode} {response.StatusCode}" +
            (response.Headers.Location is { } location ? $" (Location: {location})" : "") +
            $".{Environment.NewLine}{Truncate(body, 4000)}");
        return body;
    }

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..max] + $"... [{text.Length - max} more chars]";

    private sealed record Tokens(string AccessToken, string RefreshToken);

    private static async Task<Tokens> LoginForTokensAsync(HttpClient api, string email)
    {
        using var login = await api.PostAsJsonAsync("identity/login", new { email, password = Password });
        await AssertStatusAsync(HttpStatusCode.OK, login, "POST /identity/login");
        var tokens = await ReadTokensAsync(login);
        Assert.False(string.IsNullOrEmpty(tokens.AccessToken), "Login returned no accessToken.");
        Assert.False(string.IsNullOrEmpty(tokens.RefreshToken), "Login returned no refreshToken.");
        return tokens;
    }

    private static async Task<Tokens> ReadTokensAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        string Read(string name) =>
            json.RootElement.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";
        return new Tokens(Read("accessToken"), Read("refreshToken"));
    }

    // ---- Dev email sender output --------------------------------------------------------------

    /// <summary>
    /// Files written by the generated DevEmailSender. It writes to
    /// <c>Path.Combine(AppContext.BaseDirectory, "sent-emails")</c>, i.e. under the host's build
    /// output (bin/Debug/{tfm}/sent-emails), not the content root itself.
    /// </summary>
    private static HashSet<string> SentEmails(GeneratedAppHost host)
    {
        var bin = Path.Combine(host.ContentRoot, "bin");
        if (!Directory.Exists(bin)) return [];
        return Directory.GetDirectories(bin, "sent-emails", SearchOption.AllDirectories)
            .SelectMany(dir => Directory.GetFiles(dir))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static string ReadSingleNewConfirmationLink(GeneratedAppHost host, HashSet<string> before)
    {
        var added = SentEmails(host).Except(before, StringComparer.OrdinalIgnoreCase).ToList();
        Assert.True(added.Count == 1,
            $"Expected exactly one new file in {Path.GetFileName(host.ContentRoot)}'s sent-emails/, found {added.Count}: {string.Join(", ", added)}");

        var html = File.ReadAllText(added[0]);
        // The sender HTML-encodes the link (Identity passes it through HtmlEncoder), so & arrives as &amp;.
        var link = Regex.Matches(html, @"https?://[^\s<""']+")
            .Select(m => WebUtility.HtmlDecode(m.Value))
            .FirstOrDefault(url => url.Contains("confirm", StringComparison.OrdinalIgnoreCase));
        Assert.True(link is not null, $"No confirmation link in {added[0]}:{Environment.NewLine}{html}");
        return link!;
    }

    /// <summary>Keeps the link's path and query but points it at the host under test.</summary>
    private static Uri RebaseOnto(Uri baseAddress, string link) =>
        new(baseAddress, new Uri(link, UriKind.Absolute).PathAndQuery);

    // ---- Static SSR forms ---------------------------------------------------------------------

    private static Func<string, string, bool> HasInput(string name) =>
        (_, body) => Regex.IsMatch(body, $@"(?<![\w-])name=""{Regex.Escape(name)}""");

    private static Func<string, string, bool> HasAction(string action) =>
        (formTag, _) => AttributeValue(formTag, "action") is { } value &&
                        value.TrimStart('/').Equals(action, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// GETs <paramref name="path"/>, finds the form matching <paramref name="formMatch"/>, and posts it
    /// back with its hidden fields (antiforgery token, Blazor's <c>_handler</c> form name) plus
    /// <paramref name="fields"/>.
    /// </summary>
    private static async Task<HttpResponseMessage> SubmitFormAsync(HttpClient client, string path,
        Func<string, string, bool> formMatch, Dictionary<string, string> fields)
    {
        string page;
        using (var get = await client.GetAsync(path))
            page = await AssertStatusAsync(HttpStatusCode.OK, get, $"GET /{path}");

        var formFields = ReadForm(page, formMatch, $"the form on /{path}", out var action);
        Assert.True(formFields.ContainsKey("_handler"), $"The form on /{path} has no _handler field.");
        foreach (var (name, value) in fields)
            formFields[name] = value;

        return await client.PostAsync(string.IsNullOrEmpty(action) ? path : action, new FormUrlEncodedContent(formFields));
    }

    /// <summary>Returns the hidden inputs of the first matching form; asserts it carries an antiforgery token.</summary>
    private static Dictionary<string, string> ReadForm(string html, Func<string, string, bool> formMatch,
        string description, out string? action)
    {
        var form = Regex.Matches(html, @"(<form\b[^>]*>)(.*?)</form>", RegexOptions.Singleline | RegexOptions.IgnoreCase)
            .FirstOrDefault(m => formMatch(m.Groups[1].Value, m.Groups[2].Value));
        Assert.True(form is not null, $"Could not find {description}.{Environment.NewLine}{Truncate(html, 4000)}");

        action = AttributeValue(form!.Groups[1].Value, "action")?.TrimStart('/');
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match input in Regex.Matches(form.Groups[2].Value, @"<input\b[^>]*>", RegexOptions.IgnoreCase))
        {
            if (!string.Equals(AttributeValue(input.Value, "type"), "hidden", StringComparison.OrdinalIgnoreCase)) continue;
            if (AttributeValue(input.Value, "name") is not { Length: > 0 } name) continue;
            fields[name] = AttributeValue(input.Value, "value") ?? "";
        }

        Assert.True(fields.TryGetValue("__RequestVerificationToken", out var token) && token.Length > 0,
            $"{description} has no __RequestVerificationToken.{Environment.NewLine}{form.Value}");
        return fields;
    }

    private static string? AttributeValue(string tag, string attribute)
    {
        var match = Regex.Match(tag, $@"(?<![\w-]){Regex.Escape(attribute)}=""([^""]*)""", RegexOptions.IgnoreCase);
        return match.Success ? WebUtility.HtmlDecode(match.Groups[1].Value) : null;
    }

    // ---- Running both hosts -------------------------------------------------------------------

    /// <summary>
    /// WebAPI and WebPortal of one built project, sharing one fresh database. WebAPI starts first
    /// so its startup migration finishes before WebPortal runs its own against the same database.
    /// </summary>
    private sealed class RunningApp : IAsyncDisposable
    {
        private readonly string _dataDirectory;

        private RunningApp(string dataDirectory) => _dataDirectory = dataDirectory;

        public GeneratedAppHost Api { get; private set; } = null!;
        public GeneratedAppHost Portal { get; private set; } = null!;

        public static async Task<RunningApp> StartAsync(BuiltProject project, DatabaseProvider databaseProvider,
            IReadOnlyDictionary<string, string>? extraEnvironment = null, bool apiOnly = false,
            IReadOnlyDictionary<string, string>? portalOnlyEnvironment = null)
        {
            var dataDirectory = Path.Combine(Path.GetTempPath(), $"vs-rt-data-{Guid.NewGuid():N}");
            Directory.CreateDirectory(dataDirectory);
            var app = new RunningApp(dataDirectory);

            var connectionString = databaseProvider == DatabaseProvider.SqlServer
                ? Environment.GetEnvironmentVariable(SqlServerEnvVar)!
                : $"Data Source={dataDirectory}/app.db";
            var env = new Dictionary<string, string> { ["ConnectionStrings__DefaultConnection"] = connectionString };
            foreach (var (key, value) in extraEnvironment ?? new Dictionary<string, string>())
                env[key] = value;

            using var startup = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            try
            {
                app.Api = await GeneratedAppHost.StartAsync(project.WebApiDirectory, GeneratedAppHost.FreeLoopbackUrl(), env, startup.Token);
                if (!apiOnly)
                {
                    var portalEnv = new Dictionary<string, string>(env);
                    foreach (var (key, value) in portalOnlyEnvironment ?? new Dictionary<string, string>())
                        portalEnv[key] = value;
                    app.Portal = await GeneratedAppHost.StartAsync(project.WebPortalDirectory, GeneratedAppHost.FreeLoopbackUrl(), portalEnv, startup.Token);
                }
                return app;
            }
            catch
            {
                await app.DisposeAsync();
                throw;
            }
        }

        /// <summary>Re-throws any failure with both hosts' captured output appended.</summary>
        public async Task WithHostOutputOnFailureAsync(Func<Task> body)
        {
            try
            {
                await body();
            }
            catch (Exception ex)
            {
                throw new XunitException(
                    $"{ex.Message}{Environment.NewLine}" +
                    $"----- WebAPI output -----{Environment.NewLine}{Tail(Api?.Output)}{Environment.NewLine}" +
                    $"----- WebPortal output -----{Environment.NewLine}{Tail(Portal?.Output)}", ex);
            }

            static string Tail(string? output)
            {
                const int max = 64 * 1024;
                if (output is null || output.Length <= max) return output ?? "";
                return $"[... {output.Length - max} earlier chars]" + output[^max..];
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (Portal is not null) await Portal.DisposeAsync();
            if (Api is not null) await Api.DisposeAsync();
            try { Directory.Delete(_dataDirectory, recursive: true); } catch { /* best effort */ }
        }
    }
}

public sealed record BuiltProject(string SolutionDirectory, string WebApiDirectory, string WebPortalDirectory);

/// <summary>
/// Generates and builds each runtime-test configuration once per test run (generation plus a full
/// solution build is the slow part), shared by the tests of <see cref="RuntimeIdentityFlowTests"/>.
/// Those tests run sequentially, so a shared build output (and its sent-emails/ folder) is safe.
/// A project whose build failed is left on disk for inspection.
/// </summary>
public sealed class RuntimeProjectFixture : IDisposable
{
    private readonly ConcurrentDictionary<string, Lazy<Task<BuiltProject>>> _projects = new();
    private readonly ConcurrentBag<string> _directoriesToDelete = [];

    /// <summary>
    /// <paramref name="withFakeExternalAuth"/> copies Fakes/FakeExternalAuthStartup.cs.txt into the
    /// generated WebAPI and WebPortal projects before the build (a separate cache entry, so other tests'
    /// builds never contain it). Each host loads it only when started with
    /// <see cref="FakeExternalAuthEnvironment"/> or <see cref="FakeExternalAuthPortalEnvironment"/>.
    /// </summary>
    public Task<BuiltProject> GetAsync(DotNetVersion dotNetVersion, DatabaseProvider databaseProvider, bool includeAuthentication,
        ExternalProviders externalProviders = ExternalProviders.None, bool withFakeExternalAuth = false) =>
        _projects.GetOrAdd($"{dotNetVersion}-{databaseProvider}-{includeAuthentication}-{(int)externalProviders}-fake={withFakeExternalAuth}",
            _ => new Lazy<Task<BuiltProject>>(() => GenerateAndBuildAsync(dotNetVersion, databaseProvider, includeAuthentication, externalProviders, withFakeExternalAuth))).Value;

    public const string ProjectName = "RtProbe";

    /// <summary>The generated WebAPI's default mobile redirect ({CallbackScheme}://auth).</summary>
    public static readonly string MobileRedirectUri = TemplateParameters.CallbackScheme(ProjectName) + "://auth";

    /// <summary>Environment that activates the injected fake provider in the WebAPI host.</summary>
    public static IReadOnlyDictionary<string, string> FakeExternalAuthEnvironment { get; } = new Dictionary<string, string>
    {
        ["ASPNETCORE_HOSTINGSTARTUPASSEMBLIES"] = $"{ProjectName}.WebAPI",
    };

    /// <summary>
    /// Environment that activates the injected fake provider in the WebPortal host. Google keys are
    /// configured too: the portal fake borrows the OnRemoteFailure handler the generated Program.cs gives
    /// Google (a local function there), so remote failures run the generated code.
    /// </summary>
    public static IReadOnlyDictionary<string, string> FakeExternalAuthPortalEnvironment { get; } = new Dictionary<string, string>
    {
        ["ASPNETCORE_HOSTINGSTARTUPASSEMBLIES"] = $"{ProjectName}.WebPortal",
        ["Authentication__Google__ClientId"] = "fake-test-client-id",
        ["Authentication__Google__ClientSecret"] = "fake-test-client-secret",
    };

    private static string FakeExternalAuthSource()
    {
        // Templates live at <repo>/src/VanillaStudio/Templates; the fake at <repo>/tests/VanillaSlice.Tests/Fakes.
        var repo = Path.GetFullPath(Path.Combine(TemplateTestFixture.TemplatesPath, "..", "..", ".."));
        return Path.Combine(repo, "tests", "VanillaSlice.Tests", "Fakes", "FakeExternalAuthStartup.cs.txt");
    }

    private async Task<BuiltProject> GenerateAndBuildAsync(DotNetVersion dotNetVersion, DatabaseProvider databaseProvider,
        bool includeAuthentication, ExternalProviders externalProviders, bool withFakeExternalAuth)
    {
        var outputDirectory = Path.Combine(Path.GetTempPath(), $"vs-rt-{Guid.NewGuid():N}");
        Directory.CreateDirectory(outputDirectory);

        var config = new ProjectConfiguration
        {
            ProjectName = ProjectName,
            RootNamespace = ProjectName,
            OutputDirectory = outputDirectory,
            DotNetVersion = dotNetVersion,
            DatabaseProvider = databaseProvider,
            UIFramework = UIFramework.Bootstrap,
            RenderingMode = RenderingMode.Auto,
            IncludeAuthentication = includeAuthentication,
            ExternalProviders = externalProviders,
            EmailProvider = EmailProvider.Dev,
            IncludeWebProject = true,
            IncludeHybridMaui = false,
            IncludeMauiNative = false,
            UseAspireOrchestration = false,
        };

        await GeneratedProjectHarness.GenerateToDiskAsync(config);

        if (withFakeExternalAuth)
        {
            var webApiDirectory = Path.GetDirectoryName(
                Directory.GetFiles(outputDirectory, "*.WebAPI.csproj", SearchOption.AllDirectories).Single())!;
            var fake = (await File.ReadAllTextAsync(FakeExternalAuthSource()))
                .Replace("__ProjectName__", ProjectName)
                .Replace("__MobileRedirectUri__", MobileRedirectUri);
            await File.WriteAllTextAsync(Path.Combine(webApiDirectory, "FakeExternalAuthStartup.cs"), fake);

            var webPortalDirectory = Path.GetDirectoryName(
                Directory.GetFiles(outputDirectory, "*.WebPortal.csproj", SearchOption.AllDirectories).Single())!;
            await File.WriteAllTextAsync(Path.Combine(webPortalDirectory, "FakeExternalAuthStartup.cs"),
                "#define VANILLASLICE_FAKE_PORTAL" + Environment.NewLine + fake);
        }

        var solution = Directory.GetFiles(outputDirectory, "*.sln", SearchOption.TopDirectoryOnly).Single();
        var build = await DotNetProcessRunner.RunAsync("dotnet", $"build \"{solution}\" --nodereuse:false", outputDirectory);
        if (build.ExitCode != 0)
            throw new InvalidOperationException(
                $"Generated project ({dotNetVersion}, {databaseProvider}, auth={includeAuthentication}, providers={externalProviders}, fake={withFakeExternalAuth}) failed to build. " +
                $"Left at {outputDirectory}{Environment.NewLine}{build.Output}");

        _directoriesToDelete.Add(outputDirectory);
        return new BuiltProject(
            outputDirectory,
            Path.GetDirectoryName(Directory.GetFiles(outputDirectory, "*.WebAPI.csproj", SearchOption.AllDirectories).Single())!,
            Path.GetDirectoryName(Directory.GetFiles(outputDirectory, "*.WebPortal.csproj", SearchOption.AllDirectories).Single())!);
    }

    public void Dispose()
    {
        foreach (var directory in _directoriesToDelete)
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
    }
}
