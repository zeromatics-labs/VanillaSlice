# Identity A.2 (Social Login, Runtime Verification, Styling) and .NET 11 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make VanillaSlice-generated projects sign users in for real on web and mobile (email/password plus optional Google, Microsoft and Apple), prove it with a runtime test, protect generated endpoints by default, style the account pages per UI framework, and target .NET 10/11 instead of 9/10.

**Architecture:** Changes are template edits under `src/VanillaStudio/Templates/**`, with generator and wizard changes in `src/VanillaStudio/{Models,Services,Components}`. Templates are gated only by `{{#if (eq Param "Value")}}` and `{{#unless …}}` blocks (no nesting, no else), so every new gate is a string parameter computed in C#. Social login reuses Identity's external cookie and `SignInManager`; mobile gets a one-time code plus PKCE exchange that returns the same token shape as `/identity/login`.

**Tech Stack:** .NET 10/11, ASP.NET Core Identity (`MapIdentityApi`, scaffolded Account pages), Blazor (Auto render mode), .NET MAUI (Hybrid and Native) `WebAuthenticator`, EF Core (SQL Server, SQLite, PostgreSQL), xUnit.

**Spec:** `docs/superpowers/specs/2026-12-10-identity-a2-social-login-net11-design.md`. Read it first. Section numbers (§) below refer to it.

## Global Constraints

- The template engine supports only non-nested `{{#if (eq X "Y")}}…{{/if}}` and `{{#unless (eq X "Y")}}…{{/unless}}`. Comparison is case-insensitive on `ToString()`, so a `bool` parameter compares as `"True"`/`"False"`. Never nest blocks; compute a combined parameter in C# instead.
- SliceFactory templates pass through the VanillaStudio engine at project generation (`{{…}}` resolved then) and through SliceFactory's own engine at slice generation (`__name__` placeholders).
- WebPortal must never call `AddIdentityApiEndpoints` (Phase A §3.1 caveat).
- No access or refresh token may appear in a URL, a redirect, or a log line.
- A generated project with providers selected but no keys configured must start and run.
- VanillaStudio and the test project stay on `net10.0`. Only generated output gains `net11.0`.
- Wizard .NET options are exactly **".NET 10 (LTS)"** (default) and **".NET 11 (STS)"**.
- Rejection message for .NET 9: **".NET 9 is no longer supported; choose .NET 10 (LTS) or .NET 11."**
- Mobile "not configured" message: **"This sign-in option isn't configured on the server."**
- Web conflict message: **"An account with this email already exists. Sign in with your password, then add {Provider} under Manage → External logins."** Mobile uses the same text.
- Microsoft account emails are never treated as verified (§5.5).
- Build matrix and runtime tests use `RenderingMode.Auto` (ServerOnly/StaticSSR are a known pre-existing break, §6).
- Every commit message ends with:
  ```
  Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>
  Claude-Session: https://claude.ai/code/session_01WiNYJghkyci8zxA5gnAj32
  ```

## Review Focus

1. **Replayed or raced exchange code.** Two concurrent `POST /identity/external/exchange` calls with the same code must yield exactly one success. Test owned by Task 7.
2. **`redirect_uri` that is a prefix or near-match of the allowed callback** (`{scheme}://auth.evil`, `{scheme}://auth/../x`, a different case) is rejected. Exact ordinal match only. Test owned by Task 7.
3. **User closes the system browser mid-flow.** The MAUI client returns a failed `IdentityResultDto` with no exception and no error message, and the login screen stays usable. Test owned by Task 8 (an `ExternalLoginClient` unit test with a fake authenticator returning `null`).
4. **Provider selected, keys missing.** The web login page shows no button for that provider, and the WebAPI challenge returns 400 with no 500. Test owned by Task 6 (runtime: app starts with empty `Authentication:*` config) and Task 7 (challenge for an unregistered scheme returns 400).
5. **Auth-off project with SQL Server** must start without EF "pending model changes" errors. The shipped migration contains Identity tables, so it must not be shipped when auth is off. Test owned by Task 1 (generation assertion that no `Migrations/` file is generated for auth-off SqlServer, and `Program.cs` uses `EnsureCreated`).

---

## File Structure

| Area | Files | Responsibility |
|---|---|---|
| Version profiles | Create `src/VanillaStudio/Models/DotNetVersionProfile.cs` | One record per supported .NET version; lookup by enum |
| Template params | Create `src/VanillaStudio/Models/TemplateParameters.cs` | `ProjectConfiguration` → shared auth/provider/version parameter dictionary used by every generator |
| Config | Modify `src/VanillaStudio/Models/ProjectConfiguration.cs` | `ExternalProviders` flags; version properties delegate to the profile |
| Wizard | Modify `src/VanillaStudio/Components/Pages/ProjectWizard.razor` | .NET cards; provider checkboxes; Apple force rule |
| Generators | Modify `src/VanillaStudio/Services/{WebPortalProjectsGenerator,InfrastructureProjectsGenerator,PlatformProjectsGenerator,HybridAppProjectsGenerator,MauiNativeAppProjectsGenerator,SliceFactoryProjectGenerator,TemplateBasedServerDataGenerator,EnhancedProjectGenerationService}.cs` | Merge shared params; file inclusion rules |
| Server auth | Modify `Templates/WebPortal/Program.cs`, `Templates/WebAPI/Program.cs`; create `Templates/ServerDataServices/Identity/ExternalAccountLinker.cs`, `Templates/WebAPI/Identity/IdentityExternalEndpoints.cs`, `Templates/WebAPI/Identity/ExternalLoginCodeStore.cs` | Provider registration, linking policy, mobile exchange |
| Web account | Modify `Templates/WebPortal/Components/Account/Pages/ExternalLogin.razor_`, `…/Pages/_Imports.razor_`, `…/Shared/ManageLayout.razor_`; create `…/Shared/AccountLayout.razor_`, `…/SCAFFOLD-PATCHES.md`, `Templates/WebPortal/wwwroot/css/account.css` | Linker delegation, wrapper layout, styling |
| Controllers | Modify `Templates/ServerDataServices/Controllers/Products/*.cs`, `Templates/SliceFactory/Templates/Controllers/**/*.cs` | `[Authorize]` / `[AllowAnonymous]` |
| SliceFactory | Modify `Templates/SliceFactory/{Cli/CliOptions.cs,Cli/SliceManifest.cs,Cli/CliRunner.cs,Services/TemplateEngineService.cs,Services/FeatureManagementService.cs,Components/Pages/Index.razor_}` | Per-slice `IsPublic` |
| Client shared | Modify `Templates/ClientShared/Helpers/BaseHttpClient.cs`, `Templates/ClientShared/Identity/{IdentityClient,MauiAuthenticationStateProvider}.cs`; create `Templates/ClientShared/Identity/{ExternalLoginClient,IExternalBrowserAuthenticator}.cs` | 401 contract; PKCE and exchange |
| MAUI | Create `Templates/{HybridApp,MauiNativeApp}/Services/{MauiExternalBrowserAuthenticator,ApiEndpoints}.cs`, `Templates/{HybridApp,MauiNativeApp}/Platforms/Android/WebAuthenticatorCallbackActivity.cs`, `Templates/HybridApp/Components/Pages/Account/ExternalLoginButtons.razor_`; modify both `MauiProgram.cs`, both `Platforms/{iOS,MacCatalyst}/Info.plist`, `Templates/HybridApp/Components/Pages/Account/Login.razor_`, `Templates/MauiNativeApp/Features/Account/LoginPage.xaml(.cs)` | Browser flow, callback wiring, buttons |
| Tests | Create `tests/VanillaSlice.Tests/{AuthOffGenerationTests,DotNetVersionProfileTests,SecureByDefaultTests,ExternalLoginGenerationTests,RuntimeIdentityFlowTests,GeneratedAppHost,MauiBuildTests}.cs`, `tests/VanillaSlice.Tests/Fakes/FakeExternalAuthStartup.cs.txt`; modify `GeneratedProjectSmokeTests.cs` | Generation, build, runtime, MAUI build |
| Docs | Modify `README.md`; generated `Templates/…/README` section (Task 8) | Truthful status matrix |

