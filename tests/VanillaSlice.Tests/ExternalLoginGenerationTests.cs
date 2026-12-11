using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using ZKnow.VanillaStudio.Models;
using ZKnow.VanillaStudio.Services;

namespace VanillaSlice.Tests;

/// <summary>
/// Generation-level checks for social sign-in (spec §5.1–§5.3, §5.7). The linking policy itself
/// (§5.5) is exercised against a real Identity store by <see cref="ExternalAccountLinkerPolicyTests"/>.
/// </summary>
public class ExternalLoginGenerationTests
{
    private const string ConflictCopy =
        "An account with this email already exists. Sign in with your password, then add {Provider} under Manage → External logins.";

    private static TemplateEngineService Engine() =>
        new(NullLogger<TemplateEngineService>.Instance, TemplateTestFixture.TemplatesPath);

    private static ProjectConfiguration Config(
        ExternalProviders providers,
        bool auth = true,
        bool hybridMaui = false,
        bool mauiNative = false) => new()
    {
        ProjectName = "Social",
        RootNamespace = "Social",
        DotNetVersion = DotNetVersion.Net10,
        IncludeAuthentication = auth,
        RenderingMode = RenderingMode.Auto,
        DatabaseProvider = DatabaseProvider.SQLite,
        IncludeHybridMaui = hybridMaui,
        IncludeMauiNative = mauiNative,
        ExternalProviders = providers,
    };

    private static Task<List<GeneratedFile>> WebPortal(ProjectConfiguration c) =>
        new WebPortalProjectsGenerator(NullLogger<WebPortalProjectsGenerator>.Instance, Engine())
            .GenerateWebPortalProjectAsync(c);

    private static Task<List<GeneratedFile>> WebApi(ProjectConfiguration c) =>
        new InfrastructureProjectsGenerator(NullLogger<InfrastructureProjectsGenerator>.Instance, Engine())
            .GenerateWebAPIProjectAsync(c);

    private static Task<List<GeneratedFile>> ServerDataServices(ProjectConfiguration c) =>
        new PlatformProjectsGenerator(NullLogger<PlatformProjectsGenerator>.Instance, Engine())
            .GenerateServerDataServicesProjectAsync(c);

    private static async Task<(string Portal, string Api)> Programs(ProjectConfiguration c) =>
        (TemplateTestFixture.FileContent(await WebPortal(c), "WebPortal/Program.cs"),
         TemplateTestFixture.FileContent(await WebApi(c), "WebAPI/Program.cs"));

    // ---- Wizard / configuration (§5.1) ---------------------------------------------------------

    [Fact]
    public void Apple_is_forced_when_social_and_ios_host()
    {
        var c = Config(ExternalProviders.Google, hybridMaui: true);
        Assert.True(c.EffectiveExternalProviders.HasFlag(ExternalProviders.Apple));
        Assert.True(c.EffectiveExternalProviders.HasFlag(ExternalProviders.Google));
    }

    [Fact]
    public void Apple_is_forced_for_microsoft_with_maui_native()
    {
        var c = Config(ExternalProviders.Microsoft, mauiNative: true);
        Assert.Equal(ExternalProviders.Microsoft | ExternalProviders.Apple, c.EffectiveExternalProviders);
    }

    [Fact]
    public void Apple_not_forced_without_maui()
    {
        var c = Config(ExternalProviders.Google | ExternalProviders.Microsoft);
        Assert.False(c.EffectiveExternalProviders.HasFlag(ExternalProviders.Apple));
    }

    [Fact]
    public void Apple_not_forced_without_another_social_provider()
    {
        Assert.Equal(ExternalProviders.None, Config(ExternalProviders.None, hybridMaui: true).EffectiveExternalProviders);
        Assert.Equal(ExternalProviders.Apple, Config(ExternalProviders.Apple).EffectiveExternalProviders);
    }

    [Fact]
    public void Shared_parameters_expose_effective_providers()
    {
        var p = TemplateParameters.Shared(Config(ExternalProviders.Google, hybridMaui: true));
        Assert.Equal("True", p["IncludeGoogle"]);
        Assert.Equal("False", p["IncludeMicrosoft"]);
        Assert.Equal("True", p["IncludeApple"]);
        Assert.Equal("True", p["IncludeExternalLogin"]);
    }

