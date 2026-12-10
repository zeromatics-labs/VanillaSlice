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

            return new Dictionary<string, object>
            {
                ["IncludeAuthentication"] = c.IncludeAuthentication ? "True" : "False",
                ["UseShippedMigrations"] = useShippedMigrations ? "True" : "False",
                ["CommunityToolkitMauiVersion"] = c.CommunityToolkitMauiVersion,
                ["AppleAuthVersion"] = c.AppleAuthVersion,
                ["DatabaseProvider"] = c.DatabaseProvider.ToString(),
                // Email senders only exist with authentication; "None" keeps the template engine
                // from emitting registrations (templates cannot nest an auth check around them).
                ["EmailProvider"] = c.IncludeAuthentication ? c.EmailProvider.ToString() : "None",
            };
        }
    }
}
