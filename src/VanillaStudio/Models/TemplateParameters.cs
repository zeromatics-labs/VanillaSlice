namespace ZKnow.VanillaStudio.Models
{
    /// <summary>
    /// Template parameters every generator merges into its own dictionary, so a flag
    /// means the same thing in every generated project. Values are strings
    /// ("True"/"False" for bools) because the template engine compares via ToString().
    /// </summary>
    public static class TemplateParameters
    {
        public static Dictionary<string, object> Shared(ProjectConfiguration c)
        {
            // The checked-in migration was authored against exactly this model:
            // SQL Server + Identity tables + the sample Product entity.
            var useShippedMigrations =
                c.DatabaseProvider == DatabaseProvider.SqlServer &&
                c.IncludeAuthentication &&
                c.IncludeSampleData;

            // Provider flags are "False" whenever authentication is off, so a provider block never
            // renders without the identity code it depends on (templates cannot nest the checks).
            var providers = c.IncludeAuthentication ? c.EffectiveExternalProviders : ExternalProviders.None;
            static string Flag(bool on) => on ? "True" : "False";

            return new Dictionary<string, object>
            {
                ["IncludeGoogle"] = Flag(providers.HasFlag(ExternalProviders.Google)),
                ["IncludeMicrosoft"] = Flag(providers.HasFlag(ExternalProviders.Microsoft)),
                ["IncludeApple"] = Flag(providers.HasFlag(ExternalProviders.Apple)),
                ["IncludeExternalLogin"] = Flag(providers != ExternalProviders.None),
                // The mobile apps' custom URI scheme for the social sign-in callback ({scheme}://auth):
                // the project name lowercased, keeping only [a-z0-9], plus ".auth" ("My.App" -> "myapp.auth").
                // Project names start with a letter, so the scheme is a valid RFC 3986 scheme.
                ["CallbackScheme"] = CallbackScheme(c.ProjectName),
                ["IncludeAuthentication"] = c.IncludeAuthentication ? "True" : "False",
                ["UseShippedMigrations"] = useShippedMigrations ? "True" : "False",
                ["CommunityToolkitMauiVersion"] = c.CommunityToolkitMauiVersion,
                ["AppleAuthVersion"] = c.AppleAuthVersion,
                ["DatabaseProvider"] = c.DatabaseProvider.ToString(),
                // Email senders only exist with authentication; "None" keeps the template engine
                // from emitting registrations (templates cannot nest an auth check around them).
                ["EmailProvider"] = c.IncludeAuthentication ? c.EmailProvider.ToString() : "None",
                // Account page stylesheet (spec §6): which block of account.css applies, and whether App.razor links it.
                // Tailwind compiles account.css into app-tailwind.css instead of linking it; templates cannot nest checks.
                ["AccountCssFlavor"] = c.UIFramework switch
                {
                    UIFramework.Bootstrap => "Bootstrap",
                    UIFramework.TailwindCSS => "Tailwind",
                    UIFramework.FluentUI => "Fluent",
                    _ => "Neutral",
                },
                ["AccountCssLink"] = c.IncludeAuthentication && c.UIFramework != UIFramework.TailwindCSS ? "True" : "False",
            };
        }

        public static string CallbackScheme(string projectName) =>
            new string(projectName.ToLowerInvariant().Where(ch => ch is >= 'a' and <= 'z' or >= '0' and <= '9').ToArray()) + ".auth";
    }
}