    [Fact]
    public void Shared_provider_flags_are_false_when_auth_is_off()
    {
        var p = TemplateParameters.Shared(Config(
            ExternalProviders.Google | ExternalProviders.Microsoft | ExternalProviders.Apple, auth: false));
        Assert.Equal("False", p["IncludeGoogle"]);
        Assert.Equal("False", p["IncludeMicrosoft"]);
        Assert.Equal("False", p["IncludeApple"]);
        Assert.Equal("False", p["IncludeExternalLogin"]);
    }

    [Fact]
    public void Shared_external_login_is_false_without_providers()
    {
        Assert.Equal("False", TemplateParameters.Shared(Config(ExternalProviders.None))["IncludeExternalLogin"]);
    }

    [Fact]
    public void Wizard_shows_provider_checkboxes()
    {
        var src = File.ReadAllText(Path.Combine(
            TemplateTestFixture.TemplatesPath, "..", "Components", "Pages", "ProjectWizard.razor"));
        Assert.Contains("ExternalProviders.Google", src);
        Assert.Contains("ExternalProviders.Microsoft", src);
        Assert.Contains("ExternalProviders.Apple", src);
        Assert.Contains(
            "Required by App Store Review Guideline 4.8 when another social sign-in is offered in an iOS app.", src);
    }

    // ---- Server registration (§5.2) ------------------------------------------------------------

    [Fact]
    public async Task Only_selected_providers_are_registered()
    {
        var (portal, api) = await Programs(Config(ExternalProviders.Google));
        foreach (var program in new[] { portal, api })
        {
            Assert.Contains("AddGoogle(", program);
            Assert.DoesNotContain("AddMicrosoftAccount(", program);
            Assert.DoesNotContain("AddApple(", program);
        }
    }

    [Fact]
    public async Task All_selected_providers_are_registered_on_both_hosts()
    {
        var (portal, api) = await Programs(Config(
            ExternalProviders.Google | ExternalProviders.Microsoft | ExternalProviders.Apple));
        foreach (var program in new[] { portal, api })
        {
            Assert.Contains("AddGoogle(", program);
            Assert.Contains("AddMicrosoftAccount(", program);
            Assert.Contains("AddApple(", program);
            Assert.Contains("UsePrivateKey(", program);
        }
        Assert.DoesNotContain("AddIdentityApiEndpoints", portal);
    }

    [Fact]
    public async Task Providers_register_only_when_configured()
    {
        var (portal, api) = await Programs(Config(
            ExternalProviders.Google | ExternalProviders.Microsoft | ExternalProviders.Apple));
        foreach (var program in new[] { portal, api })
        {
            Assert.Contains("Authentication:Google:ClientId", program);
            Assert.Contains("Authentication:Google:ClientSecret", program);
            Assert.Contains("Authentication:Microsoft:ClientId", program);
            Assert.Contains("Authentication:Microsoft:ClientSecret", program);
            Assert.Contains("Authentication:Apple:ClientId", program);
            Assert.Contains("Authentication:Apple:TeamId", program);
            Assert.Contains("Authentication:Apple:KeyId", program);
            Assert.Contains("Authentication:Apple:PrivateKeyPath", program);
            // Every Add* call sits behind a configuration check.
            Assert.Matches(new Regex(@"is \{ Length: > 0 \}[^;]*?\{\s*externalAuth\.AddGoogle\(", RegexOptions.Singleline), program);
        }
    }

    [Fact]
    public async Task Google_maps_email_verified_claim()
    {
        var (portal, api) = await Programs(Config(ExternalProviders.Google));
        foreach (var program in new[] { portal, api })
            Assert.Contains("ClaimActions.MapJsonKey(\"email_verified\", \"email_verified\")", program);
    }

    [Fact]
    public async Task External_cookie_is_cross_site_only_with_apple()
    {
        var (portal, api) = await Programs(Config(ExternalProviders.Apple));
        foreach (var program in new[] { portal, api })
        {
            Assert.Contains("ConfigureExternalCookie", program);
            Assert.Contains("SameSiteMode.None", program);
            Assert.Contains("CookieSecurePolicy.Always", program);
        }

        var (portalNoApple, apiNoApple) = await Programs(Config(ExternalProviders.Google));
        Assert.DoesNotContain("ConfigureExternalCookie", portalNoApple);
        Assert.DoesNotContain("ConfigureExternalCookie", apiNoApple);
    }

    [Fact]
    public async Task No_provider_code_without_external_login()
    {
        foreach (var c in new[] { Config(ExternalProviders.None), Config(ExternalProviders.Google, auth: false) })
        {
            var (portal, api) = await Programs(c);
            foreach (var program in new[] { portal, api })
            {
                Assert.DoesNotContain("externalAuth", program);
                Assert.DoesNotContain("ExternalAccountLinker", program);
                Assert.DoesNotContain("Authentication:", program);
            }
        }
    }

