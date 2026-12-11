{{#if (eq IncludeAuthentication "True")}}
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
{{/if}}
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.EntityFrameworkCore;
using {{ProjectName}}.Server.Data;
using {{ProjectName}}.Server.DataServices.Extensions;
{{#if (eq IncludeExternalLogin "True")}}
using Microsoft.AspNetCore.Authentication;
using {{ProjectName}}.Server.DataServices.Identity;
{{/if}}
{{#if (eq IncludeAuthentication "True")}}
using {{ProjectName}}.Server.Data.Services;
{{/if}}
using {{ProjectName}}.WebPortal.Components;
{{#if (eq IncludeAuthentication "True")}}
using {{ProjectName}}.WebPortal.Components.Account;
{{/if}}
{{#if (eq UIFramework "FluentUI")}}
using Microsoft.FluentUI.AspNetCore.Components;
{{/if}}

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents()
    .AddInteractiveWebAssemblyComponents()
    .AddAuthenticationStateSerialization();

// UI Framework Services
{{#if (eq UIFramework "FluentUI")}}
builder.Services.AddFluentUIComponents();
{{/if}}

{{#if (eq UIFramework "MudBlazor")}}
builder.Services.AddMudServices();
{{/if}}

{{#if (eq UIFramework "Radzen")}}
builder.Services.AddRadzenComponents();
{{/if}}

{{#if (eq IncludeAuthentication "True")}}
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<IdentityRedirectManager>();
builder.Services.AddScoped<AuthenticationStateProvider, IdentityRevalidatingAuthenticationStateProvider>();

builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = IdentityConstants.ApplicationScheme;
        options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
    })
    .AddIdentityCookies();
{{/if}}

{{#if (eq IncludeAuthentication "True")}}
// API callers (HttpCookieClient, non-browser clients) need a status code, not a 302 to the
// login page. Detection is path-prefix only: every generated controller routes under /api.
builder.Services.ConfigureApplicationCookie(o =>
{
    o.Events.OnRedirectToLogin = ctx =>
    {
        if (ctx.Request.Path.StartsWithSegments("/api"))
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        }
        ctx.Response.Redirect(ctx.RedirectUri);
        return Task.CompletedTask;
    };
    o.Events.OnRedirectToAccessDenied = ctx =>
    {
        if (ctx.Request.Path.StartsWithSegments("/api"))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }
        ctx.Response.Redirect(ctx.RedirectUri);
        return Task.CompletedTask;
    };
});
{{/if}}

{{#if (eq IncludeExternalLogin "True")}}
// Social sign-in. Each provider registers only when its keys are configured, so a project with no
// keys still starts and its login page simply shows no button for that provider. Keys live under
// Authentication:{Provider}:* - keep them in `dotnet user-secrets`, never in a committed file.
// The external cookie (IdentityConstants.ExternalScheme) holds the provider's identity between the
// callback and the account-linking decision, which ExternalAccountLinker makes for web and mobile.
var externalAuth = builder.Services.AddAuthentication();
builder.Services.AddScoped<ExternalAccountLinker>();
// A provider-side failure (denied consent, provider error, invalid state) would otherwise throw into a
// 500. Send it to the scaffold's ExternalLogin page, whose RemoteError parameter shows a status message on
// the login page. A fixed message only: the failure's own text can carry the provider's raw response.
static Task ExternalRemoteFailure(RemoteFailureContext context)
{
    context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("ExternalLogin")
        .LogWarning("External sign-in failed at the provider ({Reason}) for provider {Provider}.", "remote_failure", context.Scheme.Name);
    context.Response.Redirect(context.Request.PathBase + "/Account/ExternalLogin?RemoteError=" +
        Uri.EscapeDataString("Sign-in was cancelled or could not be completed."));
    context.HandleResponse();
    return Task.CompletedTask;
}
{{/if}}
{{#if (eq IncludeGoogle "True")}}
if (builder.Configuration["Authentication:Google:ClientId"] is { Length: > 0 } googleClientId &&
    builder.Configuration["Authentication:Google:ClientSecret"] is { Length: > 0 } googleClientSecret)
{
    externalAuth.AddGoogle(o =>
    {
        o.SignInScheme = IdentityConstants.ExternalScheme;
        o.ClientId = googleClientId;
        o.ClientSecret = googleClientSecret;
        o.Events.OnRemoteFailure = ExternalRemoteFailure;
        // The handler reads Google's v3 userinfo endpoint, which reports "email_verified" but the
        // handler does not map it. ExternalEmailVerification trusts a Google email only with it.
        o.ClaimActions.MapJsonKey("email_verified", "email_verified");
    });
}
{{/if}}
{{#if (eq IncludeMicrosoft "True")}}
if (builder.Configuration["Authentication:Microsoft:ClientId"] is { Length: > 0 } microsoftClientId &&
    builder.Configuration["Authentication:Microsoft:ClientSecret"] is { Length: > 0 } microsoftClientSecret)
{
    // Microsoft account emails are never treated as verified (see ExternalEmailVerification).
    externalAuth.AddMicrosoftAccount(o =>
    {
        o.SignInScheme = IdentityConstants.ExternalScheme;
        o.ClientId = microsoftClientId;
        o.ClientSecret = microsoftClientSecret;
        o.Events.OnRemoteFailure = ExternalRemoteFailure;
    });
}
{{/if}}
{{#if (eq IncludeApple "True")}}
// Apple returns to /signin-apple with a cross-site form POST (response_mode=form_post), so the
// external cookie that carries the result must be SameSite=None, which browsers accept only with Secure.
builder.Services.ConfigureExternalCookie(o =>
{
    o.Cookie.SameSite = SameSiteMode.None;
    o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
});
// The Apple handler writes access/refresh/ID tokens to its log at Trace; never let them out.
builder.Logging.AddFilter("AspNet.Security.OAuth.Apple.AppleAuthenticationHandler", LogLevel.Debug);
if (builder.Configuration["Authentication:Apple:ClientId"] is { Length: > 0 } appleClientId &&
    builder.Configuration["Authentication:Apple:TeamId"] is { Length: > 0 } appleTeamId &&
    builder.Configuration["Authentication:Apple:KeyId"] is { Length: > 0 } appleKeyId &&
    builder.Configuration["Authentication:Apple:PrivateKeyPath"] is { Length: > 0 } applePrivateKeyPath)
{
    // The .p8 key downloaded from the Apple developer portal; a relative path is resolved
    // against the content root. Keep the file out of source control.
    var appleKeyFile = Path.GetFullPath(applePrivateKeyPath, builder.Environment.ContentRootPath);
    externalAuth.AddApple(o =>
    {
        o.SignInScheme = IdentityConstants.ExternalScheme;
        o.ClientId = appleClientId;
        o.TeamId = appleTeamId;
        o.KeyId = appleKeyId;
        o.Events.OnRemoteFailure = ExternalRemoteFailure;
        // The library's key loader: sets GenerateClientSecret and signs the client secret with this key.
        o.UsePrivateKey(_ => new Microsoft.Extensions.FileProviders.Physical.PhysicalFileInfo(new FileInfo(appleKeyFile)));
    });
}
{{/if}}

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection") ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");
builder.Services.AddDbContext<AppDbContext>(options =>
{
{{#if (eq DatabaseProvider "SqlServer")}}
    options.UseSqlServer(connectionString);
{{/if}}
{{#if (eq DatabaseProvider "PostgreSQL")}}
    options.UseNpgsql(connectionString);
{{/if}}
{{#if (eq DatabaseProvider "SQLite")}}
    // Must resolve to the SAME file as the other host - see SqliteConnectionStringResolver.
    options.UseSqlite(SqliteConnectionStringResolver.Resolve(connectionString));
{{/if}}
});
builder.Services.AddDatabaseDeveloperPageExceptionFilter();

{{#if (eq IncludeAuthentication "True")}}
builder.Services.AddIdentityCore<ApplicationUser>(options => options.SignIn.RequireConfirmedAccount = true)
    .AddEntityFrameworkStores<AppDbContext>()
    .AddSignInManager()
    .AddDefaultTokenProviders();
{{/if}}

{{#if (eq EmailProvider "Dev")}}
builder.Services.AddSingleton<IEmailSender<ApplicationUser>, DevEmailSender>();
{{/if}}
{{#if (eq EmailProvider "Smtp")}}
builder.Services.AddSingleton<IEmailSender<ApplicationUser>, SmtpEmailSender>();
{{/if}}
{{#if (eq EmailProvider "SendGrid")}}
builder.Services.AddHttpClient<IEmailSender<ApplicationUser>, SendGridEmailSender>();
{{/if}}
builder.Services.AddServerSideFeatureServices();

// Dialog Service
builder.Services.AddSingleton<{{ProjectName}}.Framework.Services.DialogService>();

// Toast Service
builder.Services.AddSingleton<{{ProjectName}}.Framework.Services.ToastService>();

// Add services to the container.
var controllersAssembly = new AssemblyPart((typeof(FeaturesRegistrationExt)).Assembly);
builder.Services.AddControllers().PartManager.ApplicationParts.Add(controllersAssembly);
builder.Services.AddControllers();
var app = builder.Build();

app.MapDefaultEndpoints();
app.UseMiddleware<ErrorHandlerMiddleware>();
// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseWebAssemblyDebugging();
    app.UseMigrationsEndPoint();
    var scope = app.Services.CreateScope();
    var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
{{#if (eq UseShippedMigrations "True")}}
    dbContext.Database.Migrate();
{{/if}}
{{#unless (eq UseShippedMigrations "True")}}
    // No checked-in EF migration matches this configuration; create the schema directly.
    dbContext.Database.EnsureCreated();
{{/unless}}
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();

{{#if (eq IncludeAuthentication "True")}}
app.UseAuthentication();
{{/if}}
app.UseAuthorization();

app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddInteractiveWebAssemblyRenderMode()
    .AddAdditionalAssemblies([
        typeof({{ProjectName}}.WebPortal.Client._Imports).Assembly,
        typeof({{ProjectName}}.Razor._Imports).Assembly]);

{{#if (eq IncludeAuthentication "True")}}
// Add additional endpoints required by the Identity /Account Razor components.
app.MapAdditionalIdentityEndpoints();
{{/if}}
app.MapControllers();
app.Run();
