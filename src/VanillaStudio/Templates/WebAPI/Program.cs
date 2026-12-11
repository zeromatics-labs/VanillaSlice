using Microsoft.AspNetCore.Mvc.ApplicationParts;
{{#if (eq IncludeAuthentication "True")}}
using Microsoft.AspNetCore.Identity;
{{/if}}
using Microsoft.EntityFrameworkCore;
using {{ProjectName}}.Server.Data;
{{#if (eq IncludeAuthentication "True")}}
using {{ProjectName}}.Server.Data.Services;
{{/if}}
using {{ProjectName}}.Server.DataServices.Extensions;
{{#if (eq IncludeExternalLogin "True")}}
using Microsoft.AspNetCore.Authentication;
using {{ProjectName}}.Server.DataServices.Identity;
using {{ProjectName}}.WebAPI.Identity;
{{/if}}

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();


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

{{#if (eq IncludeAuthentication "True")}}
builder.Services.AddIdentityApiEndpoints<ApplicationUser>(options =>
    {
        options.SignIn.RequireConfirmedAccount = true;
    })
    .AddEntityFrameworkStores<AppDbContext>();
{{/if}}

{{#if (eq IncludeExternalLogin "True")}}
// Social sign-in. Each provider registers only when its keys are configured, so a project with no
// keys still starts and its login page simply shows no button for that provider. Keys live under
// Authentication:{Provider}:* - keep them in `dotnet user-secrets`, never in a committed file.
// The external cookie (IdentityConstants.ExternalScheme) holds the provider's identity between the
// callback and the account-linking decision, which ExternalAccountLinker makes for web and mobile.
var externalAuth = builder.Services.AddAuthentication();
builder.Services.AddScoped<ExternalAccountLinker>();
// One-time codes for the mobile sign-in (/identity/external/*). The in-memory cache is enough for a
// single instance; with several instances, register a distributed cache and see ExternalLoginCodeStore.
builder.Services.AddDistributedMemoryCache();
builder.Services.AddSingleton<ExternalLoginCodeStore>();
// The mobile apps' callback URI: the only redirect target the /identity/external endpoints accept, and
// where a failed provider round trip sends the browser back. Override with Authentication:MobileRedirectUri
// if the apps register a different one.
var mobileRedirectUri = builder.Configuration["Authentication:MobileRedirectUri"] is { Length: > 0 } configuredMobileRedirectUri
    ? configuredMobileRedirectUri
    : "{{CallbackScheme}}://auth";
// A denied consent or provider error returns to the app with ?error=sign_in_failed instead of a 500.
var remoteFailureToApp = IdentityExternalEndpoints.RemoteFailureToApp(mobileRedirectUri);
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
        o.Events.OnRemoteFailure = remoteFailureToApp;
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
        o.Events.OnRemoteFailure = remoteFailureToApp;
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
        o.Events.OnRemoteFailure = remoteFailureToApp;
        // The library's key loader: sets GenerateClientSecret and signs the client secret with this key.
        o.UsePrivateKey(_ => new Microsoft.Extensions.FileProviders.Physical.PhysicalFileInfo(new FileInfo(appleKeyFile)));
    });
}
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

builder.Services.AddAuthorization();

builder.Services.AddServerSideFeatureServices();

// Add services to the container.
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

builder.Services.AddControllers()
    .PartManager.ApplicationParts.Add(new AssemblyPart(typeof({{ProjectName}}.Server.DataServices.Extensions.FeaturesRegistrationExt).Assembly));

var app = builder.Build();

app.MapDefaultEndpoints();
app.UseMiddleware<ErrorHandlerMiddleware>();
// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();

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

app.UseHttpsRedirection();

{{#if (eq IncludeAuthentication "True")}}
app.UseAuthentication();
{{/if}}
app.UseAuthorization();

{{#if (eq IncludeAuthentication "True")}}
app.MapGroup("/identity").MapIdentityApi<ApplicationUser>();
{{/if}}
{{#if (eq IncludeExternalLogin "True")}}
// Mobile social sign-in (see mobileRedirectUri above).
app.MapGroup("/identity").MapExternalIdentityEndpoints(mobileRedirectUri);
{{/if}}

app.MapControllers();

app.Run();