    [Fact]
    public async Task Provider_packages_follow_selection()
    {
        var c = Config(ExternalProviders.Google | ExternalProviders.Apple);
        var portalProj = TemplateTestFixture.FileContent(await WebPortal(c), ".WebPortal.csproj");
        var apiProj = TemplateTestFixture.FileContent(await WebApi(c), ".WebAPI.csproj");
        foreach (var proj in new[] { portalProj, apiProj })
        {
            Assert.Contains($"Include=\"Microsoft.AspNetCore.Authentication.Google\" Version=\"{c.AspNetCoreVersion}\"", proj);
            Assert.Contains($"Include=\"AspNet.Security.OAuth.Apple\" Version=\"{c.AppleAuthVersion}\"", proj);
            Assert.DoesNotContain("Microsoft.AspNetCore.Authentication.MicrosoftAccount", proj);
        }
    }

    [Fact]
    public async Task Development_settings_ship_empty_keys_for_selected_providers_only()
    {
        var c = Config(ExternalProviders.Google | ExternalProviders.Microsoft);
        var settings = new[]
        {
            TemplateTestFixture.FileContent(await WebPortal(c), "WebPortal/appsettings.Development.json"),
            TemplateTestFixture.FileContent(await WebApi(c), "WebAPI/appsettings.Development.json"),
        };
        foreach (var json in settings)
        {
            using var doc = JsonDocument.Parse(json);
            var auth = doc.RootElement.GetProperty("Authentication");
            Assert.Contains("user-secrets", auth.GetProperty("//").GetString());
            Assert.Equal("", auth.GetProperty("Google").GetProperty("ClientId").GetString());
            Assert.Equal("", auth.GetProperty("Google").GetProperty("ClientSecret").GetString());
            Assert.Equal("", auth.GetProperty("Microsoft").GetProperty("ClientId").GetString());
            Assert.False(auth.TryGetProperty("Apple", out _));
        }

        var none = TemplateTestFixture.FileContent(await WebPortal(Config(ExternalProviders.None)), "WebPortal/appsettings.Development.json");
        using (var doc = JsonDocument.Parse(none))
            Assert.False(doc.RootElement.TryGetProperty("Authentication", out _));
    }

    // ---- Linker and web flow (§5.3, §5.5, §5.7) -------------------------------------------------

    [Fact]
    public async Task Linker_generated_only_with_external_login()
    {
        const string linker = "Identity/ExternalAccountLinker.cs";
        Assert.True(TemplateTestFixture.HasFile(await ServerDataServices(Config(ExternalProviders.Google)), linker));
        Assert.False(TemplateTestFixture.HasFile(await ServerDataServices(Config(ExternalProviders.None)), linker));
        Assert.False(TemplateTestFixture.HasFile(await ServerDataServices(Config(ExternalProviders.Google, auth: false)), linker));
    }

    [Fact]
    public async Task Linker_never_trusts_microsoft_email()
    {
        var src = TemplateTestFixture.FileContent(
            await ServerDataServices(Config(ExternalProviders.Microsoft)), "Identity/ExternalAccountLinker.cs");
        Assert.Contains("namespace Social.Server.DataServices.Identity", src);
        Assert.Contains("\"email_verified\"", src);
        Assert.DoesNotContain("{{", src);
    }

    [Fact]
    public async Task Linker_is_registered_on_both_hosts()
    {
        var (portal, api) = await Programs(Config(ExternalProviders.Microsoft));
        Assert.Contains("AddScoped<ExternalAccountLinker>()", portal);
        Assert.Contains("AddScoped<ExternalAccountLinker>()", api);
    }

    [Fact]
    public async Task Web_external_login_delegates_to_linker()
    {
        var page = TemplateTestFixture.FileContent(
            await WebPortal(Config(ExternalProviders.Google)), "Account/Pages/ExternalLogin.razor");

        Assert.Contains("ExternalAccountLinker", page);
        Assert.Contains("ResolveAsync(", page);
        Assert.Contains("ExternalLinkMode.Web", page);
        var copy = Regex.Escape(ConflictCopy).Replace(Regex.Escape("{Provider}"), @"@[\w.]+");
        Assert.Matches(new Regex(copy), page);
        Assert.DoesNotContain("{{", page);
    }