---

### Task 1: Auth-off generation compiles

Fixes spec §1 item 6 and Review Focus 5.

**Files:**
- Create: `src/VanillaStudio/Models/TemplateParameters.cs`
- Modify: `Templates/WebPortal/Program.cs`, `Templates/WebAPI/Program.cs`, `src/VanillaStudio/Services/TemplateBasedServerDataGenerator.cs`, `src/VanillaStudio/Services/WebPortalProjectsGenerator.cs`, `src/VanillaStudio/Services/InfrastructureProjectsGenerator.cs`
- Test: `tests/VanillaSlice.Tests/AuthOffGenerationTests.cs`, `tests/VanillaSlice.Tests/GeneratedProjectSmokeTests.cs`

**Interfaces:**
- Produces: `public static class TemplateParameters { public static Dictionary<string, object> Shared(ProjectConfiguration c); }`. It returns at least `IncludeAuthentication` ("True"/"False"), `UseShippedMigrations` ("True"/"False"), `DatabaseProvider`, `EmailProvider`. Later tasks add keys here; every generator merges it into its own dictionary (`foreach (var kv in TemplateParameters.Shared(config)) parameters[kv.Key] = kv.Value;`).
- `UseShippedMigrations` = `DatabaseProvider == SqlServer && IncludeAuthentication && IncludeSampleData`. The checked-in migration was authored against exactly that model.

- [ ] **Step 1: Write the failing tests** in `AuthOffGenerationTests`:
  - `WebPortal_program_has_no_identity_references_when_auth_off`. Generate WebPortal with `IncludeAuthentication=false`. Assert `Program.cs` contains none of `ApplicationUser`, `IdentityRevalidatingAuthenticationStateProvider`, `MapAdditionalIdentityEndpoints`, `AddIdentityCookies`, `IEmailSender`.
  - `WebApi_program_has_no_identity_references_when_auth_off`. Assert none of `AddIdentityApiEndpoints`, `MapIdentityApi`, `ApplicationUser`, `IEmailSender`. Assert `UseAuthentication` is absent too.
  - `ServerData_omits_email_senders_when_auth_off`. `HasFile(files, "DevEmailSender.cs")`, `SmtpEmailSender.cs` and `SendGridEmailSender.cs` are all false.
  - `SqlServer_auth_off_ships_no_migrations_and_uses_EnsureCreated`. No generated path contains `Migrations/`; both `Program.cs` files contain `EnsureCreated()` and not `Migrate()`.
  - `SqlServer_auth_on_with_sample_data_ships_migrations`. Migrations are present; `Program.cs` contains `Migrate()`.
- [ ] **Step 2: Add the failing build case.** In `GeneratedProjectSmokeTests`, add a theory `Generated_project_without_identity_builds(UIFramework)` over all five frameworks: `IncludeAuthentication=false`, SQLite, Auto, no MAUI, no Aspire. It uses the same build helper as the existing test.
- [ ] **Step 3: Run and confirm failure.** Run `dotnet test tests/VanillaSlice.Tests --filter "FullyQualifiedName~AuthOffGenerationTests|FullyQualifiedName~Generated_project_without_identity_builds"`. Expected: FAIL. The assertions find `ApplicationUser`; the build fails with CS0246 on `ApplicationUser`.
- [ ] **Step 4: Implement.**
  - Create `TemplateParameters.Shared` and merge it in the WebPortal, WebAPI (`InfrastructureProjectsGenerator`) and ServerData generators.
  - Wrap every identity line and `using` in both `Program.cs` files in `{{#if (eq IncludeAuthentication "True")}}`.
  - Replace the `{{#if (eq DatabaseProvider "SqlServer")}}Migrate{{/if}}{{#unless …}}EnsureCreated{{/unless}}` pair with the same pair keyed on `UseShippedMigrations`.
  - In `TemplateBasedServerDataGenerator`, exclude `Services/*EmailSender.cs` when auth is off, and include `Migrations/` only when `UseShippedMigrations`.
  - WebPortal keeps `AddCascadingAuthenticationState` only under auth.
- [ ] **Step 5: Run the Step 3 command, then the whole suite.** Expected: the new tests PASS and the full suite stays green (`dotnet test tests/VanillaSlice.Tests`).
- [ ] **Step 6: Commit.** `fix(templates): auth-off projects compile; ship migrations only for the model they match`

---

### Task 2: .NET version profiles: add .NET 11, remove .NET 9

Spec §4.3 and §8.

**Files:**
- Create: `src/VanillaStudio/Models/DotNetVersionProfile.cs`
- Modify: `src/VanillaStudio/Models/ProjectConfiguration.cs:64-96, 109-116`, `src/VanillaStudio/Models/TemplateParameters.cs`, `src/VanillaStudio/Services/EnhancedProjectGenerationService.cs` (`GenerateProjectAsync` entry), `src/VanillaStudio/Components/Pages/ProjectWizard.razor:309-340`, `Templates/AppHost/ProjectName.AppHost.csproj`, every `Templates/**/*.csproj` with a hard-coded framework version, `Templates/ServerData/Migrations/*`, `Templates/*/.template.config/template.json` (net9 refs)
- Test: `tests/VanillaSlice.Tests/DotNetVersionProfileTests.cs`, `tests/VanillaSlice.Tests/GeneratedProjectSmokeTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public sealed record DotNetVersionProfile(
      DotNetVersion Version, string TargetFramework, string AspNetCoreVersion,
      string NpgsqlVersion, string MauiVersion, string CommunityToolkitMauiVersion,
      string AspireSdkVersion, string ResiliencePackageVersion,
      string ServiceDiscoveryVersion, string OpenTelemetryVersion,
      string AppleAuthVersion);
  public static class DotNetVersionProfiles {
      public static bool TryGet(DotNetVersion v, out DotNetVersionProfile profile);
      public static IReadOnlyList<DotNetVersionProfile> All { get; }
  }
  ```
