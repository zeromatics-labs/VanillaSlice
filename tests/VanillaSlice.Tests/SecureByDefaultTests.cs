using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using ZKnow.VanillaStudio.Models;
using ZKnow.VanillaStudio.Services;

namespace VanillaSlice.Tests;

public class SecureByDefaultTests
{
    private static TemplateEngineService Engine() =>
        new(NullLogger<TemplateEngineService>.Instance, TemplateTestFixture.TemplatesPath);

    private static ProjectConfiguration Config(bool auth) => new()
    {
        ProjectName = "Secure",
        RootNamespace = "Secure",
        DotNetVersion = DotNetVersion.Net10,
        IncludeAuthentication = auth,
        RenderingMode = RenderingMode.Auto,
    };

    private static Task<List<GeneratedFile>> ServerDataServices(bool auth) =>
        new PlatformProjectsGenerator(NullLogger<PlatformProjectsGenerator>.Instance, Engine())
            .GenerateServerDataServicesProjectAsync(Config(auth));

    [Fact]
    public async Task ProductForm_controller_requires_auth_when_auth_on()
    {
        var c = TemplateTestFixture.FileContent(await ServerDataServices(true), "ProductFormController.cs");
        Assert.Contains("[Authorize]", c);
        Assert.Contains("using Microsoft.AspNetCore.Authorization;", c);
    }

    [Fact]
    public async Task ProductListing_controller_is_public_when_auth_on()
    {
        var c = TemplateTestFixture.FileContent(await ServerDataServices(true), "ProductListingController.cs");
        Assert.Contains("[AllowAnonymous]", c);
        Assert.Contains("using Microsoft.AspNetCore.Authorization;", c);
    }

    [Fact]
    public async Task Controllers_have_no_auth_attributes_when_auth_off()
    {
        var files = await ServerDataServices(false);
        foreach (var name in new[] { "ProductFormController.cs", "ProductListingController.cs" })
        {
            var c = TemplateTestFixture.FileContent(files, name);
            Assert.DoesNotContain("[Authorize]", c);
            Assert.DoesNotContain("[AllowAnonymous]", c);
            Assert.DoesNotContain("Microsoft.AspNetCore.Authorization", c);
        }
    }

    [Fact]
    public async Task WebPortal_returns_401_for_api_requests()
    {
        var files = await new WebPortalProjectsGenerator(
                NullLogger<WebPortalProjectsGenerator>.Instance, Engine())
            .GenerateWebPortalProjectAsync(Config(true));
        var program = TemplateTestFixture.FileContent(files, "Program.cs");
        Assert.Contains("OnRedirectToLogin", program);
        Assert.Contains("OnRedirectToAccessDenied", program);
        Assert.Contains("StartsWithSegments(\"/api\")", program);
    }

    [Fact]
    public void Cookie_client_throws_unauthorized_on_401()
    {
        var path = Path.Combine(TemplateTestFixture.TemplatesPath, "ClientShared", "Helpers", "BaseHttpClient.cs");
        var src = File.ReadAllText(path);
        var cookie = src.Substring(src.IndexOf("class HttpCookieClient", StringComparison.Ordinal));
        Assert.Contains("HttpStatusCode.Unauthorized", cookie);
        Assert.Contains("UnauthorizedAccessException", cookie);
        Assert.Equal(5, System.Text.RegularExpressions.Regex.Matches(cookie, "EnsureAuthorized\\(").Count); // 1 def + 4 calls
    }

    private static string FrameworkTemplate(string rel) =>
        File.ReadAllText(Path.Combine(TemplateTestFixture.TemplatesPath, "FrameworkCore", rel));

    [Theory]
    [InlineData("BaseTypes/FormBase.cs")]
    [InlineData("BaseTypes/ListingBase.cs")]
    public void Base_types_send_unauthorized_users_to_login_with_return_url(string rel)
    {
        var src = FrameworkTemplate(rel);
        Assert.Contains("catch (UnauthorizedAccessException)", src);
        Assert.Contains("NavigateToLogin", src);
        Assert.Contains("Account/Login?ReturnUrl=",
            FrameworkTemplate("Extensions/NavigationManagerExtensions.cs"));
    }

    [Fact]
    public void No_template_references_the_nonexistent_identity_account_login_route()
    {
        foreach (var f in Directory.EnumerateFiles(TemplateTestFixture.TemplatesPath, "*", SearchOption.AllDirectories))
        {
            if (f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") ||
                f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")) continue;
            string text;
            try { text = File.ReadAllText(f); } catch { continue; }
            Assert.False(text.Contains("identity/account/login", StringComparison.OrdinalIgnoreCase), f);
        }
    }

    private static Task<List<GeneratedFile>> SliceFactory(bool auth) =>
        new SliceFactoryProjectGenerator(Engine(), NullLogger<SliceFactoryProjectGenerator>.Instance)
            .GenerateSliceFactoryProjectAsync(Config(auth));

    private static IEnumerable<GeneratedFile> SliceFactoryControllers(List<GeneratedFile> files) =>
        files.Where(f => f.RelativePath.Contains("/Templates/Controllers/", StringComparison.OrdinalIgnoreCase));

    [Fact]
    public async Task SliceFactory_controllers_carry_authorize_placeholder_when_auth_on()
    {
        var controllers = SliceFactoryControllers(await SliceFactory(true)).ToList();
        Assert.Equal(6, controllers.Count);
        foreach (var f in controllers)
        {
            Assert.Contains("__authorizeAttribute__", f.Content);
            Assert.Contains("using Microsoft.AspNetCore.Authorization;", f.Content);
            Assert.DoesNotContain("{{", f.Content.Replace("{{RootNamespace}}", ""));
        }
    }

    [Fact]
    public async Task SliceFactory_controllers_have_no_placeholder_when_auth_off()
    {
        var controllers = SliceFactoryControllers(await SliceFactory(false)).ToList();
        Assert.Equal(6, controllers.Count);
        foreach (var f in controllers)
        {
            Assert.DoesNotContain("__authorizeAttribute__", f.Content);
            Assert.DoesNotContain("Microsoft.AspNetCore.Authorization", f.Content);
        }
    }

    [Fact]
    public async Task SliceFactory_cli_parses_public_flag()
    {
        var files = await SliceFactory(true);
        Assert.Contains("\"--public\"", TemplateTestFixture.FileContent(files, "Cli/CliOptions.cs"));
        Assert.Contains("IsPublic", TemplateTestFixture.FileContent(files, "Cli/SliceManifest.cs"));
    }

    [Fact]
    public async Task SliceFactory_ui_shows_public_checkbox_when_auth_on()
    {
        var c = TemplateTestFixture.FileContent(await SliceFactory(true), "Pages/Index.razor");
        Assert.Contains("Public (no sign-in required)", c);
    }

    [Fact]
    public async Task SliceFactory_ui_hides_public_checkbox_when_auth_off()
    {
        var c = TemplateTestFixture.FileContent(await SliceFactory(false), "Pages/Index.razor");
        Assert.DoesNotContain("Public (no sign-in required)", c);
    }
}