    // R18: no external sign-in on the page bypasses two-factor, the already-linked fast path included.
    [Fact]
    public async Task Web_external_login_never_bypasses_two_factor()
    {
        var page = TemplateTestFixture.FileContent(
            await WebPortal(Config(ExternalProviders.Google)), "Account/Pages/ExternalLogin.razor");
        Assert.DoesNotContain("bypassTwoFactor: true", page);
        Assert.Equal(2, Regex.Matches(page, @"bypassTwoFactor: false\)").Count);
        Assert.Contains("result.RequiresTwoFactor", page);
        Assert.Contains("\"Account/LoginWith2fa\"", page);
    }

    [Fact]
    public async Task Web_external_login_keeps_scaffold_flow_without_providers()
    {
        var page = TemplateTestFixture.FileContent(
            await WebPortal(Config(ExternalProviders.None)), "Account/Pages/ExternalLogin.razor");
        Assert.DoesNotContain("ExternalAccountLinker", page);
        Assert.Contains("ExternalLoginSignInAsync", page);
        // Without a social provider the page is the unmodified scaffold, fast path included.
        Assert.Contains("bypassTwoFactor: true);", page);
        Assert.DoesNotContain("bypassTwoFactor: false", page);
        Assert.DoesNotContain("RedirectToLoginWith2fa", page);
        Assert.DoesNotContain("{{", page);
    }

    [Fact]
    public void Scaffold_patch_register_lists_ExternalLogin()
    {
        var register = File.ReadAllText(Path.Combine(
            TemplateTestFixture.TemplatesPath, "WebPortal", "Components", "Account", "SCAFFOLD-PATCHES.md"));
        Assert.Contains("ExternalLogin.razor_", register);
        Assert.Contains("ExternalAccountLinker", register);
    }

    // ---- Account page styling (§6) --------------------------------------------------------------

    /// <summary>Class names used by the scaffolded Account pages (dynamic alert-@x expanded).</summary>
    private static readonly string[] AccountClassInventory =
    [
        "alert", "alert-danger", "alert-info", "alert-success", "alert-warning", "btn", "btn-danger",
        "btn-lg", "btn-link", "btn-primary", "checkbox", "col-lg-3", "col-lg-4", "col-lg-6", "col-lg-9",
        "col-lg-offset-2", "col-md-12", "col-md-4", "col-md-6", "col-xl-6", "control-label", "d-flex",
        "darker-border-checkbox", "flex-column", "font-weight-bold", "form-check-input", "form-control",
        "form-floating", "form-horizontal", "form-label", "glyphicon", "glyphicon-warning-sign", "h-100",
        "input-group", "input-group-append", "input-group-text", "list", "mb-3", "mt-2", "mx-auto", "nav",
        "nav-item", "nav-link", "nav-pills", "recovery-code", "row", "table", "text-danger", "text-info",
        "text-secondary", "text-success", "w-100",
    ];

    private static Task<List<GeneratedFile>> PortalWith(UIFramework ui, bool auth = true)
    {
        var c = Config(ExternalProviders.Google, auth);
        c.UIFramework = ui;
        return WebPortal(c);
    }

    [Fact]
    public async Task Account_pages_use_AccountLayout()
    {
        var files = await PortalWith(UIFramework.Bootstrap);
        var layout = TemplateTestFixture.FileContent(files, "Account/Shared/AccountLayout.razor");
        Assert.Contains("@inherits LayoutComponentBase", layout);
        Assert.Contains("@layout Social.WebPortal.Client.Layout.MainLayout", layout);
        Assert.Contains("<div class=\"account-pages\">@Body</div>", layout);
        Assert.Contains("@layout AccountLayout", TemplateTestFixture.FileContent(files, "Account/Pages/_Imports.razor"));
    }

    [Fact]
    public async Task ManageLayout_nests_in_AccountLayout()
    {
        var manage = TemplateTestFixture.FileContent(
            await PortalWith(UIFramework.Bootstrap), "Account/Shared/ManageLayout.razor");
        Assert.Contains("@layout AccountLayout", manage);
        Assert.DoesNotContain("MainLayout", manage);
    }

