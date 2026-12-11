using System.Diagnostics;
using Xunit;
using Xunit.Abstractions;
using ZKnow.VanillaStudio.Models;

namespace VanillaSlice.Tests;

/// <summary>
/// Builds both generated MAUI apps (Net11, Bootstrap, auth on, every provider, no web) for Android and
/// Windows. Skips, with the reason, when the workload for a target is not installed; a skip is not a pass
/// on a machine that has the workloads.
/// </summary>
[Trait("Category", "Maui")]
public class MauiBuildTests : IClassFixture<MauiBuildFixture>
{
    private readonly MauiBuildFixture _fixture;
    private readonly ITestOutputHelper _output;

    public MauiBuildTests(MauiBuildFixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
    }

    [SkippableTheory]
    [InlineData("HybridApp", "net11.0-android", "android")]
    [InlineData("MauiNativeApp", "net11.0-android", "android")]
    [InlineData("HybridApp", "net11.0-windows10.0.19041.0", "maui-windows")]
    [InlineData("MauiNativeApp", "net11.0-windows10.0.19041.0", "maui-windows")]
    public async Task Generated_maui_app_builds(string app, string framework, string workload)
    {
        var workloads = await MauiBuildFixture.InstalledWorkloadsAsync();
        Skip.IfNot(workloads.Contains(workload),
            $"The '{workload}' workload is not installed (`dotnet workload list`), so {app} cannot be built for {framework}.");

        var root = await _fixture.GetSolutionDirectoryAsync();
        var csproj = Directory.GetFiles(root, $"MauiSocial.{app}.csproj", SearchOption.AllDirectories).Single();

        var (exitCode, output) = await DotNetProcessRunner.RunAsync(
            "dotnet", $"build \"{csproj}\" -f {framework} --nodereuse:false", Path.GetDirectoryName(csproj)!);
        _output.WriteLine(output);
        Assert.True(exitCode == 0, $"{app} failed to build for {framework}:{Environment.NewLine}{output}");
    }
}

public sealed class MauiBuildFixture : IDisposable
{
    private readonly Lazy<Task<string>> _solution;
    private string? _outputDirectory;

    public MauiBuildFixture() => _solution = new(GenerateAsync);

    public Task<string> GetSolutionDirectoryAsync() => _solution.Value;

    public static async Task<string> InstalledWorkloadsAsync()
    {
        var (exitCode, output) = await DotNetProcessRunner.RunAsync("dotnet", "workload list", Directory.GetCurrentDirectory());
        return exitCode == 0 ? output : string.Empty;
    }

    private async Task<string> GenerateAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"vs-maui-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        _outputDirectory = dir;

        await GeneratedProjectHarness.GenerateToDiskAsync(new ProjectConfiguration
        {
            ProjectName = "MauiSocial",
            RootNamespace = "MauiSocial",
            OutputDirectory = dir,
            DotNetVersion = DotNetVersion.Net11,
            UIFramework = UIFramework.Bootstrap,
            RenderingMode = RenderingMode.Auto,
            DatabaseProvider = DatabaseProvider.SQLite,
            IncludeAuthentication = true,
            EmailProvider = EmailProvider.Dev,
            IncludeWebProject = false,
            IncludeHybridMaui = true,
            IncludeMauiNative = true,
            UseAspireOrchestration = false,
            ExternalProviders = ExternalProviders.Google | ExternalProviders.Microsoft | ExternalProviders.Apple,
        });
        return dir;
    }

    public void Dispose()
    {
        if (_outputDirectory is not null)
        {
            try { Directory.Delete(_outputDirectory, recursive: true); } catch { /* best effort */ }
        }
    }
}
