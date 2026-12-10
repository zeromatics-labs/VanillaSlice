using Xunit;
using Xunit.Abstractions;
using ZKnow.VanillaStudio.Models;

namespace VanillaSlice.Tests;

/// <summary>
/// Runs the GENERATED ExternalLoginClient (with the generated IdentityClient and TokenStorage) against fake
/// browsers and servers. The probe in Probes/ExternalLoginProbe is built once into a throwaway console
/// project; each scenario runs in its own process. Review Focus 3 (user closes the browser) lives here.
/// </summary>
public class ExternalLoginClientTests : IClassFixture<ExternalLoginProbeFixture>
{
    private readonly ExternalLoginProbeFixture _probe;
    private readonly ITestOutputHelper _output;

    public ExternalLoginClientTests(ExternalLoginProbeFixture probe, ITestOutputHelper output)
    {
        _probe = probe;
        _output = output;
    }

    [Theory]
    [InlineData("user_cancels_browser")]
    [InlineData("browser_task_canceled_is_a_cancel")]
    [InlineData("not_configured_precheck_400")]
    [InlineData("account_exists")]
    [InlineData("sign_in_not_allowed")]
    [InlineData("unknown_error_and_missing_code_are_generic")]
    [InlineData("success_exchanges_code_with_matching_pkce_and_stores_tokens")]
    [InlineData("failed_exchange_is_generic")]
    public async Task ExternalLoginClient_scenario(string scenario)
    {
        var dll = await _probe.GetProbeDllAsync();
        var (exitCode, output) = await DotNetProcessRunner.RunAsync("dotnet", $"\"{dll}\" {scenario}", Path.GetDirectoryName(dll)!);
        _output.WriteLine(output);
        Assert.True(exitCode == 0, $"Scenario {scenario} failed (exit {exitCode}):{Environment.NewLine}{output}");
    }

    [Fact]
    public Task ExternalLoginClient_returns_failed_without_error_when_user_cancels() =>
        ExternalLoginClient_scenario("user_cancels_browser");
}

public sealed class ExternalLoginProbeFixture : IDisposable
{
    private readonly Lazy<Task<string>> _dll;
    private string? _outputDirectory;
    private bool _keep;

    public ExternalLoginProbeFixture() => _dll = new(BuildAsync);

    public Task<string> GetProbeDllAsync() => _dll.Value;

    private async Task<string> BuildAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"vs-extlogin-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        _outputDirectory = dir;

        var config = new ProjectConfiguration
        {
            ProjectName = "ExtProbe",
            RootNamespace = "ExtProbe",
            DotNetVersion = DotNetVersion.Net10,
            IncludeAuthentication = true,
            ExternalProviders = ExternalProviders.Google,
        };
        var parameters = new Dictionary<string, object>
        {
            ["ProjectName"] = config.ProjectName,
            ["RootNamespace"] = "ExtProbe.Client.Shared",
            ["TargetFramework"] = config.TargetFramework,
            ["AspNetCoreVersion"] = config.AspNetCoreVersion,
        };
        foreach (var kv in TemplateParameters.Shared(config)) parameters[kv.Key] = kv.Value;

        // Only the files that have no dependencies beyond the BCL (and ILocalStorageService, stubbed below).
        string[] wanted =
        [
            "Identity/IdentityClient.cs", "Identity/HttpClientHelper.cs", "Identity/TokenStorage.cs",
            "Identity/ExternalLoginClient.cs", "Identity/ExternalLoginMessages.cs", "Identity/IExternalBrowserAuthenticator.cs",
        ];
        var files = TemplateTestFixture.Generate("ClientShared", parameters);
        foreach (var name in wanted)
        {
            await File.WriteAllTextAsync(Path.Combine(dir, Path.GetFileName(name)), TemplateTestFixture.FileContent(files, name));
        }

        await File.WriteAllTextAsync(Path.Combine(dir, "ILocalStorageService.cs"), """
            namespace ExtProbe.Framework;
            public interface ILocalStorageService
            {
                Task<string?> GetValue(string key);
                Task SetValue(string value, string key);
                Task RemoveValue(string key);
            }
            """);
        File.Copy(Path.Combine(ProbeSourceDirectory(), "Program.cs"), Path.Combine(dir, "Program.cs"));
        await File.WriteAllTextAsync(Path.Combine(dir, "ExternalLoginProbe.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>{config.TargetFramework}</TargetFramework>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
            </Project>
            """);

        var (exitCode, output) = await DotNetProcessRunner.RunAsync("dotnet", "build ExternalLoginProbe.csproj --nodereuse:false", dir);
        if (exitCode != 0)
        {
            _keep = true;
            throw new InvalidOperationException($"External login probe failed to build. Left at {dir}{Environment.NewLine}{output}");
        }

        return Directory.GetFiles(Path.Combine(dir, "bin"), "ExternalLoginProbe.dll", SearchOption.AllDirectories).Single();
    }

    public static string ProbeSourceDirectory()
    {
        var repo = Path.GetFullPath(Path.Combine(TemplateTestFixture.TemplatesPath, "..", "..", ".."));
        return Path.Combine(repo, "tests", "VanillaSlice.Tests", "Probes", "ExternalLoginProbe");
    }

    public void Dispose()
    {
        if (_outputDirectory is not null && !_keep)
        {
            try { Directory.Delete(_outputDirectory, recursive: true); } catch { /* best effort */ }
        }
    }
}