    [Theory]
    [InlineData(UIFramework.TailwindCSS)]
    [InlineData(UIFramework.FluentUI)]
    [InlineData(UIFramework.MudBlazor)]
    [InlineData(UIFramework.Radzen)]
    public async Task Account_css_rules_are_scoped(UIFramework ui)
    {
        var css = TemplateTestFixture.FileContent(await PortalWith(ui), "wwwroot/css/account.css");
        Assert.DoesNotContain("{{", css);
        var stripped = Regex.Replace(css, @"/\*.*?\*/", "", RegexOptions.Singleline);
        // Selector lines sit at column 0 (declarations are indented; closing braces and @media wrappers are not rules).
        var selectors = stripped.Split('\n').Select(l => l.TrimEnd('\r'))
            .Where(l => l.Length > 0 && !char.IsWhiteSpace(l[0]) && l[0] != '}' && !l.StartsWith("@media")).ToList();
        Assert.NotEmpty(selectors);
        Assert.All(selectors, l => Assert.StartsWith(".account-pages", l));
    }

    [Theory]
    [InlineData(UIFramework.TailwindCSS)]
    [InlineData(UIFramework.FluentUI)]
    public async Task Account_css_covers_inventory(UIFramework ui)
    {
        var css = TemplateTestFixture.FileContent(await PortalWith(ui), "wwwroot/css/account.css");
        foreach (var cls in AccountClassInventory)
            Assert.Matches(new Regex(@"\." + Regex.Escape(cls) + @"(?![\w-])"), css);
    }

    [Fact]
    public async Task Account_css_wiring_per_framework()
    {
        // Tailwind compiles account.css into app-tailwind.css (raw @apply is never served);
        // every other framework links it directly under the auth gate.
        var tw = await PortalWith(UIFramework.TailwindCSS);
        Assert.Contains("@import \"../wwwroot/css/account.css\"", TemplateTestFixture.FileContent(tw, "Styles/app.css"));
        Assert.DoesNotContain("account.css", TemplateTestFixture.FileContent(tw, "Components/App.razor"));

        foreach (var ui in new[] { UIFramework.Bootstrap, UIFramework.FluentUI, UIFramework.MudBlazor, UIFramework.Radzen })
        {
            var app = TemplateTestFixture.FileContent(await PortalWith(ui), "Components/App.razor");
            Assert.Contains("css/account.css", app);
        }

        // Auth off: no account.css, no link, no import.
        var off = await PortalWith(UIFramework.TailwindCSS, auth: false);
        Assert.False(TemplateTestFixture.HasFile(off, "css/account.css"));
        Assert.DoesNotContain("account.css", TemplateTestFixture.FileContent(off, "Styles/app.css"));
        var offBs = await PortalWith(UIFramework.Bootstrap, auth: false);
        Assert.DoesNotContain("account.css", TemplateTestFixture.FileContent(offBs, "Components/App.razor"));
    }

    // ---- Mobile endpoints on WebAPI (§5.4) ------------------------------------------------------

    [Theory]
    [InlineData("Social", "social.auth")]
    [InlineData("My.App_2", "myapp2.auth")]
    [InlineData("ZKnowledge.Enterprise", "zknowledgeenterprise.auth")]
    public void Shared_parameters_expose_callback_scheme(string projectName, string expected)
    {
        var c = Config(ExternalProviders.Google);
        c.ProjectName = projectName;
        Assert.Equal(expected, TemplateParameters.Shared(c)["CallbackScheme"]);
    }

    [Fact]
    public async Task Mobile_endpoints_generated_only_with_external_login()
    {
        string[] files = ["Identity/IdentityExternalEndpoints.cs", "Identity/ExternalLoginCodeStore.cs"];
        var withProviders = await WebApi(Config(ExternalProviders.Google));
        var none = await WebApi(Config(ExternalProviders.None));
        var authOff = await WebApi(Config(ExternalProviders.Google, auth: false));

        foreach (var file in files)
        {
            Assert.True(TemplateTestFixture.HasFile(withProviders, file), file);
            Assert.False(TemplateTestFixture.HasFile(none, file), file);
            Assert.False(TemplateTestFixture.HasFile(authOff, file), file);
            var src = TemplateTestFixture.FileContent(withProviders, file);
            Assert.Contains("namespace Social.WebAPI.Identity", src);
            Assert.DoesNotContain("{{", src);
        }
    }

