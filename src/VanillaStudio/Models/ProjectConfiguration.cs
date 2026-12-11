using System.ComponentModel.DataAnnotations;

namespace ZKnow.VanillaStudio.Models
{
    public class ProjectConfiguration
    {
        [Required]
        [Display(Name = "Project Name")]
        public string ProjectName { get; set; } = string.Empty;

        [Required]
        [Display(Name = "Root Namespace")]
        public string RootNamespace { get; set; } = string.Empty;

        [Display(Name = "Output Directory")]
        public string OutputDirectory { get; set; } = string.Empty;

        [Display(Name = "Project Description")]
        public string Description { get; set; } = string.Empty;

        [Display(Name = "Author Name")]
        public string AuthorName { get; set; } = string.Empty;

        // Platform Selection
        public PlatformType PlatformType { get; set; } = PlatformType.WebAndMaui;

        // Individual Platform Flags (new checkbox approach)
        public bool IncludeWebProject { get; set; } = true;
        public bool IncludeHybridMaui { get; set; } = true;
        public bool IncludeMauiNative { get; set; } = false;

        // MAUI Navigation Configuration
        public MauiNavigationType MauiNavigationType { get; set; } = MauiNavigationType.Tabs;

        // Razor Component Strategy
        public ComponentStrategy ComponentStrategy { get; set; } = ComponentStrategy.CommonLibrary;

        // Rendering Mode
        public RenderingMode RenderingMode { get; set; } = RenderingMode.Auto;

        // Additional Features
        public bool IncludeAuthentication { get; set; } = true;
        public bool IncludeDatabase { get; set; } = true;
        public bool IncludeApiControllers { get; set; } = true;
        public bool IncludeSampleComponents { get; set; } = true;
        public bool IncludeSampleData { get; set; } = true;

        // Email Configuration (used when IncludeAuthentication is true — account confirmation
        // and password reset both send links through the selected provider)
        public EmailProvider EmailProvider { get; set; } = EmailProvider.Dev;
        public string EmailFromAddress { get; set; } = "noreply@localhost";

        // Social sign-in (used when IncludeAuthentication is true). What the user ticked in the wizard;
        // templates read EffectiveExternalProviders instead.
        public ExternalProviders ExternalProviders { get; set; } = ExternalProviders.None;

        /// <summary>
        /// The providers actually generated. App Store Review Guideline 4.8: an iOS app that offers
        /// another social sign-in must also offer Sign in with Apple, so Apple is added whenever Google
        /// or Microsoft is selected together with an iOS-capable MAUI host.
        /// </summary>
        public ExternalProviders EffectiveExternalProviders =>
            (ExternalProviders & (ExternalProviders.Google | ExternalProviders.Microsoft)) != 0 && (IncludeHybridMaui || IncludeMauiNative)
                ? ExternalProviders | ExternalProviders.Apple
                : ExternalProviders;

        /// <summary>True when Apple is selected only because Guideline 4.8 requires it.</summary>
        public bool IsAppleForced =>
            !ExternalProviders.HasFlag(ExternalProviders.Apple) && EffectiveExternalProviders.HasFlag(ExternalProviders.Apple);

        // Database Configuration
        public DatabaseProvider DatabaseProvider { get; set; } = DatabaseProvider.SqlServer;
        public string ConnectionStringName { get; set; } = "DefaultConnection";

        // UI Framework Selection
        public UIFramework UIFramework { get; set; } = UIFramework.Bootstrap;

        // .NET Version
        public DotNetVersion DotNetVersion { get; set; } = DotNetVersion.Net10;

        // Advanced Options
        public bool UseAspireOrchestration { get; set; } = true;
        public bool IncludeDockerSupport { get; set; } = false;
        public bool IncludeTestProjects { get; set; } = false;

        // Computed version strings, all delegated to the selected .NET version profile.
        // An unsupported value (e.g. the removed .NET 9) falls back to the default profile here;
        // GenerateProjectAsync rejects it before anything is generated.
        private DotNetVersionProfile Profile =>
            DotNetVersionProfiles.TryGet(DotNetVersion, out var p) ? p : DotNetVersionProfiles.All[0];

        public string TargetFramework             => Profile.TargetFramework;
        public string AspNetCoreVersion           => Profile.AspNetCoreVersion;
        public string NpgsqlVersion               => Profile.NpgsqlVersion;
        public string MauiVersion                 => Profile.MauiVersion;
        public string CommunityToolkitMauiVersion => Profile.CommunityToolkitMauiVersion;
        public string AppleAuthVersion            => Profile.AppleAuthVersion;
        public string MauiTargetFrameworks        =>
            $"{TargetFramework}-android;{TargetFramework}-ios;{TargetFramework}-maccatalyst";
        public string MauiWindowsTarget           => $"{TargetFramework}-windows10.0.19041.0";

