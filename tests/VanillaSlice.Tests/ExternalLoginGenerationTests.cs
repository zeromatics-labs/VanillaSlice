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

    [Fact]
    public async Task Web_external_login_keeps_scaffold_flow_without_providers()
    {
        var page = TemplateTestFixture.FileContent(
            await WebPortal(Config(ExternalProviders.None)), "Account/Pages/ExternalLogin.razor");
        Assert.DoesNotContain("ExternalAccountLinker", page);
        Assert.Contains("ExternalLoginSignInAsync", page);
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
}
