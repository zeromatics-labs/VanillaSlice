{{#if (eq IncludeAuthentication "True")}}
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
{{/if}}
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.EntityFrameworkCore;
using {{ProjectName}}.Server.Data;
using {{ProjectName}}.Server.DataServices.Extensions;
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
