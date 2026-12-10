using System.Text;
using ZKnow.VanillaStudio.Models;

namespace ZKnow.VanillaStudio.Services
{
    /// <summary>The solution-level README.md, emitted only when it has something to say.</summary>
    public static class GeneratedReadme
    {
        /// <summary>
        /// Social sign-in notes for solutions that have a MAUI app and at least one provider;
        /// <c>null</c> otherwise.
        /// </summary>
        public static string? Build(ProjectConfiguration config)
        {
            var shared = TemplateParameters.Shared(config);
            if (shared["IncludeExternalLogin"] is not "True" || !(config.IncludeHybridMaui || config.IncludeMauiNative))
            {
                return null;
            }

            var apps = string.Join(" and ", new[]
            {
                config.IncludeHybridMaui ? $"{config.ProjectName}.HybridApp" : null,
                config.IncludeMauiNative ? $"{config.ProjectName}.MauiNativeApp" : null,
            }.Where(a => a is not null));
            var scheme = shared["CallbackScheme"];

            var sb = new StringBuilder();
            sb.AppendLine($"# {config.ProjectName}");
            sb.AppendLine();
            sb.AppendLine("## Social sign-in on the Android emulator");
            sb.AppendLine();
            sb.AppendLine($"{apps} sign in with Google, Microsoft or Apple through the system browser and the WebAPI project, and come back to the app on `{scheme}://auth`.");
            sb.AppendLine();
            sb.AppendLine("Provider keys:");
            sb.AppendLine();
            sb.AppendLine("- Set them as `Authentication:<Provider>:*` user secrets. Mobile sign-in uses the **WebAPI** project, web sign-in uses **WebPortal**, so set the keys on both if you ship both.");
            sb.AppendLine($"- The WebAPI project has no `UserSecretsId`. Run `dotnet user-secrets init` in `{config.ProjectName}.WebAPI` before setting keys there.");
            sb.AppendLine("- Selecting Apple makes the external cookie Secure-only, so Apple sign-in needs the `https` launch profile in local development.");
            sb.AppendLine("- A provider without keys is simply unavailable: the app shows \"This sign-in option isn't configured on the server.\"");
            sb.AppendLine();
            sb.AppendLine("Google rejects private-IP redirect URIs, so the emulator's default `https://10.0.2.2:7202` cannot be used for social sign-in. Use the host's loopback instead:");
            sb.AppendLine();
            sb.AppendLine("1. Run `adb reverse tcp:7202 tcp:7202` (repeat after each emulator restart).");
            sb.AppendLine("2. In the app's `Services/ApiEndpoints.cs`, set `ApiEndpoints.BaseAddress` to `https://localhost:7202`.");
            sb.AppendLine("3. Register `https://localhost:7202/signin-google` as an authorized redirect URI in the Google Cloud console (the Microsoft and Apple equivalents are `/signin-microsoft` and `/signin-apple`).");
            sb.AppendLine("4. If the emulator's browser rejects the development certificate, use a dev tunnel (`devtunnel host`) and set `ApiEndpoints.BaseAddress` and the provider redirect URI to the tunnel URL instead.");
            sb.AppendLine();
            sb.AppendLine("Email and password sign-in on the emulator is unaffected and keeps working with the default `10.0.2.2` address.");
            sb.AppendLine();
            sb.AppendLine("## Platform support");
            sb.AppendLine();
            sb.AppendLine("Social sign-in is supported on Android, iOS and Mac Catalyst (not device-verified: Android is build-verified only; iOS and Mac Catalyst are not built by VanillaSlice's tests). On Windows the provider buttons are not shown (WebAuthenticator does not support unpackaged Windows apps); email and password still work there.");
            return sb.ToString();
        }
    }
}