- `enum DotNetVersion { Net10 = 2, Net11 = 3 }`. Display names are exactly ".NET 10 (LTS)" and ".NET 11 (STS)".
- `ProjectConfiguration` keeps its existing computed property **names** (`TargetFramework`, `AspNetCoreVersion`, `MauiTargetFrameworks`, `MauiWindowsTarget`, `AspireVersion`, `AspireProjectOpenTag`, `AspirePackageGroup`, …) so templates are untouched. Each delegates to the profile. `MauiTargetFrameworks` = `"{tfm}-android;{tfm}-ios;{tfm}-maccatalyst"`; `MauiWindowsTarget` = `"{tfm}-windows10.0.19041.0"`; `AspireProjectOpenTag` = `<Project Sdk="Aspire.AppHost.Sdk/{AspireSdkVersion}">`; `AspirePackageGroup` = `""`. Add `CommunityToolkitMauiVersion` and `AppleAuthVersion` to `TemplateParameters.Shared`.

- [ ] **Step 1: Write failing tests** in `DotNetVersionProfileTests`:
  - `Net10_profile_targets_net10` (`TargetFramework == "net10.0"`).
  - `Net11_profile_targets_net11` (`"net11.0"`; `MauiTargetFrameworks == "net11.0-android;net11.0-ios;net11.0-maccatalyst"`).
  - `Every_enum_value_has_a_profile`.
  - `Net9_request_is_rejected`. `GenerateProjectAsync` with `DotNetVersion = (DotNetVersion)1` returns `Success == false` and `Message` equal to the Global Constraints text.
  - `Default_version_is_Net10`.
- [ ] **Step 2: Extend the smoke theory.** Add a `DotNetVersion` dimension to `Generated_project_with_identity_builds`: {Net10, Net11} × {Bootstrap, TailwindCSS, FluentUI}. Change `Generated_project_without_identity_builds` to Net11.
- [ ] **Step 3: Run and confirm failure.** `dotnet test tests/VanillaSlice.Tests --filter "FullyQualifiedName~DotNetVersionProfileTests"`. Expected: FAIL to compile (`DotNetVersion.Net11` undefined).
- [ ] **Step 4: Resolve package versions.** For each package below, run `dotnet package search <id> --exact-match --format json` and pick the latest **stable** version whose major matches the TFM (or, for independently versioned packages, documents support for it). Record the chosen versions in the commit message.
  - Packages: `Microsoft.AspNetCore.Identity.EntityFrameworkCore`, `Npgsql.EntityFrameworkCore.PostgreSQL`, `Microsoft.Maui.Controls`, `CommunityToolkit.Maui`, `Aspire.AppHost.Sdk`, `Microsoft.Extensions.Http.Resilience`, `Microsoft.Extensions.ServiceDiscovery`, `OpenTelemetry.Extensions.Hosting`, `AspNet.Security.OAuth.Apple`.
  - Orientation values from 2026-12-10: Identity 11.0.1, MAUI 11.0.20, Resilience/ServiceDiscovery 11.1.0, Aspire SDK 17.0.1, Apple 11.0.0.
- [ ] **Step 5: Implement the profiles and fix hard-coded versions.**
  - Implement the profiles, the enum change and the computed-property delegation, and wire the `TryGet` guard at the top of `GenerateProjectAsync`.
  - Rework the wizard's two .NET cards using the existing LTS/STS label pattern.
  - Replace hard-coded versions: `Microsoft.AspNetCore.Components.Web 9.0.8` → `{{AspNetCoreVersion}}`; `CommunityToolkit.Maui 9.1.0` → `{{CommunityToolkitMauiVersion}}`.
  - Delete every Net9-only branch.
  - `grep -rnE "net9|Net9|9\.0\.[0-9]" src/VanillaStudio --include=*.cs --include=*.razor --include=*.csproj --include=*.json` must return no template, model or wizard hits (excluding `bin/`, `obj/` and `node_modules`).
- [ ] **Step 6: Regenerate the shipped migration.**
  1. Generate a project (Net10, SqlServer, auth on, sample data) to a temp folder.
  2. Delete its `Migrations/`.
  3. Run `dotnet ef migrations add InitialCreate -p <ServerData csproj> -s <WebAPI csproj>`.
  4. Copy the three files back over `Templates/ServerData/Migrations/`, re-tokenising the project name to `{{ProjectName}}`.

  Use Net10 so the snapshot is valid on both TFMs.
- [ ] **Step 7: Check MudBlazor 7.8.0, Radzen 5.2.12 and Fluent UI 4.12.1 on net11.** Run the auth-off Net11 theory. Bump a package only if its build fails, and stay within its current major. Fluent UI stays 4.x.
- [ ] **Step 8: Run the full suite.** `dotnet test tests/VanillaSlice.Tests`. Expected: all PASS.
- [ ] **Step 9: Commit.** `feat(studio): .NET 11 support via version profiles; remove .NET 9`

---

### Task 3: Secure-by-default sample controllers and API 401s on WebPortal

Spec §7, except SliceFactory (Task 4).

**Files:**
- Modify: `Templates/ServerDataServices/Controllers/Products/ProductFormController.cs`, `…/ProductListingController.cs`, `src/VanillaStudio/Services/PlatformProjectsGenerator.cs` (ServerDataServices params ← `TemplateParameters.Shared`), `Templates/WebPortal/Program.cs`, `Templates/ClientShared/Helpers/BaseHttpClient.cs` (`HttpCookieClient`)
- Test: `tests/VanillaSlice.Tests/SecureByDefaultTests.cs`

**Interfaces:**
- `HttpCookieClient`, on a 401 response, throws `UnauthorizedAccessException`: the same contract as `HttpTokenClient`. (Refines spec §7: `HttpCookieClient` has no `NavigationManager`, so the existing caller-side handling of `UnauthorizedAccessException` applies to both clients.)
- WebPortal API detection: `ctx.Request.Path.StartsWithSegments("/api")`. Both product controllers route under `api/`, and so do all SliceFactory controller templates.

- [ ] **Step 1: Write failing tests:**
  - `ProductForm_controller_requires_auth_when_auth_on`: content contains `[Authorize]` and `using Microsoft.AspNetCore.Authorization;`.
  - `ProductListing_controller_is_public_when_auth_on`: contains `[AllowAnonymous]`.
  - `Controllers_have_no_auth_attributes_when_auth_off`: neither attribute, no `Microsoft.AspNetCore.Authorization` using.
  - `WebPortal_returns_401_for_api_requests`: `Program.cs` contains `OnRedirectToLogin` and `StartsWithSegments("/api")`.
  - `Cookie_client_throws_unauthorized_on_401`: `BaseHttpClient.cs` contains `HttpStatusCode.Unauthorized` inside `HttpCookieClient`.
