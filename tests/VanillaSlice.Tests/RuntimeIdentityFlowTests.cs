using Xunit;
using ZKnow.VanillaStudio.Models;

namespace VanillaSlice.Tests;

/// <summary>
/// End-to-end checks that drive generated tooling rather than inspecting templates.
/// Needs the .NET 11 SDK; slow, so it carries the Runtime trait.
/// </summary>
[Trait("Category", "Runtime")]
public class RuntimeIdentityFlowTests
{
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
}
