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
}
