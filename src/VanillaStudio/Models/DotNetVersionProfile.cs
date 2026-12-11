namespace ZKnow.VanillaStudio.Models
{
    /// <summary>
    /// Every version string that varies with the selected .NET release. One place to bump
    /// when a new .NET version ships; ProjectConfiguration delegates to it.
    /// </summary>
    public sealed record DotNetVersionProfile(
        DotNetVersion Version,
        string TargetFramework,
        string AspNetCoreVersion,
        string NpgsqlVersion,
        string MauiVersion,
        string CommunityToolkitMauiVersion,
        string AspireSdkVersion,
        string ResiliencePackageVersion,
        string ServiceDiscoveryVersion,
        string OpenTelemetryVersion,
        string AppleAuthVersion);

    public static class DotNetVersionProfiles
    {
        public const string UnsupportedVersionMessage =
            ".NET 9 is no longer supported; choose .NET 10 (LTS) or .NET 11.";

        private static readonly DotNetVersionProfile[] Profiles =
        {
            new(DotNetVersion.Net10, "net10.0",
                AspNetCoreVersion: "10.0.16",
                NpgsqlVersion: "10.0.4",
                // CTK 16.x requires Microsoft.Maui.Controls >= 10.0.90; a lower direct reference is NU1605.
                MauiVersion: "10.0.130",
                CommunityToolkitMauiVersion: "16.0.0",
                AspireSdkVersion: "13.6.5",
                ResiliencePackageVersion: "10.11.1",
                ServiceDiscoveryVersion: "10.11.1",
                OpenTelemetryVersion: "1.21.0",
                AppleAuthVersion: "10.1.0"),
            new(DotNetVersion.Net11, "net11.0",
                AspNetCoreVersion: "11.0.1",
                NpgsqlVersion: "11.0.0",
                MauiVersion: "11.0.20",
                CommunityToolkitMauiVersion: "17.0.0",
                AspireSdkVersion: "17.0.1",
                ResiliencePackageVersion: "11.1.0",
                ServiceDiscoveryVersion: "11.1.0",
                OpenTelemetryVersion: "1.21.0",
                AppleAuthVersion: "11.0.0"),
        };

        public static IReadOnlyList<DotNetVersionProfile> All => Profiles;

        public static bool TryGet(DotNetVersion v, out DotNetVersionProfile profile)
        {
            foreach (var p in Profiles)
            {
                if (p.Version == v) { profile = p; return true; }
            }
            profile = null!;
            return false;
        }
    }
}