    [Fact]
    public async Task WebApi_maps_mobile_endpoints_with_external_login()
    {
        var (_, api) = await Programs(Config(ExternalProviders.Apple));
        Assert.Contains("MapExternalIdentityEndpoints(", api);
        Assert.Contains("\"social.auth://auth\"", api);
        Assert.Contains("Authentication:MobileRedirectUri", api);
        Assert.Contains("AddDistributedMemoryCache()", api);
        Assert.Contains("ExternalLoginCodeStore", api);
        Assert.DoesNotContain("{{", api);

        var (_, apiWithout) = await Programs(Config(ExternalProviders.None));
        Assert.DoesNotContain("MapExternalIdentityEndpoints", apiWithout);
        Assert.DoesNotContain("ExternalLoginCodeStore", apiWithout);
        Assert.Contains("MapIdentityApi<ApplicationUser>()", apiWithout);
    }

    [Fact]
    public async Task Mobile_endpoints_follow_the_security_contract()
    {
        var files = await WebApi(Config(ExternalProviders.Google));
        var endpoints = TemplateTestFixture.FileContent(files, "Identity/IdentityExternalEndpoints.cs");
        var store = TemplateTestFixture.FileContent(files, "Identity/ExternalLoginCodeStore.cs");

        Assert.Contains("CryptographicOperations.FixedTimeEquals", endpoints);
        Assert.Contains("IdentityConstants.BearerScheme", endpoints);
        Assert.Contains("SignOutAsync(IdentityConstants.ExternalScheme)", endpoints);
        Assert.Contains("StringComparison.Ordinal", endpoints);
        Assert.Contains("GetExternalAuthenticationSchemesAsync", endpoints);
        // RedirectHttpResult logs its destination at Information; the callback's destination carries the
        // one-time code, so it must redirect through HttpResponse directly.
        Assert.DoesNotContain("Results.Redirect(", endpoints);
        Assert.DoesNotContain("TypedResults.Redirect(", endpoints);
        Assert.Contains("RandomNumberGenerator", store);
        Assert.Contains("TimeSpan.FromSeconds(60)", store);
        Assert.Contains("SemaphoreSlim", store);
    }

    // Ruling R14: every provider registration on both hosts turns a remote failure into a redirect
    // (back to the app on WebAPI, to the login page's status message on WebPortal), never a 500.
    [Fact]
    public async Task Every_provider_handles_remote_failure_on_both_hosts()
    {
        var all = Config(ExternalProviders.Google | ExternalProviders.Microsoft | ExternalProviders.Apple);
        var (portal, api) = await Programs(all);

        Assert.Equal(3, Regex.Matches(api, @"o\.Events\.OnRemoteFailure = remoteFailureToApp;").Count);
        Assert.Contains("IdentityExternalEndpoints.RemoteFailureToApp(mobileRedirectUri)", api);
        Assert.Contains("MapExternalIdentityEndpoints(mobileRedirectUri)", api);

        Assert.Equal(3, Regex.Matches(portal, @"o\.Events\.OnRemoteFailure = ExternalRemoteFailure;").Count);
        Assert.Contains("/Account/ExternalLogin?RemoteError=", portal);
        Assert.Contains("HandleResponse()", portal);

        var endpoints = TemplateTestFixture.FileContent(await WebApi(all), "Identity/IdentityExternalEndpoints.cs");
        Assert.Contains("HandleResponse()", endpoints);
        Assert.Contains("\"remote_failure\"", endpoints);
        Assert.DoesNotContain("Failure?.Message", endpoints);

        foreach (var single in new[] { ExternalProviders.Google, ExternalProviders.Microsoft, ExternalProviders.Apple })
        {
            var (p, a) = await Programs(Config(single));
            Assert.Single(Regex.Matches(a, "OnRemoteFailure"));
            Assert.Single(Regex.Matches(p, "OnRemoteFailure"));
        }
    }

    // Spec §9.3 as refined by Task 7: the fake provider lives only in the test project.
    [Fact]
    public async Task Generated_webapi_has_no_fake_provider_or_test_hooks()
    {
        var files = await WebApi(Config(ExternalProviders.Google | ExternalProviders.Microsoft | ExternalProviders.Apple));
        Assert.DoesNotContain(files, f => f.RelativePath.Contains("Testing", StringComparison.OrdinalIgnoreCase));
        foreach (var file in files)
        {
            Assert.DoesNotContain("\"Fake\"", file.Content);
            Assert.DoesNotContain("HostingStartup", file.Content);
            Assert.DoesNotContain("fake_email", file.Content);
        }
    }

    [Fact]
    public void Scaffold_patch_register_is_not_shipped_in_generated_projects()
    {
        var predicate = WebPortalProjectsGenerator.IncludeFileFor(Config(ExternalProviders.Google));
        Assert.False(predicate("Components/Account/SCAFFOLD-PATCHES.md"));
        Assert.True(predicate("Components/Account/Pages/ExternalLogin.razor_"));
    }

