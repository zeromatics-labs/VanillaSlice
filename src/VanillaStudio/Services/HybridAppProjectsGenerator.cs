using ZKnow.VanillaStudio.Models;

namespace ZKnow.VanillaStudio.Services
{
    public class HybridAppProjectsGenerator
    {
        private readonly TemplateEngineService _templateEngine;
        private readonly ILogger<HybridAppProjectsGenerator> _logger;

        public HybridAppProjectsGenerator(TemplateEngineService templateEngine, ILogger<HybridAppProjectsGenerator> logger)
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

        public async Task<List<GeneratedFile>> GenerateHybridAppProjectAsync(ProjectConfiguration config)
        {
            try
            {
                _logger.LogInformation("📱 Generating HybridApp project...");

                var parameters = new Dictionary<string, object>
                {
                    ["ProjectName"] = config.ProjectName,
                    ["ProjectNameLower"] = config.ProjectName.ToLower().Replace('.', '_'),
                    ["RootNamespace"] = $"{config.ProjectName}.HybridApp",
                    ["TargetFramework"] = config.TargetFramework,
                    ["AspNetCoreVersion"] = config.AspNetCoreVersion,
                    ["MauiVersion"] = config.MauiVersion,
                    ["MauiTargetFrameworks"] = config.MauiTargetFrameworks,
                    ["MauiWindowsTarget"] = config.MauiWindowsTarget,
                    ["UIFramework"] = config.UIFramework.ToString()
                };

                foreach (var kv in TemplateParameters.Shared(config)) parameters[kv.Key] = kv.Value;

                var generatedFiles = await _templateEngine.GenerateFromTemplateAsync(
                    "HybridApp",
                    parameters,
                    $"{config.ProjectName}.HybridApp",
                    IncludeFileFor(config));

                _logger.LogInformation("✅ Generated {FileCount} HybridApp files", generatedFiles.Count);
                return generatedFiles;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "❌ Failed to generate HybridApp project");
                throw;
            }
        }
    }
}
