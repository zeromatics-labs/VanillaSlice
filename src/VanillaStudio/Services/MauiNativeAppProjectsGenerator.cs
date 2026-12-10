using ZKnow.VanillaStudio.Models;

namespace ZKnow.VanillaStudio.Services
{
    public class MauiNativeAppProjectsGenerator
    {
        private readonly TemplateEngineService _templateEngine;
        private readonly ILogger<MauiNativeAppProjectsGenerator> _logger;

        public MauiNativeAppProjectsGenerator(TemplateEngineService templateEngine, ILogger<MauiNativeAppProjectsGenerator> logger)
        {
            _templateEngine = templateEngine;
            _logger = logger;
        }

        /// <summary>
        /// Decides which template files belong in the generated project. The path is template-relative with
        /// forward slashes, before placeholder substitution.
        /// </summary>
        public static Func<string, bool> IncludeFileFor(ProjectConfiguration config) => path =>
        {
            // The callback activity only exists to receive the social sign-in redirect.
            if (path.EndsWith("WebAuthenticatorCallbackActivity.cs", StringComparison.OrdinalIgnoreCase))
            {
                return TemplateParameters.Shared(config)["IncludeExternalLogin"] is "True";
            }

            return true;
        };

        public async Task<List<GeneratedFile>> GenerateMauiNativeAppProjectAsync(ProjectConfiguration config)
        {
            try
            {
                _logger.LogInformation("📱 Generating MAUI Native App project...");

                var parameters = new Dictionary<string, object>
                {
                    ["ProjectName"] = config.ProjectName,
                    ["ProjectNameLower"] = config.ProjectName.ToLower().Replace('.', '_'),
                    ["RootNamespace"] = $"{config.ProjectName}.MauiNativeApp",
                    ["TargetFramework"] = config.TargetFramework,
                    ["AspNetCoreVersion"] = config.AspNetCoreVersion,
                    ["MauiVersion"] = config.MauiVersion,
                    ["MauiTargetFrameworks"] = config.MauiTargetFrameworks,
                    ["MauiWindowsTarget"] = config.MauiWindowsTarget,
                    ["NavigationType"] = config.MauiNavigationType.ToString()
                };

                foreach (var kv in TemplateParameters.Shared(config)) parameters[kv.Key] = kv.Value;

                var generatedFiles = await _templateEngine.GenerateFromTemplateAsync(
                    "MauiNativeApp",
                    parameters,
                    $"{config.ProjectName}.MauiNativeApp",
                    IncludeFileFor(config));

                _logger.LogInformation("✅ Generated {FileCount} MAUI Native App files with {NavigationType} navigation",
                    generatedFiles.Count, config.MauiNavigationType);

                return generatedFiles;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "❌ Failed to generate MAUI Native App project");
                throw;
            }
        }
    }
}