    // ---- MAUI clients (§5.6) --------------------------------------------------------------------

    private static Task<List<GeneratedFile>> Hybrid(ProjectConfiguration c) =>
        new HybridAppProjectsGenerator(Engine(), NullLogger<HybridAppProjectsGenerator>.Instance)
            .GenerateHybridAppProjectAsync(c);

    private static Task<List<GeneratedFile>> Native(ProjectConfiguration c) =>
        new MauiNativeAppProjectsGenerator(Engine(), NullLogger<MauiNativeAppProjectsGenerator>.Instance)
            .GenerateMauiNativeAppProjectAsync(c);

    private static Task<List<GeneratedFile>> ClientShared(ProjectConfiguration c) =>
        new PlatformProjectsGenerator(NullLogger<PlatformProjectsGenerator>.Instance, Engine())
            .GenerateClientSharedProjectAsync(c);

    private static async Task<List<(string App, List<GeneratedFile> Files)>> MauiApps(ProjectConfiguration c) =>
        [("HybridApp", await Hybrid(c)), ("MauiNativeApp", await Native(c))];

    [Theory]
    [InlineData("Acme.Shop", "acmeshop.auth")]
    [InlineData("Acme", "acme.auth")]
    public void Callback_scheme_is_lowercase_alnum_plus_auth(string name, string expected)
    {
        Assert.Equal(expected, TemplateParameters.CallbackScheme(name));
    }

    [Fact]
    public async Task Android_callback_activity_only_with_external_login()
    {
        foreach (var (app, files) in await MauiApps(Config(ExternalProviders.Google, hybridMaui: true, mauiNative: true)))
        {
            var src = TemplateTestFixture.FileContent(files, "Platforms/Android/WebAuthenticatorCallbackActivity.cs");
            Assert.Contains("DataScheme = \"social.auth\"", src);
            Assert.Contains("NoHistory = true", src);
            Assert.Contains("Exported = true", src);
            Assert.DoesNotContain("{{", src);
        }

        foreach (var c in new[] { Config(ExternalProviders.None), Config(ExternalProviders.Google, auth: false) })
        {
            foreach (var (app, files) in await MauiApps(c))
            {
                Assert.False(TemplateTestFixture.HasFile(files, "WebAuthenticatorCallbackActivity.cs"), app);
            }
        }
    }

    [Fact]
    public async Task Info_plist_has_url_scheme_with_external_login()
    {
        foreach (var (app, files) in await MauiApps(Config(ExternalProviders.Google, hybridMaui: true, mauiNative: true)))
        {
            foreach (var platform in new[] { "iOS", "MacCatalyst" })
            {
                var plist = TemplateTestFixture.FileContent(files, $"Platforms/{platform}/Info.plist");
                Assert.Contains("<key>CFBundleURLTypes</key>", plist);
                Assert.Contains("<string>social.auth</string>", plist);
            }
        }

        foreach (var (app, files) in await MauiApps(Config(ExternalProviders.None)))
        {
            foreach (var platform in new[] { "iOS", "MacCatalyst" })
            {
                Assert.DoesNotContain("CFBundleURLTypes", TemplateTestFixture.FileContent(files, $"Platforms/{platform}/Info.plist"));
            }
        }
    }

    [Theory]
    [InlineData(UIFramework.Bootstrap)]
    [InlineData(UIFramework.FluentUI)]
    [InlineData(UIFramework.MudBlazor)]
    [InlineData(UIFramework.Radzen)]
    [InlineData(UIFramework.TailwindCSS)]
    public async Task Login_page_has_external_buttons_in_every_framework_branch(UIFramework framework)
    {
        var c = Config(ExternalProviders.Google, hybridMaui: true);
        c.UIFramework = framework;
        var login = TemplateTestFixture.FileContent(await Hybrid(c), "Pages/Account/Login.razor");
        Assert.Single(Regex.Matches(login, "<ExternalLoginButtons"));
        Assert.DoesNotContain("{{", login);
    }

    [Fact]
    public async Task Buttons_hidden_on_windows_and_list_is_gated_by_selection()
    {
        var c = Config(ExternalProviders.Google | ExternalProviders.Microsoft);
        var buttons = TemplateTestFixture.FileContent(await Hybrid(c), "Pages/Account/ExternalLoginButtons.razor");
        Assert.Contains("DevicePlatform.WinUI", buttons);
        Assert.Contains("\"Google\"", buttons);
        Assert.Contains("\"Microsoft\"", buttons);
        Assert.DoesNotContain("\"Apple\"", buttons);
        Assert.Contains("ButtonClass", buttons);
        Assert.DoesNotContain("{{", buttons);
    }

