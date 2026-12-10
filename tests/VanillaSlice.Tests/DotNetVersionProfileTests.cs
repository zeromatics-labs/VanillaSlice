using Xunit;
using ZKnow.VanillaStudio.Models;

namespace VanillaSlice.Tests;

public class DotNetVersionProfileTests
{
    [Fact]
    public void Net10_profile_targets_net10()
    {
        var config = new ProjectConfiguration { DotNetVersion = DotNetVersion.Net10 };
        Assert.Equal("net10.0", config.TargetFramework);
    }

    [Fact]
    public void Net11_profile_targets_net11()
    {
        var config = new ProjectConfiguration { DotNetVersion = DotNetVersion.Net11 };
        Assert.Equal("net11.0", config.TargetFramework);
        Assert.Equal("net11.0-android;net11.0-ios;net11.0-maccatalyst", config.MauiTargetFrameworks);
        Assert.Equal("net11.0-windows10.0.19041.0", config.MauiWindowsTarget);
        Assert.Equal("<Project Sdk=\"Aspire.AppHost.Sdk/" + config.AspireVersion + "\">", config.AspireProjectOpenTag);
        Assert.Equal("", config.AspirePackageGroup);
    }

    [Fact]
    public void Every_enum_value_has_a_profile()
    {
        foreach (var v in Enum.GetValues<DotNetVersion>())
        {
            Assert.True(DotNetVersionProfiles.TryGet(v, out var profile), $"{v} has no profile");
            Assert.Equal(v, profile.Version);
        }
        Assert.Equal(Enum.GetValues<DotNetVersion>().Length, DotNetVersionProfiles.All.Count);
    }

    [Fact]
    public async Task Net9_request_is_rejected()
    {
        var config = new ProjectConfiguration
        {
            ProjectName = "Nine",
            RootNamespace = "Nine",
            OutputDirectory = Path.Combine(Path.GetTempPath(), "vs-net9-never-written"),
            DotNetVersion = (DotNetVersion)1,
        };

        var result = await GeneratedProjectHarness.GenerateAsync(config);

        Assert.False(result.Success);
        Assert.Equal(".NET 9 is no longer supported; choose .NET 10 (LTS) or .NET 11.", result.Message);
        Assert.Empty(result.GeneratedFiles);
    }

    [Fact]
    public void Default_version_is_Net10()
    {
        Assert.Equal(DotNetVersion.Net10, new ProjectConfiguration().DotNetVersion);
    }
}
