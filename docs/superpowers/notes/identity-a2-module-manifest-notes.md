# Identity A.2: module-manifest notes (Phase B feed)

Derived from `git diff main...HEAD --stat` on `feat/identity-a2-net11` and the generated templates. Spec reference: §11.

Shape to note for the manifest design: **social providers (Google, Microsoft, Apple) are optional sub-features of the identity module.** They are gated by their own parameters and depend on `IncludeAuthentication`. They are not a module of their own.

## Wizard options and what they gate

| Option | Template parameter(s) | Gates |
|---|---|---|
| .NET version (Net10 default, Net11) | `DotNetVersionProfile` values (TFM, package versions) | Every pinned package version and TFM in all generated projects |
| Include authentication | `IncludeAuthentication` | Identity, `Components/Account/**`, `ApplicationUser`, email senders (`EmailProvider` resolves to "None" when off), `[Authorize]` on controllers, SliceFactory auth |
| External providers (flags) | `IncludeGoogle`, `IncludeMicrosoft`, `IncludeApple`; derived `IncludeExternalLogin` = any provider | All social files and code below. Only meaningful when auth is on |
| Shipped SQL Server migration | `UseShippedMigrations` (SqlServer + auth + sample data) | `ServerData/Migrations/*`; otherwise `EnsureCreated` |
| Per-slice Public (SliceFactory) | manifest `public`, CLI `--public`, UI checkbox (shown only when auth is on) | `[AllowAnonymous]` instead of `[Authorize]` on that slice's controllers. The auth setting itself is baked in at generation (no persisted flag) |

## Per target project

### WebPortal (`Templates/WebPortal`)
- Files added:
  - `Components/Account/Shared/AccountLayout.razor_` (auth on; per-framework styling scope)
  - `wwwroot/css/account.css` (auth on; imported from `Styles/app.css`; Tailwind and Fluent rules, neutral fallback for MudBlazor/Radzen)
- Files modified: `Components/Account/Pages/ExternalLogin.razor_` (patch inside `IncludeExternalLogin` blocks); `Components/Account/Pages/_Imports.razor_`; `Components/Account/Shared/ManageLayout.razor_`; `Components/App.razor_` (stylesheet link); `ProjectName.WebPortal.csproj` (provider packages by flag; Apple package pinned per profile); `appsettings.Development.json` (empty `Authentication:*` placeholders).
- DI registrations (`Program.cs`, inside `IncludeExternalLogin`):
  - `builder.Services.AddAuthentication()` for the provider builder, after the Identity `AddAuthentication(options => ...)` block (which sets `DefaultSignInScheme = IdentityConstants.ExternalScheme`).
  - `AddScoped<ExternalAccountLinker>()` (shared code in `Server.DataServices/Identity/ExternalAccountLinker.cs`).
  - Each provider (`AddGoogle` / `AddMicrosoftAccount` / `AddApple`) is registered only when its keys exist in configuration, so a keyless project still starts. Every provider sets `SignInScheme = IdentityConstants.ExternalScheme` and `Events.OnRemoteFailure`.
  - `ConfigureExternalCookie` after the providers.
- Pipeline: no new middleware. Existing order stays `UseHttpsRedirection`, `UseAuthentication`, `UseAuthorization`, `UseAntiforgery`; provider callbacks are served by the authentication handlers. `MapAdditionalIdentityEndpoints()` then `MapControllers()` are unchanged.
- API detection for 401/403: path prefix `/api` only; the portal answers 401 for protected API paths rather than redirecting to login.

### WebAPI (`Templates/WebAPI`)
- Files added (gate `IncludeExternalLogin`): `Identity/ExternalLoginCodeStore.cs` (single-use, per-process code store), `Identity/IdentityExternalEndpoints.cs` (`MapExternalIdentityEndpoints`).
- Files modified: `Program.cs`, `ProjectName.WebAPI.csproj` (provider packages by flag), `appsettings.Development.json`.
- DI: same provider block and `ExternalAccountLinker` as WebPortal. The mobile redirect URI comes from `Authentication:MobileRedirectUri` or the generated `{scheme}://auth` default and must be computed before provider registration.
- Pipeline: `app.MapGroup("/identity").MapIdentityApi<ApplicationUser>()` first, then `app.MapGroup("/identity").MapExternalIdentityEndpoints(mobileRedirectUri)`, then `MapControllers()`.
- Mobile endpoints: start (provider challenge, PKCE challenge in), callback (issues one-time code), exchange (camelCase `{ code, codeVerifier }` for tokens). Error codes on the redirect: `sign_in_failed`, `account_exists`, `sign_in_not_allowed`.
- Known gap: no `appsettings.json` and no `UserSecretsId`; the generated README tells the user to run `dotnet user-secrets init`.