    [Fact]
    public async Task Native_login_page_has_provider_container_hidden_on_windows()
    {
        var c = Config(ExternalProviders.Google | ExternalProviders.Apple, mauiNative: true);
        var files = await Native(c);
        Assert.Contains("x:Name=\"ExternalProviders\"", TemplateTestFixture.FileContent(files, "Account/LoginPage.xaml"));
        var code = TemplateTestFixture.FileContent(files, "Account/LoginPage.xaml.cs");
        Assert.Contains("DevicePlatform.WinUI", code);
        Assert.Contains("\"Google\"", code);
        Assert.Contains("\"Apple\"", code);
        Assert.DoesNotContain("\"Microsoft\"", code);
        Assert.Contains("LogInWithProviderAsync", code);
    }

    // An unexpected exception from the sign-in must not leave the provider buttons disabled for good.
    [Fact]
    public async Task Provider_buttons_recover_from_unexpected_exceptions()
    {
        var hybrid = TemplateTestFixture.FileContent(
            await Hybrid(Config(ExternalProviders.Google)), "Pages/Account/ExternalLoginButtons.razor");
        Assert.Matches(new Regex(@"finally\s*\{[^}]*busy = false;", RegexOptions.Singleline), hybrid);
        Assert.Contains("error = ExternalLoginMessages.SignInFailed;", hybrid);

        var native = TemplateTestFixture.FileContent(
            await Native(Config(ExternalProviders.Google, mauiNative: true)), "Account/LoginPage.xaml.cs");
        Assert.Matches(new Regex(@"finally\s*\{[^}]*button\.IsEnabled = true;", RegexOptions.Singleline), native);
        Assert.Contains("ErrorLabel.Text = ExternalLoginMessages.SignInFailed;", native);
    }

    [Fact]
    public async Task MauiProgram_uses_ApiEndpoints()
    {
        foreach (var (app, files) in await MauiApps(Config(ExternalProviders.Google)))
        {
            var program = TemplateTestFixture.FileContent(files, "MauiProgram.cs");
            Assert.DoesNotContain("new Uri(\"https://", program);
            Assert.Contains("ApiEndpoints.BaseAddress", program);
            var endpoints = TemplateTestFixture.FileContent(files, "Services/ApiEndpoints.cs");
            Assert.Contains("https://10.0.2.2:7202", endpoints);
            Assert.Contains("https://localhost:7202", endpoints);
        }
    }

    [Fact]
    public async Task Client_shared_has_external_login_client_with_shared_messages()
    {
        var files = await ClientShared(Config(ExternalProviders.Google));
        var client = TemplateTestFixture.FileContent(files, "Identity/ExternalLoginClient.cs");
        Assert.DoesNotContain("Microsoft.Maui", client);
        Assert.Contains("code_challenge", client);
        var messages = TemplateTestFixture.FileContent(files, "Identity/ExternalLoginMessages.cs");
        Assert.Contains("An account with this email already exists. Sign in with your password, then add {0} under Manage → External logins.", messages);
        Assert.Contains("This account can't use social sign-in in the app. Sign in with your email and password.", messages);
        Assert.Contains("Sign-in didn't complete. Please try again.", messages);
        Assert.Contains("This sign-in option isn't configured on the server.", messages);
        Assert.DoesNotContain("Microsoft.Maui", TemplateTestFixture.FileContent(files, "Identity/IExternalBrowserAuthenticator.cs"));
    }

    [Fact]
    public void Generated_readme_documents_android_emulator_and_caveats()
    {
        var readme = GeneratedReadme.Build(Config(ExternalProviders.Google, hybridMaui: true));
        Assert.NotNull(readme);
        Assert.Contains("adb reverse tcp:7202 tcp:7202", readme);
        Assert.Contains("ApiEndpoints.BaseAddress", readme);
        Assert.Contains("https://localhost:7202/signin-google", readme);
        Assert.Contains("dotnet user-secrets init", readme);
        Assert.Contains("Windows", readme);
        Assert.Null(GeneratedReadme.Build(Config(ExternalProviders.Google)));
        Assert.Null(GeneratedReadme.Build(Config(ExternalProviders.None, hybridMaui: true)));
    }
}
