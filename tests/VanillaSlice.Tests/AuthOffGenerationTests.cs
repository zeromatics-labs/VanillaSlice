using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using ZKnow.VanillaStudio.Models;
using ZKnow.VanillaStudio.Services;

namespace VanillaSlice.Tests;

public class AuthOffGenerationTests
{
    private static TemplateEngineService Engine() =>
        new(NullLogger<TemplateEngineService>.Instance, TemplateTestFixture.TemplatesPath);

    private static ProjectConfiguration Config(bool auth, DatabaseProvider db = DatabaseProvider.SQLite,
        bool sampleData = true) => new()
    {
        ProjectName = "AuthOff",
        RootNamespace = "AuthOff",
        DotNetVersion = DotNetVersion.Net10,
        DatabaseProvider = db,
        IncludeAuthentication = auth,
        IncludeSampleData = sampleData,
        RenderingMode = RenderingMode.Auto,
    };

    private static Task<List<GeneratedFile>> WebPortal(ProjectConfiguration c) =>
        new WebPortalProjectsGenerator(NullLogger<WebPortalProjectsGenerator>.Instance, Engine())
            .GenerateWebPortalProjectAsync(c);

    private static Task<List<GeneratedFile>> WebApi(ProjectConfiguration c) =>
        new InfrastructureProjectsGenerator(NullLogger<InfrastructureProjectsGenerator>.Instance, Engine())
            .GenerateWebAPIProjectAsync(c);

    private static Task<List<GeneratedFile>> ServerData(ProjectConfiguration c) =>
        new TemplateBasedServerDataGenerator(Engine(), NullLogger<TemplateBasedServerDataGenerator>.Instance)
            .GenerateServerDataProjectAsync(c);

    [Fact]
    public async Task WebPortal_program_has_no_identity_references_when_auth_off()
    {
        var program = TemplateTestFixture.FileContent(await WebPortal(Config(auth: false)), "Program.cs");
        foreach (var forbidden in new[] { "ApplicationUser", "IdentityRevalidatingAuthenticationStateProvider",
                     "MapAdditionalIdentityEndpoints", "AddIdentityCookies", "IEmailSender" })
            Assert.DoesNotContain(forbidden, program);
    }

    [Fact]
    public async Task WebApi_program_has_no_identity_references_when_auth_off()
    {
        var program = TemplateTestFixture.FileContent(await WebApi(Config(auth: false)), "Program.cs");
        foreach (var forbidden in new[] { "AddIdentityApiEndpoints", "MapIdentityApi", "ApplicationUser",
                     "IEmailSender", "UseAuthentication" })
            Assert.DoesNotContain(forbidden, program);
    }

    [Fact]
    public async Task ServerData_omits_email_senders_when_auth_off()
    {
        var files = await ServerData(Config(auth: false));
        Assert.False(TemplateTestFixture.HasFile(files, "DevEmailSender.cs"));
        Assert.False(TemplateTestFixture.HasFile(files, "SmtpEmailSender.cs"));
        Assert.False(TemplateTestFixture.HasFile(files, "SendGridEmailSender.cs"));
    }

    [Fact]
    public async Task SqlServer_auth_off_ships_no_migrations_and_uses_EnsureCreated()
    {
        var config = Config(auth: false, DatabaseProvider.SqlServer);
        var serverData = await ServerData(config);
        Assert.DoesNotContain(serverData, f => f.RelativePath.Replace('\\', '/').Contains("Migrations/"));

        foreach (var files in new[] { await WebPortal(config), await WebApi(config) })
        {
            var program = TemplateTestFixture.FileContent(files, "Program.cs");
            Assert.Contains("EnsureCreated()", program);
            Assert.DoesNotContain("Migrate()", program);
        }
    }

    [Fact]
    public async Task SqlServer_auth_on_with_sample_data_ships_migrations()
    {
        var config = Config(auth: true, DatabaseProvider.SqlServer);
        var serverData = await ServerData(config);
        Assert.Contains(serverData, f => f.RelativePath.Replace('\\', '/').Contains("Migrations/"));

        foreach (var files in new[] { await WebPortal(config), await WebApi(config) })
            Assert.Contains("Migrate()", TemplateTestFixture.FileContent(files, "Program.cs"));
    }
}