        // Aspire versions independently of .NET; the SDK attribute on <Project> pulls in the hosting package.
        public string AspireVersion               => Profile.AspireSdkVersion;
        public string ResiliencePackageVersion    => Profile.ResiliencePackageVersion;
        public string ServiceDiscoveryVersion     => Profile.ServiceDiscoveryVersion;
        public string OpenTelemetryVersion        => Profile.OpenTelemetryVersion;

        public string AspireProjectOpenTag => $"<Project Sdk=\"Aspire.AppHost.Sdk/{Profile.AspireSdkVersion}\">";
        public string AspirePackageGroup => "";

        public ProjectConfiguration()
        {
#if DEBUG
            ProjectName = "ZKnowledge.Enterprise";
            RootNamespace = "ZKnowledge.Enterprise";
            OutputDirectory = Path.Combine(Directory.GetCurrentDirectory(), "ZKnowledge.Enterprise");
#else
            // Set default output directory to current directory + project name
            if (!string.IsNullOrEmpty(ProjectName))
            {
                OutputDirectory = Path.Combine(Directory.GetCurrentDirectory(), ProjectName);
            }
#endif
        }
    }

    public enum DotNetVersion
    {
        [Display(Name = ".NET 10 (LTS)")]
        Net10 = 2,

        [Display(Name = ".NET 11 (STS)")]
        Net11 = 3
    }

    public enum PlatformType
    {
        [Display(Name = "Web Application Only")]
        WebOnly = 1,

        [Display(Name = "Web Application + MAUI Mobile App")]
        WebAndMaui = 2
    }

    public enum ComponentStrategy
    {
        [Display(Name = "Common Razor Library (Reusable across projects)")]
        CommonLibrary = 1,

        [Display(Name = "Embedded Components (Directly in WebPortal project)")]
        Embedded = 2
    }

    public enum RenderingMode
    {
        [Display(Name = "Auto Render (Server + WebAssembly hybrid)")]
        Auto = 1,

        [Display(Name = "Server-Side Interactive Only")]
        ServerOnly = 2,

        [Display(Name = "Static Server-Side Rendering (SSR) Only")]
        StaticSSR = 3
    }

    public enum DatabaseProvider
    {
        [Display(Name = "SQL Server")]
        SqlServer = 1,

        [Display(Name = "SQLite")]
        SQLite = 2,

        [Display(Name = "PostgreSQL")]
        PostgreSQL = 3,

        [Display(Name = "No Database")]
        None = 4
    }

    [Flags]
    public enum ExternalProviders
    {
        None = 0,
        Google = 1,
        Microsoft = 2,
        Apple = 4
    }

    public enum EmailProvider
    {
        [Display(Name = "Development (writes links to console and sent-emails/)")]
        Dev = 1,

        [Display(Name = "SMTP")]
        Smtp = 2,

        [Display(Name = "SendGrid")]
        SendGrid = 3
    }

    public enum UIFramework
    {
        [Display(Name = "Bootstrap 5 (Default)")]
        Bootstrap = 1,

        [Display(Name = "Microsoft Fluent UI")]
        FluentUI = 2,

        [Display(Name = "MudBlazor (Material Design)")]
        MudBlazor = 3,

        [Display(Name = "Radzen Blazor Components")]
        Radzen = 4,

        [Display(Name = "Tailwind CSS")]
        TailwindCSS = 5
    }

    public enum MauiNavigationType
    {
        [Display(Name = "Tab Navigation")]
        Tabs = 1,

        [Display(Name = "Flyout Navigation")]
        Flyout = 2
    }

    public class ProjectGenerationResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public List<string> Errors { get; set; } = new();
        public List<string> Warnings { get; set; } = new();
        public string? DownloadUrl { get; set; }
        public string? ProjectPath { get; set; }
        public List<GeneratedFile> GeneratedFiles { get; set; } = new();
        public byte[]? ZipData { get; set; }
        public string? ZipFileName { get; set; }
    }

    public class GeneratedFile
    {
        public string RelativePath { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public FileType Type { get; set; }
    }

    public enum FileType
    {
        CSharpCode,
        ProjectFile,
        SolutionFile,
        RazorComponent,
        JsonConfig,
        Other
    }
}