- [ ] **Step 2: Run and confirm failure.** `dotnet test tests/VanillaSlice.Tests --filter "FullyQualifiedName~SecureByDefaultTests"`. Expected: FAIL.
- [ ] **Step 3: Implement.**
  - Gate the attributes and usings with `{{#if (eq IncludeAuthentication "True")}}`.
  - In WebPortal `Program.cs`, under the auth gate, call `builder.Services.ConfigureApplicationCookie(o => { o.Events.OnRedirectToLogin = …; o.Events.OnRedirectToAccessDenied = …; })`. For `/api` paths set the status to 401 or 403 and return without redirecting; otherwise keep the default redirect.
  - In `HttpCookieClient`, add one private `EnsureAuthorized(HttpResponseMessage)` helper, called by all four methods.
- [ ] **Step 4: Run the suite.** `dotnet test tests/VanillaSlice.Tests`. Expected: PASS.
- [ ] **Step 5: Commit.** `feat(templates): protect generated controllers by default; 401 not 302 for API on WebPortal`

---

### Task 4: SliceFactory per-slice "Public" option

Spec §7 (SliceFactory). **Refinement:** the project's auth setting is baked into SliceFactory's templates at project generation, so SliceFactory needs no persisted `IncludeAuthentication`. Only `IsPublic` is per slice.

**Files:**
- Modify:
  - `src/VanillaStudio/Services/SliceFactoryProjectGenerator.cs:23-30` (merge `TemplateParameters.Shared`)
  - `Templates/SliceFactory/Templates/Controllers/{Form,Listing,Action}/*.cs`
  - `Templates/SliceFactory/Templates/Controllers/SelectList/{__ComponentPrefix__SelectListController.cs,…_Custom.cs,…_SelectOption.cs}`
  - `Templates/SliceFactory/Cli/SliceManifest.cs`
  - `Templates/SliceFactory/Cli/CliOptions.cs`
  - `Templates/SliceFactory/Cli/CliRunner.cs`
  - `Templates/SliceFactory/Services/TemplateEngineService.cs` (`CreateParameterDictionary`)
  - `Templates/SliceFactory/Services/FeatureManagementService.cs:327-362`
  - `Templates/SliceFactory/Components/Pages/Index.razor_` and `Index.razor.cs`
- Test: `tests/VanillaSlice.Tests/SecureByDefaultTests.cs`

**Interfaces:**
- `SliceDescriptor` gains `[JsonPropertyName("public")] public bool IsPublic { get; init; }`. The default is `false`, so existing manifests read as protected.
- `CreateParameterDictionary(..., bool isPublic = false)` adds `["authorizeAttribute"] = isPublic ? "[AllowAnonymous]" : "[Authorize]"`.
- The controller templates hold exactly this, above the class:
  ```
  {{#if (eq IncludeAuthentication "True")}}__authorizeAttribute__{{/if}}
  ```
  and `using Microsoft.AspNetCore.Authorization;` under the same gate.
- CLI flag: `--public` (sets `IsPublic` on every slice named in the same command).
- UI: one "Public (no sign-in required)" checkbox per slice row, next to its name input. **Only rendered when auth was on at generation**, wrapped in `{{#if (eq IncludeAuthentication "True")}}` in `Index.razor_`.

- [ ] **Step 1: Write failing tests** (generation of the SliceFactory template set):
  - `SliceFactory_controllers_carry_authorize_placeholder_when_auth_on`: all 6 controller template files contain `__authorizeAttribute__`.
  - `SliceFactory_controllers_have_no_placeholder_when_auth_off`.
  - `SliceFactory_cli_parses_public_flag`: `CliOptions.cs` content contains `"--public"`.
  - `SliceFactory_ui_hides_public_checkbox_when_auth_off`: `Index.razor_` output lacks `Public (no sign-in required)`.
