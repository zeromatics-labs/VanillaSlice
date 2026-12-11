using Xunit;
using Xunit.Abstractions;
using ZKnow.VanillaStudio.Models;

namespace VanillaSlice.Tests;

/// <summary>
/// Runs the GENERATED <c>ExternalAccountLinker</c> (spec §5.5 rules 1–5) against a real ASP.NET Core
/// Identity store. <see cref="LinkerProbeFixture"/> generates a project, drops the console program in
/// Probes/LinkerProbe next to it (referencing the generated Server.DataServices project) and builds it
/// once; each scenario then runs in its own process with a fresh SQLite database. The assertions live
/// in the probe; a failing scenario's message and the linker's log lines come back in the output.
/// </summary>
[Trait("Category", "Runtime")]
public class ExternalAccountLinkerPolicyTests : IClassFixture<LinkerProbeFixture>
{
    private readonly LinkerProbeFixture _probe;
    private readonly ITestOutputHelper _output;

    public ExternalAccountLinkerPolicyTests(LinkerProbeFixture probe, ITestOutputHelper output)
    {
        _probe = probe;
        _output = output;
    }

    [Theory]
    [InlineData("rule1_linked_login_signs_in")]
    [InlineData("rule2_verified_google_links_existing_user")]
    [InlineData("rule2_verified_apple_links_existing_user")]
    [InlineData("rule2_verified_email_reclaims_unconfirmed_account")]
    [InlineData("rule3_verified_email_creates_confirmed_user")]
    [InlineData("rule3_override_verifies_custom_provider")]
    [InlineData("rule4_web_unverified_needs_email")]
    [InlineData("rule4_web_google_unverified_flag_needs_email")]
    [InlineData("rule4_web_no_email_needs_email")]
    [InlineData("rule4_mobile_unverified_creates_unconfirmed_user")]
    [InlineData("rule4_mobile_unverified_email_is_never_stored")]
    [InlineData("rule4_mobile_no_email_uses_placeholder")]
    [InlineData("rule5_web_unverified_match_conflicts")]
    [InlineData("rule5_mobile_unverified_match_conflicts")]
    [InlineData("microsoft_email_verified_claim_is_ignored")]
    [InlineData("unknown_provider_is_unverified")]
    [InlineData("override_can_deny_verification")]
    [InlineData("rule2_two_factor_account_conflicts")]
    [InlineData("rule2_locked_out_account_conflicts")]
    [InlineData("rule2_unconfirmed_two_factor_account_is_reclaimed")]
    [InlineData("rule2_unconfirmed_locked_out_account_is_reclaimed")]
    [InlineData("concurrent_first_login_real")]
    [InlineData("race_create_db_conflict_joins_linked_winner")]
    [InlineData("race_create_duplicate_result_joins_linked_winner")]
    [InlineData("race_add_login_joins_linked_winner")]
    [InlineData("race_lost_before_winner_links_throws_link_exception")]
    public async Task Linking_policy(string scenario)
    {
        var dll = await _probe.GetProbeDllAsync();
        var (exitCode, output) = await DotNetProcessRunner.RunAsync("dotnet", $"\"{dll}\" {scenario}", Path.GetDirectoryName(dll)!);
        _output.WriteLine(output);
        Assert.True(exitCode == 0, $"Scenario {scenario} failed (exit {exitCode}):{Environment.NewLine}{output}");
    }
}

public sealed class LinkerProbeFixture : IDisposable
{
    private readonly Lazy<Task<string>> _dll;

    public LinkerProbeFixture() => _dll = new(BuildAsync);
    private string? _outputDirectory;
    private bool _keep;

    public Task<string> GetProbeDllAsync() => _dll.Value;

    private async Task<string> BuildAsync()
    {
        var outputDirectory = Path.Combine(Path.GetTempPath(), $"vs-linker-{Guid.NewGuid():N}");
        Directory.CreateDirectory(outputDirectory);
        _outputDirectory = outputDirectory;

        var config = new ProjectConfiguration
        {
            ProjectName = "LinkProbe",
            RootNamespace = "LinkProbe",
            OutputDirectory = outputDirectory,
            DotNetVersion = DotNetVersion.Net10,
            DatabaseProvider = DatabaseProvider.SQLite,
            UIFramework = UIFramework.Bootstrap,
            RenderingMode = RenderingMode.Auto,
            IncludeAuthentication = true,
            EmailProvider = EmailProvider.Dev,
            IncludeWebProject = true,
            IncludeHybridMaui = false,
            IncludeMauiNative = false,
            UseAspireOrchestration = false,
            ExternalProviders = ExternalProviders.Google | ExternalProviders.Microsoft | ExternalProviders.Apple,
        };
        await GeneratedProjectHarness.GenerateToDiskAsync(config);

        var dataServices = Directory.GetFiles(outputDirectory, "LinkProbe.Server.DataServices.csproj", SearchOption.AllDirectories).Single();
        var probeDir = Path.Combine(outputDirectory, "LinkerProbe");
        Directory.CreateDirectory(probeDir);
        File.Copy(Path.Combine(ProbeSourceDirectory(), "Program.cs"), Path.Combine(probeDir, "Program.cs"));
        await File.WriteAllTextAsync(Path.Combine(probeDir, "LinkerProbe.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>{config.TargetFramework}</TargetFramework>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
              <ItemGroup>
                <FrameworkReference Include="Microsoft.AspNetCore.App" />
              </ItemGroup>
              <ItemGroup>
                <ProjectReference Include="{dataServices}" />
              </ItemGroup>
            </Project>
            """);

        var (exitCode, output) = await DotNetProcessRunner.RunAsync("dotnet",
            "build LinkerProbe.csproj --nodereuse:false", probeDir);
        if (exitCode != 0)
        {
            _keep = true;
            throw new InvalidOperationException($"Linker probe failed to build. Left at {outputDirectory}{Environment.NewLine}{output}");
        }

        return Directory.GetFiles(Path.Combine(probeDir, "bin"), "LinkerProbe.dll", SearchOption.AllDirectories).Single();
    }

    private static string ProbeSourceDirectory()
    {
        // Templates live at <repo>/src/VanillaStudio/Templates; the probe at <repo>/tests/VanillaSlice.Tests/Probes.
        var repo = Path.GetFullPath(Path.Combine(TemplateTestFixture.TemplatesPath, "..", "..", ".."));
        return Path.Combine(repo, "tests", "VanillaSlice.Tests", "Probes", "LinkerProbe");
    }

    public void Dispose()
    {
        if (_outputDirectory is not null && !_keep)
        {
            try { Directory.Delete(_outputDirectory, recursive: true); } catch { /* best effort */ }
        }
    }
}
