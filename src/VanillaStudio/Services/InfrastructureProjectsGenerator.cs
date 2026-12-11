using ZKnow.VanillaStudio.Models;

namespace ZKnow.VanillaStudio.Services
{
    public class InfrastructureProjectsGenerator
    {
        private readonly ILogger<InfrastructureProjectsGenerator> _logger;
        private readonly TemplateEngineService _templateEngine;

        public InfrastructureProjectsGenerator(ILogger<InfrastructureProjectsGenerator> logger, TemplateEngineService templateEngine)
        {
            _logger = logger;
            _templateEngine = templateEngine;
        }

        public async Task<List<GeneratedFile>> GenerateAllInfrastructureProjectsAsync(ProjectConfiguration config)
        {
            var files = new List<GeneratedFile>();

            try
            {
                _logger.LogInformation("🏗️ Generating Infrastructure projects...");

                // Generate WebAPI project
                files.AddRange(await GenerateWebAPIProjectAsync(config));

                // Generate ServiceDefaults project
                files.AddRange(await GenerateServiceDefaultsProjectAsync(config));

                // Generate AppHost project (if Aspire is enabled)
                if (config.UseAspireOrchestration)
                {
                    files.AddRange(await GenerateAppHostProjectAsync(config));
                }

                _logger.LogInformation("✅ Successfully generated {FileCount} Infrastructure project files", files.Count);
                return files;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "❌ Failed to generate Infrastructure projects");
                throw;
            }
        }

        /// <summary>
        /// Decides which template files belong in the generated WebAPI project.
        /// The path is template-relative with forward slashes, before placeholder substitution.
        /// </summary>
        public static Func<string, bool> WebApiIncludeFileFor(ProjectConfiguration config) => path =>
        {
            // The mobile social sign-in endpoints exist only when a social provider is generated.
            if (path.StartsWith("Identity/", StringComparison.OrdinalIgnoreCase))
            {
                return TemplateParameters.Shared(config)["IncludeExternalLogin"] is "True";
            }

            return true;
        };

        public async Task<List<GeneratedFile>> GenerateWebAPIProjectAsync(ProjectConfiguration config)
        {
            try
            {
                _logger.LogInformation("🌐 Generating WebAPI project...");

                var parameters = new Dictionary<string, object>
                {
                    ["ProjectName"] = config.ProjectName,
                    ["RootNamespace"] = $"{config.ProjectName}.WebAPI",
                    ["TargetFramework"] = config.TargetFramework,
                    ["AspNetCoreVersion"] = config.AspNetCoreVersion,
                    ["NpgsqlVersion"] = config.NpgsqlVersion,
                    ["DatabaseProvider"] = config.DatabaseProvider.ToString(),
                    ["EmailProvider"] = config.EmailProvider.ToString(),
                    ["EmailFromAddress"] = config.EmailFromAddress
                };
                foreach (var kv in TemplateParameters.Shared(config)) parameters[kv.Key] = kv.Value;

                var generatedFiles = await _templateEngine.GenerateFromTemplateAsync(
                    "WebAPI",
                    parameters,
                    $"{config.ProjectName}.WebAPI",
                    WebApiIncludeFileFor(config));

                _logger.LogInformation("✅ Generated {FileCount} WebAPI files", generatedFiles.Count);
                return generatedFiles;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "❌ Failed to generate WebAPI project");
                throw;
            }
        }

        public async Task<List<GeneratedFile>> GenerateServiceDefaultsProjectAsync(ProjectConfiguration config)
        {
            try
            {
                _logger.LogInformation("⚙️ Generating ServiceDefaults project...");

                var parameters = new Dictionary<string, object>
                {
                    ["ProjectName"] = config.ProjectName,
                    ["RootNamespace"] = $"{config.ProjectName}.ServiceDefaults",
                    ["TargetFramework"] = config.TargetFramework,
                    ["AspNetCoreVersion"] = config.AspNetCoreVersion,
                    ["ResiliencePackageVersion"] = config.ResiliencePackageVersion,
                    ["ServiceDiscoveryVersion"] = config.ServiceDiscoveryVersion,
                    ["OpenTelemetryVersion"] = config.OpenTelemetryVersion
                };

                var generatedFiles = await _templateEngine.GenerateFromTemplateAsync(
                    "ServiceDefaults",
                    parameters,
                    $"{config.ProjectName}.ServiceDefaults");

                _logger.LogInformation("✅ Generated {FileCount} ServiceDefaults files", generatedFiles.Count);
                return generatedFiles;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "❌ Failed to generate ServiceDefaults project");
                throw;
            }
        }

        public async Task<List<GeneratedFile>> GenerateAppHostProjectAsync(ProjectConfiguration config)
        {
            try
            {
                _logger.LogInformation("🚀 Generating AppHost project...");

                var parameters = new Dictionary<string, object>
                {
                    ["ProjectName"] = config.ProjectName,
                    ["ProjectNameUnderScored"] = config.ProjectName.Replace('.','_'),
                    ["ProjectNameHyphened"] = config.ProjectName.Replace('.','-'),
                    ["RootNamespace"] = $"{config.ProjectName}.AppHost",
                    ["TargetFramework"] = config.TargetFramework,
                    ["AspNetCoreVersion"] = config.AspNetCoreVersion,
                    ["AspireProjectOpenTag"] = config.AspireProjectOpenTag,
                    ["AspirePackageGroup"] = config.AspirePackageGroup,
                    ["UserSecretsId"] = Guid.NewGuid().ToString()
                };

                var generatedFiles = await _templateEngine.GenerateFromTemplateAsync(
                    "AppHost",
                    parameters,
                    $"{config.ProjectName}.AppHost");

                _logger.LogInformation("✅ Generated {FileCount} AppHost files", generatedFiles.Count);
                return generatedFiles;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "❌ Failed to generate AppHost project");
                throw;
            }
        }
    }
}