### Server.DataServices
- File added (gate `IncludeExternalLogin`): `Identity/ExternalAccountLinker.cs` (policy R1-R15 incl. R10 reclaim, R12, R13/R13a), plus csproj additions.
- `DevEmailSender` is omitted when auth is off.
- Shipped migration regenerated for the Net10 profile (only with `UseShippedMigrations`).
- Controllers (WebAPI-hosted): `[Authorize]` by default, `[AllowAnonymous]` for Public slices, in both the shipped sample controllers and the SliceFactory controller templates (Action, Form, Listing, SelectList and its two variants).

### ClientShared
- Files added (gate `IncludeExternalLogin` for the MAUI hosts): `Identity/ExternalLoginClient.cs`, `Identity/ExternalLoginMessages.cs`, `Identity/IExternalBrowserAuthenticator.cs`.
- Modified: `IdentityClient`, `MauiAuthenticationStateProvider`, `Helpers/BaseHttpClient` (cookie client: 401 throws `UnauthorizedAccessException`, as `HttpTokenClient` does).
- Framework: `NavigationManagerExtensions.NavigateToLogin()`; FormBase/ListingBase catch `UnauthorizedAccessException` and navigate to `Account/Login?ReturnUrl=...`.

### MAUI HybridApp and MauiNativeApp
- Files added (gate `IncludeExternalLogin`): `Services/ApiEndpoints.cs` (constant, not appsettings; `10.0.2.2:7202` on Android, `localhost:7202` elsewhere), `Services/MauiExternalBrowserAuthenticator.cs`, `Platforms/Android/WebAuthenticatorCallbackActivity.cs`. HybridApp also gets `Components/Pages/Account/ExternalLoginButtons.razor_` and a `Login.razor_` edit; MauiNativeApp gets `LoginPage.xaml(.cs)` buttons.
- DI ordering in `MauiProgram.cs`: `IExternalBrowserAuthenticator` singleton before the scoped `ExternalLoginClient`, which takes the authenticator and the `ApiEndpoints` base address.
- Per-platform manifest edits:
  - Android: `WebAuthenticatorCallbackActivity` with `[Activity(NoHistory = true, LaunchMode = SingleTop, Exported = true)]` and an `[IntentFilter]` for `{CallbackScheme}` (Action View; Default + Browsable).
  - iOS and Mac Catalyst `Info.plist`: `CFBundleURLTypes` entry for the callback scheme. Not built or device-checked (no Mac).
  - Windows (`appxmanifest`): no edit. Windows has no social sign-in (WebAuthenticator unsupported unpackaged), so provider buttons are absent there.
- csproj: Compatibility package reference removed; per-profile MAUI and CommunityToolkit.Maui versions. On Windows the UI renders no provider buttons (`ExternalLoginButtons` and the Native login page hide them).

### SliceFactory (`Templates/SliceFactory`)
- Modified: `Cli/CliOptions` and `Cli/SliceManifest` (`--public`, `public`), `Cli/ManifestService`, `Services/FeatureManagementService`, `Services/TemplateEngineService`, `Components/Pages/Index.razor(.cs)` (checkbox).
- Gate: auth baked in at generation; `IsPublic` per slice.

### VanillaStudio generator (not a generated project)
- New: `Models/DotNetVersionProfile.cs`, `Services/GeneratedReadme.cs` (generated README section for emulator setup and keys). Modified: `ProjectConfiguration`, `TemplateParameters` (flags above), `EnhancedProjectGenerationService` (.NET 9 rejected in `GenerateProjectAsync`), the per-project generators, `ProjectWizard.razor` (two version cards, provider toggles).

## Scaffold patches
Registered in `Templates/WebPortal/Components/Account/SCAFFOLD-PATCHES.md`:
1. `Pages/ExternalLogin.razor_` (linking policy, inside `IncludeExternalLogin` blocks).
2. `Pages/_Imports.razor_` (`@layout AccountLayout`).
3. `Shared/ManageLayout.razor_` (`@layout AccountLayout`).

## Ordering constraints to preserve in a manifest
- Provider registration needs `AddAuthentication` with the Identity external default sign-in scheme first, and the mobile redirect URI resolved before it.
- `ExternalAccountLinker` is shared by web and mobile; WebPortal and WebAPI must both register it.
- Mobile external endpoints map after `MapIdentityApi` and before `MapControllers`.
- `account.css` must be imported through `Styles/app.css` so the Tailwind build picks it up.
