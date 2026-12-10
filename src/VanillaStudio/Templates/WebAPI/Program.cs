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

app.MapControllers();

app.Run();