- [ ] **Step 2: Run and confirm failure.** `dotnet test tests/VanillaSlice.Tests --filter "FullyQualifiedName~SliceFactory_"`. Expected: FAIL.
- [ ] **Step 3: Implement.** Make the interface changes above and thread `IsPublic` through every `CreateParameterDictionary` call in `FeatureManagementService` (Listing, Form, Action, SelectList).
- [ ] **Step 4: Prove it end to end.** Add `Generated_SliceFactory_emits_public_and_protected_controllers` to `RuntimeIdentityFlowTests` (Task 5 file; create the file here if Task 5 hasn't landed). Generate a Net11 project with auth on, build it, then run the generated SliceFactory CLI twice: `generate --form Widget --namespace Widgets` and `generate --listing Gadgets --public --namespace Gadgets`. Assert the Widget controller has `[Authorize]`, the Gadgets controller has `[AllowAnonymous]`, and the solution still builds.
- [ ] **Step 5: Run the suite.** `dotnet test tests/VanillaSlice.Tests`. Expected: PASS.
- [ ] **Step 6: Commit.** `feat(slicefactory): per-slice Public option; controllers protected by default`

---

### Task 5: Runtime sign-in flow test (email/password)

Spec §9.3, API and Web parts. This is the test Phase A lacked.

**Files:**
- Create: `tests/VanillaSlice.Tests/GeneratedAppHost.cs`, `tests/VanillaSlice.Tests/RuntimeIdentityFlowTests.cs`
- Modify: `tests/VanillaSlice.Tests/VanillaSlice.Tests.csproj` (only if a package is needed, e.g. `AngleSharp` for form parsing)

**Interfaces:**
- Produces:
  ```csharp
  public sealed class GeneratedAppHost : IAsyncDisposable {
      public static Task<GeneratedAppHost> StartAsync(string projectDir, string urls,
          IDictionary<string,string> env, CancellationToken ct);
      public Uri BaseAddress { get; }
      public string ContentRoot { get; }   // to find sent-emails/
  }
  ```
  - Runs `dotnet run --no-build --no-launch-profile` with `ASPNETCORE_URLS=http://127.0.0.1:{freePort}` and `ASPNETCORE_ENVIRONMENT=Development`. It merges `env` and polls `/health` until 200, with a 60 s timeout.
  - The process tree is killed on dispose.
  - stdout/stderr are captured and attached to the assertion message on failure.
- Both hosts receive `ConnectionStrings__DefaultConnection=Data Source={tempDir}/app.db`, so the run is isolated and both hosts share one database.
- `[Trait("Category","Runtime")]`, plus `[Theory]` over `DotNetVersion.Net10` and `Net11`, with SQLite, Bootstrap and Auto. If `VANILLASLICE_TEST_SQLSERVER` is set, add a SqlServer case that uses it as the connection string.

- [ ] **Step 1: Write `Api_email_password_flow`:**
  1. `POST /identity/register` returns 200.
  2. Exactly one file appears in `sent-emails/`. Extract the confirm URL, GET it (rewriting the host to the WebAPI base), and expect 200.
  3. `POST /identity/login` returns `accessToken` and `refreshToken`.
  4. `POST /api/ProductForm` with the bearer token returns not 401 (the sample controller may 400 on an empty body; assert `!= 401`). Without a token: 401.
  5. `POST /identity/refresh` returns a new access token different from the first.
  6. `GET /api/ProductListing/GetPaginatedItemsAsync` with no token returns 200.
- [ ] **Step 2: Write `Web_cookie_flow`.** Use an `HttpClient` with a `CookieContainer` and auto-redirect off.
  1. GET `/Account/Register`. Parse `__RequestVerificationToken` and the `_handler` form name, then POST the register form.
  2. Confirm via `sent-emails/`.
  3. POST login the same way.
  4. GET `/Account/Manage` returns 200.
  5. An anonymous client GETting `/api/ProductForm/{guid}` gets **401** (not 302).
  6. POST `/Account/Logout` (with antiforgery). GET `/Account/Manage` now returns 302 to `/Account/Login`.
- [ ] **Step 3: Run and check the result.** `dotnet test tests/VanillaSlice.Tests --filter "Category=Runtime"`. Expected: PASS if Tasks 1–3 are correct. If the test fails, fix the **template**, not the test, unless the test misreads the documented Identity API shape.
- [ ] **Step 4: Bearer-logout note.** Add a one-line comment above the API test: bearer logout is client-side token disposal; access tokens stay valid until expiry (spec §9.3). No assertion is made about post-logout 401 on bearer.
- [ ] **Step 5: Commit.** `test(identity): runtime register→confirm→login→authorize→refresh flow for API and web`

---

### Task 6: Social providers: wizard, registration, linking policy, web flow

Spec §5.1, §5.2, §5.3, §5.5, §5.7.

**Files:**
- Modify: `src/VanillaStudio/Models/ProjectConfiguration.cs` (add `ExternalProviders`), `src/VanillaStudio/Models/TemplateParameters.cs`, `src/VanillaStudio/Components/Pages/ProjectWizard.razor` (auth section ~line 451), `Templates/WebPortal/Program.cs`, `Templates/WebAPI/Program.cs`, `Templates/WebPortal/ProjectName.WebPortal.csproj`, `Templates/WebAPI/ProjectName.WebAPI.csproj`, `Templates/ServerDataServices/ProjectName.Server.DataServices.csproj`, `Templates/WebPortal/appsettings.Development.json`, `Templates/WebAPI/appsettings.Development.json`, `Templates/WebPortal/Components/Account/Pages/ExternalLogin.razor_`, `src/VanillaStudio/Services/PlatformProjectsGenerator.cs` (include rule for the linker)
- Create: `Templates/ServerDataServices/Identity/ExternalAccountLinker.cs`, `Templates/WebPortal/Components/Account/SCAFFOLD-PATCHES.md`
- Test: `tests/VanillaSlice.Tests/ExternalLoginGenerationTests.cs`

**Interfaces:**
- `[Flags] public enum ExternalProviders { None = 0, Google = 1, Microsoft = 2, Apple = 4 }`; property `ExternalProviders ExternalProviders { get; set; } = ExternalProviders.None;`.
- `ProjectConfiguration.EffectiveExternalProviders` (computed) adds `Apple` when `(Google|Microsoft) != 0 && (IncludeHybridMaui || IncludeMauiNative)`. Templates read only the effective value.
- `TemplateParameters.Shared` adds `IncludeGoogle`, `IncludeMicrosoft`, `IncludeApple` and `IncludeExternalLogin` (any provider and auth on), all "True"/"False".
- Linker (namespace `{{ProjectName}}.Server.DataServices.Identity`, generated only when `IncludeExternalLogin`):
  ```csharp
  public abstract record ExternalLinkResult {
      public sealed record SignedIn(ApplicationUser User) : ExternalLinkResult;
      public sealed record Conflict(string Email, string ProviderDisplayName) : ExternalLinkResult;
      public sealed record NeedsEmail(ExternalLoginInfo Info) : ExternalLinkResult;
  }
  public sealed class ExternalAccountLinker(UserManager<ApplicationUser> users, ILogger<ExternalAccountLinker> log) {
      public Task<ExternalLinkResult> ResolveAsync(ExternalLoginInfo info, ExternalLinkMode mode);
  }
  public enum ExternalLinkMode { Web, Mobile }
  public interface IExternalVerificationOverride { bool? IsVerified(ExternalLoginInfo info); }
  public static class ExternalEmailVerification {
      public static bool IsVerified(ExternalLoginInfo info, IEnumerable<IExternalVerificationOverride> overrides);
  }
  ```
  - `IsVerified` first asks each override; the first non-null answer wins. No overrides are registered in generated code; the test harness (Task 7) registers one.
  - Otherwise it returns true only for `info.LoginProvider` in {"Google", "Apple"} **and** a claim `email_verified` equal to `"true"` (case-insensitive). "Microsoft" always returns false.
  - The linker takes `IEnumerable<IExternalVerificationOverride>` in its constructor.
  - Rules 1–5 of spec §5.5. In Mobile mode, rule 4 creates the user (placeholder email `{providerKey}@{provider}.invalid` when no email is present) with `EmailConfirmed=false` and returns `SignedIn`.
- Provider registration (both hosts, under `{{#if (eq IncludeGoogle "True")}}` etc.) is conditional on `builder.Configuration["Authentication:Google:ClientId"] is { Length: > 0 }`:
  - Google: `ClientId`, `ClientSecret`, plus `o.ClaimActions.MapJsonKey("email_verified", "verified_email")`. Verify the JSON key against the current Google userinfo response; use `email_verified` if the handler calls the OIDC userinfo endpoint.
  - Microsoft: `ClientId`, `ClientSecret`.
  - Apple: `ClientId`, `TeamId`, `KeyId`, `PrivateKeyPath`, loaded via the library's documented key loader. Confirm in the `AspNet.Security.OAuth.Apple` README that `email_verified` is mapped; add the claim action if it isn't.
  - The external cookie is `SameSite=None; Secure` when Apple is included (`ConfigureExternalCookie`).
  - `appsettings.Development.json` ships an `"Authentication": { "Google": { "ClientId": "", "ClientSecret": "" }, … }` block for selected providers only, with a `"//"` key pointing to `dotnet user-secrets`.

- [ ] **Step 1: Write failing tests:**
  - `Apple_is_forced_when_social_and_ios_host`: config has Google plus HybridMaui; `EffectiveExternalProviders.HasFlag(Apple)`.
  - `Apple_not_forced_without_maui`.
  - `Only_selected_providers_are_registered`: with Google only, WebAPI and WebPortal `Program.cs` contain `AddGoogle` and not `AddMicrosoftAccount` or `AddApple`.
  - `Providers_register_only_when_configured`: `Program.cs` contains `Authentication:Google:ClientId`.
  - `Linker_generated_only_with_external_login`.
  - `Web_external_login_delegates_to_linker`: `ExternalLogin.razor_` output contains `ExternalAccountLinker` and the exact conflict copy from Global Constraints.
  - `Scaffold_patch_register_lists_ExternalLogin`.
  - `Wizard_shows_provider_checkboxes`. Assert on `ProjectWizard.razor` source: it contains `ExternalProviders.Google`, `ExternalProviders.Microsoft` and `ExternalProviders.Apple`.
- [ ] **Step 2: Add a build case.** Net11 × {Bootstrap, Tailwind, FluentUI} with all three providers is already covered once Task 2's theory sets `ExternalProviders = Google|Microsoft|Apple`. Make that change now.
- [ ] **Step 3: Run and confirm failure.** `dotnet test tests/VanillaSlice.Tests --filter "FullyQualifiedName~ExternalLoginGenerationTests"`. Expected: FAIL.
- [ ] **Step 4: Implement** per the Interfaces.
  - `ExternalLogin.razor_`: replace the "link or create" branch with a call to `ExternalAccountLinker.ResolveAsync(info, ExternalLinkMode.Web)`, then:
    - `SignedIn`: `SignInManager.SignInAsync` and redirect.
    - `Conflict`: render the conflict message.
    - `NeedsEmail`: show the scaffold's existing email form.
  - Keep every other line of the scaffold page.
  - Record the patch in `SCAFFOLD-PATCHES.md` (file, reason, summary).
  - Wizard: three checkboxes inside the auth section, and an inline note under Apple when it's force-selected: "Required by App Store Review Guideline 4.8 when another social sign-in is offered in an iOS app."
- [ ] **Step 5: Add a runtime check.** In `RuntimeIdentityFlowTests`, add `App_starts_with_providers_selected_but_unconfigured`: generate with all providers, start both hosts with empty `Authentication:*`, assert `/health` returns 200 and `/Account/Login` HTML contains no `Google` button.
- [ ] **Step 6: Run the suite.** `dotnet test tests/VanillaSlice.Tests`. Expected: PASS.
- [ ] **Step 7: Commit.** `feat(identity): Google/Microsoft/Apple sign-in on web with shared verified-email linking policy`

---

### Task 7: Mobile external sign-in endpoints (WebAPI)

Spec §5.4, plus Review Focus 1, 2 and 4.

**Files:**
- Create: `Templates/WebAPI/Identity/IdentityExternalEndpoints.cs`, `Templates/WebAPI/Identity/ExternalLoginCodeStore.cs`, `tests/VanillaSlice.Tests/Fakes/FakeExternalAuthStartup.cs.txt`
- Modify: `Templates/WebAPI/Program.cs`, `src/VanillaStudio/Services/InfrastructureProjectsGenerator.cs` (include `Identity/**` only when `IncludeExternalLogin`), `tests/VanillaSlice.Tests/RuntimeIdentityFlowTests.cs`

**Interfaces:**
- `public static IEndpointRouteBuilder MapExternalIdentityEndpoints(this IEndpointRouteBuilder identityGroup, string allowedRedirectUri)`. It's called as `app.MapGroup("/identity").MapExternalIdentityEndpoints(builder.Configuration["Authentication:MobileRedirectUri"] ?? "{{CallbackScheme}}://auth")`.
  - `TemplateParameters.Shared` adds `CallbackScheme`: the project name lowercased, with chars outside `[a-z0-9]` removed, plus `.auth`.
  - The routes: `GET external/{provider}`, `GET external/callback`, `POST external/exchange`.
- `public sealed class ExternalLoginCodeStore(IDistributedCache cache)`:
  - `Task<string> IssueAsync(string userId, string codeChallenge)`: 32 random bytes, base64url, 60 s absolute expiry.
  - `Task<(string UserId, string CodeChallenge)?> RedeemAsync(string code)`.
  - Redemption must be single-use under concurrency. Hold a static `SemaphoreSlim` keyed per process around get+remove. Document that multi-instance deployments need a distributed cache with atomic get-and-delete.
- Exchange body: `record ExchangeRequest(string Code, string CodeVerifier)`. Success signs in with `IdentityConstants.BearerScheme` via `SignInManager` (set `AuthenticationScheme = IdentityConstants.BearerScheme`, then `SignInAsync(user, isPersistent:false)`), so the body is the standard `AccessTokenResponse`.
- PKCE: `Base64Url(SHA256(ASCII(code_verifier))) == code_challenge`, compared with `CryptographicOperations.FixedTimeEquals`.
- Errors: every failure returns `Results.BadRequest()` with an empty body and is logged at Warning with a reason code (`unknown_provider`, `bad_redirect`, `no_external_info`, `code_invalid`, `pkce_mismatch`). Account conflict redirects to `{redirect}?error=account_exists`.
- Fake scheme for tests: `FakeExternalAuthStartup.cs.txt` is copied by the test into the generated WebAPI project as `FakeExternalAuthStartup.cs` before building. It's an `IHostingStartup` that registers scheme `"Fake"`. Its handler's challenge signs into `IdentityConstants.ExternalScheme` with `NameIdentifier`, `email` and `email_verified` taken from `properties.Items` (set by the test via query: `?fake_email=…&fake_verified=true`), sets `LoginProvider="Fake"`, then redirects to `properties.RedirectUri`. Activated with `ASPNETCORE_HOSTINGSTARTUPASSEMBLIES={ProjectName}.WebAPI`. The startup class also registers an `IExternalVerificationOverride` (Task 6). For `LoginProvider == "Fake"` it returns `email_verified == "true"`; for anything else it returns `null`. **Refines spec §9.3:** no `appsettings.Testing.json`, and no test hooks or `Fake` literal in generated code.

- [ ] **Step 1: Write failing runtime tests** (Net11, SQLite; WebAPI only, with the fake startup injected):
  - `External_exchange_happy_path`: start → follow redirects manually to `{scheme}://auth?code=X` (capture the `Location` header) → exchange with the right verifier returns `accessToken`; then `GET /identity/manage/info` with it returns the fake email.
  - `External_code_is_single_use`: second exchange returns 400.
  - `External_code_concurrent_redeem_single_winner`: 10 parallel exchanges, exactly one 200.
  - `External_wrong_verifier_rejected`: 400.
  - `External_redirect_must_match_exactly`: for each of `{scheme}://auth.evil`, `{scheme}://auth/x`, `{SCHEME-UPPER}://auth` and `https://evil.example/auth`, the start endpoint returns 400.
  - `External_unknown_provider_rejected`: `GET /identity/external/Nope` returns 400.
  - `External_unverified_email_collision_redirects_account_exists`: register and confirm `a@x.test` with a password, then start with `fake_email=a@x.test&fake_verified=false`. The callback `Location` ends with `?error=account_exists`.
  - `External_verified_email_links_existing_account`: same setup with `fake_verified=true`. Exchange succeeds and `manage/info` returns `a@x.test`.
  - `No_token_in_any_redirect`: across the happy path, no `Location` header contains `accessToken`, `refreshToken` or `access_token`.
- [ ] **Step 2: Run and confirm failure.** `dotnet test tests/VanillaSlice.Tests --filter "FullyQualifiedName~External_"`. Expected: FAIL (404 on `/identity/external/...`).
- [ ] **Step 3: Implement** per the Interfaces. Register `AddDistributedMemoryCache()` and `ExternalLoginCodeStore` under the `IncludeExternalLogin` gate.
- [ ] **Step 4: Run the suite.** `dotnet test tests/VanillaSlice.Tests`. Expected: PASS.
- [ ] **Step 5: Commit.** `feat(identity): mobile external sign-in via one-time code + PKCE exchange`

---

### Task 8: MAUI social sign-in clients

Spec §5.6, plus Review Focus 3.

**Files:**
- Create:
  - `Templates/ClientShared/Identity/IExternalBrowserAuthenticator.cs`
  - `Templates/ClientShared/Identity/ExternalLoginClient.cs`
  - `Templates/HybridApp/Services/MauiExternalBrowserAuthenticator.cs`, `Templates/MauiNativeApp/Services/MauiExternalBrowserAuthenticator.cs`
  - `Templates/HybridApp/Services/ApiEndpoints.cs`, `Templates/MauiNativeApp/Services/ApiEndpoints.cs`
  - `Templates/HybridApp/Platforms/Android/WebAuthenticatorCallbackActivity.cs`, `Templates/MauiNativeApp/Platforms/Android/WebAuthenticatorCallbackActivity.cs`
  - `Templates/HybridApp/Components/Pages/Account/ExternalLoginButtons.razor_`
  - `tests/VanillaSlice.Tests/MauiBuildTests.cs`
- Modify:
  - `Templates/ClientShared/Identity/IdentityClient.cs`, `Templates/ClientShared/Identity/MauiAuthenticationStateProvider.cs`
  - `Templates/HybridApp/MauiProgram.cs`, `Templates/MauiNativeApp/MauiProgram.cs`
  - `Templates/{HybridApp,MauiNativeApp}/Platforms/{iOS,MacCatalyst}/Info.plist`
  - `Templates/HybridApp/Components/Pages/Account/Login.razor_` (each UIFramework branch)
  - `Templates/MauiNativeApp/Features/Account/LoginPage.xaml`, `LoginPage.xaml.cs`
  - `src/VanillaStudio/Services/{HybridAppProjectsGenerator,MauiNativeAppProjectsGenerator,PlatformProjectsGenerator}.cs` (merge `TemplateParameters.Shared`)
  - Generated project README template (the one `EnhancedProjectGenerationService` emits; add a "Social sign-in on the Android emulator" section)
- Test: `tests/VanillaSlice.Tests/ExternalLoginGenerationTests.cs`, `tests/VanillaSlice.Tests/MauiBuildTests.cs`

**Interfaces:**
- `public interface IExternalBrowserAuthenticator { Task<Uri?> AuthenticateAsync(Uri start, Uri callback, CancellationToken ct = default); }`. It returns `null` when the user cancels.
- `public sealed class ExternalLoginClient(IExternalBrowserAuthenticator browser, IdentityClient identity, Uri apiBase, string callbackScheme)`:
  - `public Task<IdentityResultDto> SignInAsync(string provider, CancellationToken ct = default)`.
  - Generates a 32-byte verifier and an S256 challenge, then builds `{apiBase}/identity/external/{provider}?redirect_uri={scheme}://auth&code_challenge={c}`.
  - A `null` result → `new IdentityResultDto(false, null)`.
  - A callback with `error=account_exists` → `IdentityResultDto(false, <conflict copy>)`.
  - Otherwise it calls `identity.ExchangeExternalCodeAsync(code, verifier)`.
  - A 400 from the start (detected as the browser returning the error page) cannot be observed. So `SignInAsync` first sends `HEAD {start}`; a 400 → `IdentityResultDto(false, "This sign-in option isn't configured on the server.")`. Include a test for this.
- `IdentityClient.ExchangeExternalCodeAsync(string code, string codeVerifier) : Task<IdentityResultDto>`. It saves tokens like `LoginAsync`.
- `MauiAuthenticationStateProvider.LogInWithProviderAsync(string provider) : Task<IdentityResultDto>`. It notifies state change on success.
- `ApiEndpoints` (per MAUI app): `public static Uri BaseAddress`, `#if ANDROID` `https://10.0.2.2:7202` else `https://localhost:7202`. It replaces the four hard-coded `new Uri(...)` in each `MauiProgram.cs`. **Refines spec §5.6:** a single constant, because MAUI apps don't load `appsettings.Development.json` without extra embedding.
- `ExternalLoginButtons.razor_`: parameter `ButtonClass` (string). The provider list is built from gated lines (`{{#if (eq IncludeGoogle "True")}}"Google",{{/if}}` …). It renders nothing when the list is empty or `DeviceInfo.Platform == DevicePlatform.WinUI`. It's placed once in each UIFramework branch of `Login.razor_`, with that framework's secondary-button class.
- Native `LoginPage.xaml`: a `VerticalStackLayout x:Name="ExternalProviders"` that is populated in code-behind from the same gated list, hidden on WinUI.
- Android activity: `[Activity(NoHistory = true, LaunchMode = LaunchMode.SingleTop, Exported = true)]` with `[IntentFilter(new[] { Intent.ActionView }, Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable }, DataScheme = "{{CallbackScheme}}")]`. Generated only when `IncludeExternalLogin` (generator include rule).
- `Info.plist`: a `CFBundleURLTypes` entry with scheme `{{CallbackScheme}}` under `{{#if (eq IncludeExternalLogin "True")}}`.

- [ ] **Step 1: Write failing tests:**
  - `ExternalLoginClient_returns_failed_without_error_when_user_cancels`. Compile the generated `ExternalLoginClient.cs` and `IdentityClient.cs` into the test via the existing Razor-class-library compile approach in `AccountPageCompileTests`, **or** assert on source. Prefer compiling: create a throwaway net10 class library from the generated ClientShared/Identity files and a test console. If compiling proves impractical, assert the source contains the `null` → `IdentityResultDto(false, null)` mapping, and record that choice in the commit message.
  - `Callback_scheme_is_lowercase_alnum_plus_auth`: `"Acme.Shop"` → `"acmeshop.auth"`.
  - `Android_callback_activity_only_with_external_login`.
  - `Info_plist_has_url_scheme_with_external_login` (iOS and MacCatalyst, both apps).
  - `Login_page_has_external_buttons_in_every_framework_branch`: generated `Login.razor_` contains `<ExternalLoginButtons` once per framework variant.
  - `Buttons_hidden_on_windows`: `ExternalLoginButtons` output contains `DevicePlatform.WinUI`.
  - `MauiProgram_uses_ApiEndpoints`: there is no `new Uri("https://` in either `MauiProgram.cs`.
- [ ] **Step 2: Write `MauiBuildTests`** (`[Trait("Category","Maui")]`). Generate Net11, Bootstrap, auth on, all providers, HybridMaui and MauiNative, no web. Then run `dotnet build -f net11.0-android` and `-f net11.0-windows10.0.19041.0` on both apps. Skip, don't fail, when `dotnet workload list` lacks `android` / `maui-windows`, with the reason in the skip message.
- [ ] **Step 3: Run and confirm failure.** `dotnet test tests/VanillaSlice.Tests --filter "FullyQualifiedName~ExternalLoginGenerationTests|Category=Maui"`. Expected: FAIL.
- [ ] **Step 4: Implement** per the Interfaces, and write the generated-README section (`adb reverse tcp:7202 tcp:7202`, set `ApiEndpoints.BaseAddress` to `https://localhost:7202`, register `https://localhost:7202/signin-google`, dev tunnel fallback).
- [ ] **Step 5: Run the suite.** `dotnet test tests/VanillaSlice.Tests`, then `dotnet test --filter Category=Maui`. Expected: PASS (the Maui job runs on this machine: android and maui-windows workloads are installed).
- [ ] **Step 6: Commit.** `feat(maui): social sign-in via system browser on Android/iOS/macOS; hidden on Windows`

---

### Task 9: Account page layout and per-framework styling

Spec §6.

**Files:**
- Create: `Templates/WebPortal/Components/Account/Shared/AccountLayout.razor_`, `Templates/WebPortal/wwwroot/css/account.css` (framework-gated content)
- Modify: `Templates/WebPortal/Components/Account/Pages/_Imports.razor_`, `Templates/WebPortal/Components/Account/Shared/ManageLayout.razor_`, `Templates/WebPortal/Components/App.razor_` (stylesheet link under the auth gate), `Templates/WebPortal/Components/Account/SCAFFOLD-PATCHES.md`, Tailwind input/content config used by WebPortal (add `account.css` to the content globs so `@apply` classes are emitted)
- Test: `tests/VanillaSlice.Tests/ExternalLoginGenerationTests.cs` (styling assertions), PR screenshots

**Interfaces:**
- `AccountLayout`: `@inherits LayoutComponentBase`, `@layout {{ProjectName}}.WebPortal.Client.Layout.MainLayout`, body `<div class="account-pages">@Body</div>`.
- `ManageLayout`: `@layout AccountLayout` (replacing the direct MainLayout reference).
- `account.css`: every selector is prefixed `.account-pages`. Content per framework:
  - Bootstrap: an empty file with a comment.
  - Tailwind: `@apply` rules.
  - FluentUI: plain CSS on `--neutral-*`, `--accent-*` and `--control-corner-radius` variables.
  - MudBlazor/Radzen: neutral plain CSS.
- The class inventory is produced in Step 1 and pasted into the commit message.

- [ ] **Step 1: Inventory the classes.** `grep -rhoE 'class="[^"]+"' Templates/WebPortal/Components/Account | tr ' ' '\n' | sort -u`. Record the list.
- [ ] **Step 2: Write failing tests:**
  - `Account_pages_use_AccountLayout`.
  - `ManageLayout_nests_in_AccountLayout`.
  - `Account_css_rules_are_scoped`: every non-comment rule line in the generated `account.css` for Tailwind, Fluent, Mud and Radzen starts with `.account-pages`.
  - `Account_css_covers_inventory`: each class from Step 1 appears in the Tailwind and Fluent files. Store the inventory as a `string[]` in the test.
- [ ] **Step 3: Run and confirm failure.** `dotnet test tests/VanillaSlice.Tests --filter "FullyQualifiedName~Account_"`. Expected: FAIL.
- [ ] **Step 4: Implement**, and append both scaffold patches to `SCAFFOLD-PATCHES.md`.
- [ ] **Step 5: Run the suite.** `dotnet test tests/VanillaSlice.Tests`. Expected: PASS, including the build matrix.
- [ ] **Step 6: Take screenshots.** Generate Net11 projects for Bootstrap, Tailwind and Fluent, run WebPortal, and capture `/Account/Login`, `/Account/Register` and `/Account/Manage` (signed in) with Playwright. Save them under `docs/superpowers/screenshots/identity-a2/` and reference them from the PR.
- [ ] **Step 7: Commit.** `feat(templates): account pages styled per UI framework via scoped stylesheet`

---

### Task 10: README, device check, close-out

Spec §9.4 and §9.5.

**Files:**
- Modify: `README.md`, `docs/superpowers/specs/2026-12-10-identity-a2-social-login-net11-design.md` (set Status to "Implemented", list the refinements made in Tasks 3, 4, 7 and 8)
- Create: `docs/superpowers/verification/2026-12-identity-a2-device-check.md`, `docs/superpowers/notes/identity-a2-module-manifest-notes.md`

- [ ] **Step 0: Record refinements in the spec.** Under a "Refinements during implementation" heading:
  - .NET 9 rejection lives in `GenerateProjectAsync`, not `ProjectValidationService`, which validates output files rather than requests.
  - `HttpCookieClient` throws `UnauthorizedAccessException` instead of navigating.
  - SliceFactory bakes the auth setting in at generation; no persisted flag.
  - The fake provider is injected via `IHostingStartup`, not `appsettings.Testing.json`.
  - MAUI uses an `ApiEndpoints` constant, not `appsettings`.
- [ ] **Step 1: Update the README matrix.**
  - Separate **build-verified** from **runtime-verified**.
  - Authentication: email/password runtime-verified on web and API (SQLite; SQL Server when the env var is set); social sign-in build-verified, runtime-verified with a fake provider, device-verified per Step 2.
  - Prerequisites: ".NET 10 SDK or .NET 11 SDK".
  - Note that Windows MAUI has no social sign-in, and that ServerOnly/StaticSSR render modes don't currently build (follow-up).
- [ ] **Step 2: Do the device check** and record the results in the verification file:
  - HybridApp on Windows: email register → confirm (link from `sent-emails/`) → login → logout; provider buttons absent.
  - HybridApp on an Android emulator: email login; Google login via the `adb reverse` path, using the owner's Google dev client in user-secrets. **If no Google client is available, record "Google on-device: not run, no credentials"; don't mark it verified.**
  - iOS: "not run, no Mac".
- [ ] **Step 3: Run the full suite.** `dotnet test tests/VanillaSlice.Tests` (with `--filter Category=Maui` included where the workloads are present). Paste the summary line into the verification file.
- [ ] **Step 4: Write the module-manifest notes (spec §11).** Walk `git diff main...HEAD --stat` and the plan's tasks, and record per target project:
  - files added and their gating parameter
  - DI registrations and their ordering constraints
  - pipeline insertions and their positions
  - wizard options and what they gate
  - per-platform manifest edits (Android activity, `Info.plist`)
  - scaffold patches

  Mark social providers as "optional sub-features of the identity module".
- [ ] **Step 5: Commit.** `docs: identity A.2 verification, module-manifest notes, truthful README matrix`
