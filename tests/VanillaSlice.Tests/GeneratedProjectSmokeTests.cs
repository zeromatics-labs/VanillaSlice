using Xunit;
using ZKnow.VanillaStudio.Models;

namespace VanillaSlice.Tests;

/// <summary>
/// Generates a real project and builds it. Guards the claim that the wizard's
/// "Authentication ✅" actually produces a compiling, runnable application.
///
/// SQLite is deliberate: no external database server is required;
/// the .NET 10 and 11 SDKs are both assumed installed. RenderingMode.Auto is
/// deliberate too: it is the only mode that generates WebPortal.Client, which
/// owns the Routes component App.razor renders.
///
/// Runs against both Bootstrap and Tailwind CSS (spec §7 minimum) with
/// IncludeHybridMaui = false, so this test never generates — and never compiles —
/// HybridApp (net10.0-android;net10.0-ios;net10.0-maccatalyst needs a full MAUI
/// toolchain this test cannot assume). That means it does NOT exercise the
/// UIFramework-conditional Account screens under Templates/HybridApp/Components/Pages/Account
/// (Login/Register/Logout/ForgotPassword) for any framework, Bootstrap and Tailwind included —
/// extending this Theory would not add coverage for that markup. FluentUI, MudBlazor and
/// Radzen are covered for that markup instead by AccountPageCompileTests, which compiles a
/// throwaway net10.0 Razor Class Library containing the real generated Account pages against
/// each framework's real pinned package version, without needing the MAUI workload.
/// </summary>
[Trait("Category", "Smoke")]
public class GeneratedProjectSmokeTests
{
    [Theory]
    [InlineData(DotNetVersion.Net10, UIFramework.Bootstrap)]
    [InlineData(DotNetVersion.Net10, UIFramework.FluentUI)]
    [InlineData(DotNetVersion.Net10, UIFramework.TailwindCSS)]
    [InlineData(DotNetVersion.Net11, UIFramework.Bootstrap)]
    [InlineData(DotNetVersion.Net11, UIFramework.FluentUI)]
    [InlineData(DotNetVersion.Net11, UIFramework.TailwindCSS)]
    public Task Generated_project_with_identity_builds(DotNetVersion dotNetVersion, UIFramework uiFramework) =>
        AssertGeneratedProjectBuildsAsync(dotNetVersion, uiFramework, includeAuthentication: true);

    [Theory]
    [InlineData(UIFramework.Bootstrap)]
    [InlineData(UIFramework.FluentUI)]
    [InlineData(UIFramework.TailwindCSS)]
    public Task Generated_project_without_identity_builds(UIFramework uiFramework) =>
        AssertGeneratedProjectBuildsAsync(DotNetVersion.Net11, uiFramework, includeAuthentication: false);

    // The wizard's default: Aspire orchestration on. Exercises each profile's Aspire SDK and hosting
    // package pins and builds the AppHost along with everything it orchestrates.
    [Theory]
    [InlineData(DotNetVersion.Net10)]
    [InlineData(DotNetVersion.Net11)]
    public Task Generated_project_with_aspire_builds(DotNetVersion dotNetVersion) =>
        AssertGeneratedProjectBuildsAsync(dotNetVersion, UIFramework.Bootstrap, includeAuthentication: true, useAspire: true);

    private static async Task AssertGeneratedProjectBuildsAsync(DotNetVersion dotNetVersion, UIFramework uiFramework, bool includeAuthentication,
        bool useAspire = false)
    {
        var outputDirectory = Path.Combine(Path.GetTempPath(), $"vs-smoke-{Guid.NewGuid():N}");
        Directory.CreateDirectory(outputDirectory);
        var keepForInspection = false;

        try
        {
            var config = new ProjectConfiguration
            {
                ProjectName = "SmokeTest",
                RootNamespace = "SmokeTest",
                OutputDirectory = outputDirectory,
                DotNetVersion = dotNetVersion,
                DatabaseProvider = DatabaseProvider.SQLite,
                UIFramework = uiFramework,
                // Auto is the only mode that generates WebPortal.Client, which owns the
                // Routes component App.razor renders. See the note in Task 13.
                RenderingMode = RenderingMode.Auto,
                IncludeAuthentication = includeAuthentication,
                // All providers, so every provider registration and the linker compile on each
                // TFM; with auth off the selection must be ignored (no provider code generated).
                ExternalProviders = ExternalProviders.Google | ExternalProviders.Microsoft | ExternalProviders.Apple,
                EmailProvider = EmailProvider.Dev,
                IncludeWebProject = true,
                IncludeHybridMaui = false,   // requires the MAUI workload
                IncludeMauiNative = false,   // requires the MAUI workload
                UseAspireOrchestration = useAspire,
            };

            await GeneratedProjectHarness.GenerateToDiskAsync(config);

            var solutionFile = Directory.GetFiles(outputDirectory, "*.sln", SearchOption.TopDirectoryOnly)
                .SingleOrDefault();
            Assert.True(solutionFile is not null,
                $"No .sln file was generated in {outputDirectory}. Contents:{Environment.NewLine}" +
                string.Join(Environment.NewLine, Directory.GetFiles(outputDirectory, "*", SearchOption.AllDirectories)));

            // --nodereuse:false belt-and-braces MSBUILDDISABLENODEREUSE (see DotNetProcessRunner):
            // it stops this specific build from leaving a fresh node behind for the next one to
            // trip over, on top of refusing to reuse a stale one.
            var (exitCode, output) = await DotNetProcessRunner.RunAsync(
                "dotnet",
                $"build \"{solutionFile}\" -warnaserror:CS0246 --nodereuse:false",
                outputDirectory);

            if (exitCode != 0)
            {
                keepForInspection = true;
            }

            Assert.True(exitCode == 0,
                $"Generated project ({uiFramework}, auth={includeAuthentication}, aspire={useAspire}) failed to build on {dotNetVersion}. Output left at: {outputDirectory}{Environment.NewLine}{output}");

            var appHosts = Directory.GetFiles(outputDirectory, "*.AppHost.csproj", SearchOption.AllDirectories);
            if (!useAspire)
            {
                Assert.Empty(appHosts);
                return;
            }

            // The AppHost must exist, be part of the solution (so the build above compiled it), and
            // have produced its assembly.
            var appHost = Assert.Single(appHosts);
            var solutionText = await File.ReadAllTextAsync(solutionFile!);
            if (!solutionText.Contains(Path.GetFileName(appHost), StringComparison.OrdinalIgnoreCase))
            {
                keepForInspection = true;
                Assert.Fail($"{Path.GetFileName(appHost)} is not in {Path.GetFileName(solutionFile)}. Output left at: {outputDirectory}");
            }

            var appHostDll = Directory.GetFiles(Path.Combine(Path.GetDirectoryName(appHost)!, "bin"),
                Path.GetFileNameWithoutExtension(appHost) + ".dll", SearchOption.AllDirectories);
            if (appHostDll.Length == 0) keepForInspection = true;
            Assert.True(appHostDll.Length > 0, $"The solution build produced no AppHost assembly. Output left at: {outputDirectory}");
        }
        finally
        {
            if (!keepForInspection)
            {
                try { Directory.Delete(outputDirectory, recursive: true); } catch { /* best effort */ }
            }
        }
    }
}
