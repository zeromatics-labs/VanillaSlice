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
                Assert.True(response.StatusCode != HttpStatusCode.Unauthorized,
                    $"POST /api/ProductForm with a bearer token returned 401.{Environment.NewLine}{await response.Content.ReadAsStringAsync()}");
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
            IReadOnlyDictionary<string, string>? extraEnvironment = null)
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
                app.Portal = await GeneratedAppHost.StartAsync(project.WebPortalDirectory, GeneratedAppHost.FreeLoopbackUrl(), env, startup.Token);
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
                    $"----- WebAPI output -----{Environment.NewLine}{Api?.Output}{Environment.NewLine}" +
                    $"----- WebPortal output -----{Environment.NewLine}{Portal?.Output}", ex);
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

    public Task<BuiltProject> GetAsync(DotNetVersion dotNetVersion, DatabaseProvider databaseProvider, bool includeAuthentication,
        ExternalProviders externalProviders = ExternalProviders.None) =>
        _projects.GetOrAdd($"{dotNetVersion}-{databaseProvider}-{includeAuthentication}-{(int)externalProviders}",
            _ => new Lazy<Task<BuiltProject>>(() => GenerateAndBuildAsync(dotNetVersion, databaseProvider, includeAuthentication, externalProviders))).Value;

    private async Task<BuiltProject> GenerateAndBuildAsync(DotNetVersion dotNetVersion, DatabaseProvider databaseProvider,
        bool includeAuthentication, ExternalProviders externalProviders)
    {
        var outputDirectory = Path.Combine(Path.GetTempPath(), $"vs-rt-{Guid.NewGuid():N}");
        Directory.CreateDirectory(outputDirectory);

        var config = new ProjectConfiguration
        {
            ProjectName = "RtProbe",
            RootNamespace = "RtProbe",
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

        var solution = Directory.GetFiles(outputDirectory, "*.sln", SearchOption.TopDirectoryOnly).Single();
        var build = await DotNetProcessRunner.RunAsync("dotnet", $"build \"{solution}\" --nodereuse:false", outputDirectory);
        if (build.ExitCode != 0)
            throw new InvalidOperationException(
                $"Generated project ({dotNetVersion}, {databaseProvider}, auth={includeAuthentication}, providers={externalProviders}) failed to build. " +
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
