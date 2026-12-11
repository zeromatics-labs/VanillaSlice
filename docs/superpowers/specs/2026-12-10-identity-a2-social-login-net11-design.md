# VanillaSlice: Identity A.2 (Social Login, Runtime Verification, Per-Framework Styling) and .NET 11

**Date:** 2026-12-10
**Status:** Implemented (2026-12-10) on feat/identity-a2-net11
**Builds on:** `2026-08-20-identity-end-to-end-design.md` (Phase A, merged to `main` 2026-12-10 at `48e56f0`, 130/130 tests passing)
**Decision authority:** The owner delegated technical decisions on VanillaSlice to the lead (2026-12-10). Decisions below are the lead's unless marked *owner*.

---

## 1. Intent

VanillaSlice should produce projects where **sign-up and sign-in work out of the box** on web and mobile, on the **current .NET**. Phase A made email/password Identity compile across all hosts. This phase closes the remaining gaps:

1. **Proven, not just compiled.** Phase A's tests prove that generated projects *build*. Nothing runs a generated project and signs a user in. The Phase A spec (§7) named that run as a deliverable, and it was never automated.
2. **Social sign-in** *(owner: option "b")*: Google, Apple and Microsoft as optional wizard toggles, on web and on both MAUI hosts.
3. **On-brand account pages.** The ~35 scaffolded Account pages carry Bootstrap markup only. Tailwind and Fluent UI projects (both "Fully Implemented" in the README) render them unstyled.
4. **.NET 11 support; drop .NET 9** *(owner)*. .NET 9 reached end of support in November 2026. .NET 11 shipped in November 2026, and its SDK (11.0.100) and MAUI workloads are installed on the dev machine.
5. **Secure by default.** Generated API controllers carry no `[Authorize]` today, so with authentication enabled every slice endpoint is still public.
6. **Auth-off generation compiles again.** Since Phase A, a project generated with `IncludeAuthentication = false` references types the generator omitted. The generator drops `Components/Account/**` and `ApplicationUser.cs`, but `WebPortal/Program.cs:39,64,70-76,132`, `WebAPI/Program.cs:28-41,80` and the always-generated `ServerData/Services/DevEmailSender.cs` still use them. No test builds an auth-off project. Found by the 2026-12-10 builder check and verified by the lead.

**First downstream consumer:** NimazTime (mosque timings platform), generated on SQL Server. Its needs informed priorities: anonymous public reads plus signed-in admins, with Google sign-in preferred. Nothing NimazTime-specific goes into VanillaSlice.

## 2. Goals, non-goals, anti-goals

**Goals**
- A generated project with auth enabled passes an automated **runtime** flow on SQL Server *and* SQLite: register → confirm via dev email → login → call protected endpoint → refresh → logout.
- Each of Google, Microsoft and Apple can be selected independently in the wizard. The generated project **starts and runs with no provider keys configured**: provider buttons appear only once their keys exist in configuration.
- MAUI Hybrid and MAUI Native sign in with any selected social provider via the system browser, without putting tokens in URLs.
- Account pages look native in Bootstrap, Tailwind and Fluent UI projects.
- The wizard offers **.NET 10 (LTS)** and **.NET 11 (STS)**, defaulting to .NET 10. .NET 9 is removed.
- Slice controllers are `[Authorize]` by default when auth is on. SliceFactory can mark a slice public.

**Non-goals**
- Phone/SMS OTP. It belongs in downstream projects (NimazTime may add it), not in the generator.
- JWT or an OAuth/OIDC server. Tokens stay opaque Identity bearer tokens (Phase A decision 2). External OIDC remains a Phase-C module.
- 2FA on mobile, and native Apple sign-in sheet on iOS (see §5.6 follow-ups).
- Phase B module system. This phase stays hard-coded but keeps recording the module-manifest notes (Phase A §9).
- Restyling for MudBlazor and Radzen. Both are "In Progress" frameworks; they get the Bootstrap fallback stylesheet (§6) and nothing more.

**Anti-goals** (failure even if it "works")
- A generated project that **fails to start** because a social provider is selected but not configured.
- Access or refresh tokens appearing in a redirect URL, a custom-scheme callback, or a log line.
- A green test suite that again proves only compilation.
- Forking the Microsoft scaffold markup per framework, which would make future scaffold updates a five-way merge.

## 3. Constraints

- Template engine: Handlebars-style `{{#if (eq X "Y")}}` blocks processed by `TemplateEngineService`. Razor templates use the `.razor_` suffix.
- Topology from Phase A §2.3 is fixed: WebPortal uses cookie auth and SSR Account pages in-process; WebAPI serves `MapGroup("/identity").MapIdentityApi<ApplicationUser>()` for bearer clients; both share `AppDbContext`.
- WebPortal must not call `AddIdentityApiEndpoints`. If it ever does, `.AddIdentityCookies()` must go (Phase A §3.1 caveat).
- **Template engine limits** (`TemplateEngineService.cs:211`): only non-nested `{{#if (eq X "Y")}}` blocks, with no `else` and no boolean logic. Every gate in this phase is therefore a **string parameter compared with `eq`**: `IncludeAuthentication` as `"True"`/`"False"`, and one parameter per provider (`IncludeGoogle`, `IncludeMicrosoft`, `IncludeApple`). Flags enums are never passed to templates directly. A gate that would need nesting is expressed as a separate combined parameter computed in C# (e.g. `IncludeExternalLogin`).
- **SliceFactory receives only** ProjectName, RootNamespace, TargetFramework, AspNetCoreVersion and UIFramework (`SliceFactoryProjectGenerator.cs:23-30`). `IncludeAuthentication` must be added to that parameter set.
- **Both MAUI apps are unpackaged on Windows** (`WindowsPackageType=None`), and `WebAuthenticator` is unsupported on Windows (dotnet/maui#2702).
- Slice controllers live in ServerDataServices and are hosted by **both** WebAPI (bearer) and WebPortal (cookie, `AddControllers` + `MapControllers`).
- Tests target `net10.0` and shell out to `dotnet build`. Runtime tests must run on Windows dev machines and on a Linux CI agent. LocalDB is Windows-only, so the runtime test matrix uses **SQLite everywhere** and adds **SQL Server only when a connection string is supplied** through an environment variable.
- Installed toolchain: SDK 10.0.404 and 11.0.100; workloads android, ios, maccatalyst, maui-windows (11.0.100 band).

## 4. Approaches considered

### 4.1 Mobile social sign-in
| Option | Trade-off | Verdict |
|---|---|---|
| **A. Browser flow + one-time code + PKCE.** App opens `WebAuthenticator` → WebAPI challenge → provider → WebAPI callback signs in, stores a single-use code → redirects to `{scheme}://auth?code=…` → app POSTs code + verifier → WebAPI returns standard Identity bearer tokens. | One custom endpoint pair. Tokens never in URLs. Works identically for every provider and both MAUI hosts. | **Chosen** |
| B. Native provider SDKs (Google Sign-In, native Apple sheet), with the server validating the provider ID token | Best UX on device, but three SDKs × two platforms, plus server-side ID-token validation per provider. | Follow-up for Apple only |
| C. Redirect with tokens in the fragment | Simplest, but leaks tokens to any app registering the same scheme, and to logs. | Rejected (anti-goal) |

### 4.2 Account page styling
| Option | Trade-off | Verdict |
|---|---|---|
| **A. One markup source + per-framework account stylesheet.** Keep the scaffold markup. Generate `wwwroot/css/account.css` that styles the small set of Bootstrap class names the Account pages use, expressed in each framework's design tokens. | Scaffold stays re-copyable from `dotnet new blazor --auth Individual`. One small CSS file per framework. | **Chosen** |
| B. `{{#if UIFramework}}` branches inside every page | ~35 pages × 3–5 variants; every scaffold update becomes a multi-way merge. | Rejected (anti-goal) |
| C. Swap in framework components (`FluentTextField`, `MudTextField`) | Mud/Radzen inputs need interactivity, but Account pages are static SSR forms. Fluent works but diverges from the scaffold. | Rejected |

### 4.3 .NET version handling
| Option | Trade-off | Verdict |
|---|---|---|
| **A. Version table.** Replace the 11 `Net9 ? x : y` version checks (`ProjectConfiguration.cs:69-96`) in `ProjectConfiguration` with one `DotNetVersionProfile` record per version (TFM, package versions, Aspire SDK shape) looked up by enum. | Adding .NET 12 later becomes one record. | **Chosen** |
| B. Flip ternaries to `Net10 ? x : y` | Smallest diff, but repeats the problem next year. | Rejected |

## 5. Social sign-in design

### 5.1 Wizard and configuration
`ProjectConfiguration` gains `ExternalProviders` (flags enum: `None`, `Google`, `Microsoft`, `Apple`), visible only when `IncludeAuthentication` is on.

**Apple rule:** when any of Google/Microsoft is selected **and** an iOS-capable MAUI host is selected, Apple is force-selected with an inline explanation (App Store Review Guideline 4.8). The user can still choose Apple alone.

### 5.2 Server registration (WebPortal and WebAPI)
Each selected provider is registered **only when its configuration is present**:
```csharp
var auth = builder.Services.AddAuthentication(...);
if (builder.Configuration["Authentication:Google:ClientId"] is { Length: > 0 })
    auth.AddGoogle(o => { /* from config */ });
```
Configuration keys live under `Authentication:{Provider}:*`. `appsettings.Development.json` ships them empty with a comment pointing to user-secrets. The scaffold's `ExternalLoginPicker` already lists only registered schemes, so web buttons appear automatically.

Packages: `Microsoft.AspNetCore.Authentication.Google` and `.MicrosoftAccount` at the framework version; `AspNet.Security.OAuth.Apple` at the major matching the TFM. Apple needs a `.p8` private key, and its callback is a cross-site `form_post`, so the external cookie must be `SameSite=None; Secure` on the Apple path. The builder verifies this against the current library docs.

### 5.3 Web flow
No new pages. The scaffold's `PerformExternalLogin` (in `MapAdditionalIdentityEndpoints`) and `ExternalLogin.razor_` already handle challenge → callback → "already linked → sign in". The scaffold does **not** implement §5.5's linking policy. For an unlinked login it asks the user for an email, creates the account and sends a confirmation (`ExternalLogin.razor_` ~134-175).

**Decision: web and mobile share one linking policy.** The policy lives in a new server-side service, `ExternalAccountLinker` (ServerDataServices, generated only when `IncludeExternalLogin`). Its result is `SignedIn(user) | Conflict(email) | NeedsEmail`, and both `ExternalLogin.razor_` and the mobile callback (§5.4) call it. This is a **deliberate patch to the scaffold**, recorded in §5.7 so a future re-copy of the scaffold re-applies it.

### 5.4 Mobile flow (WebAPI)
Two endpoints under the existing `/identity` group, in a new template file `IdentityExternalEndpoints.cs`:

1. `GET /identity/external/{provider}?redirect_uri={scheme}://auth&code_challenge=…`
   - Validates that `provider` is a registered external scheme and that `redirect_uri` exactly equals the app's configured callback (allow-list; no open redirect).
   - Issues `Challenge` with the redirect set to step 1b.
   - **1b. Callback** `GET /identity/external/callback`: reads the external principal (`SignInManager.GetExternalLoginInfoAsync`), finds or creates the user (§5.5), creates a **single-use code** (32 random bytes, 60 s TTL) that stores `{ userId, code_challenge }` in `IDistributedCache` (in-memory by default, swappable), then redirects to `{scheme}://auth?code=…`.
2. `POST /identity/external/exchange { code, code_verifier }`
   - Atomically consumes the code (get + remove) and checks `S256(code_verifier) == code_challenge`.
   - Signs in with `IdentityConstants.BearerScheme`, so the response body is the **same `AccessTokenResponse` shape as `/identity/login`**. The MAUI client reuses Phase A's token storage and refresh code unchanged.
   - Every failure returns a generic `400` with no reason detail to the client and is logged with the reason at Warning.

### 5.5 Account-linking policy (implemented once in `ExternalAccountLinker`)
An email counts as **verified** only on an explicit provider signal:
- **Google:** the `email_verified` claim. The builder adds a claim action, because the Google handler doesn't map it by default.
- **Apple:** the `email_verified` claim from the ID token. Private-relay addresses also count.
- **Microsoft:** **never** treated as verified. `AddMicrosoftAccount` exposes no verification claim, and trusting Microsoft emails is the known "nOAuth" account-takeover pattern. This is a security call by the lead.

The rules, in order:
1. If the external login is already linked, sign in.
2. If the email is verified and matches an existing user, link and sign in.
3. If the email is verified and has no match, create a user with `EmailConfirmed = true`, link and sign in.
4. If the email is unverified or absent and has no match, return `NeedsEmail`:
   - **Web:** the scaffold's existing "enter your email" step, which sends a normal confirmation email.
   - **Mobile:** create the user with the provider email if one is present, otherwise a placeholder `{providerKey}@{provider}.invalid`. Set `EmailConfirmed = false` and sign in. The app account works, but no email is sent to an unverified address.
5. If the email is unverified and matches an existing user, return **`Conflict`**. Never link, never create.
   - **Web:** show "An account with this email already exists. Sign in with your password, then add {Provider} under Manage → External logins."
   - **Mobile:** the callback redirects to `{scheme}://auth?error=account_exists` and the app shows the same message.

The only way to link a Microsoft login to an existing account is to add it while signed in, through Manage → External logins (scaffold page, unchanged).

### 5.6 MAUI clients (Hybrid and Native)
**Where the code lives** (no new project):
- **ClientShared** gets `ExternalLoginClient`. It's platform-agnostic: it generates the PKCE verifier and challenge, builds the start URI, POSTs `/identity/external/exchange` and returns the token response. It also gets an interface, `IExternalBrowserAuthenticator { Task<Uri?> AuthenticateAsync(Uri start, Uri callback) }`. ClientShared is also referenced by the WebAssembly client, so it must not reference MAUI.
- **Each MAUI app** gets a thin `MauiExternalBrowserAuthenticator` that wraps `WebAuthenticator.Default`. It maps `TaskCanceledException` (user closed the browser) to `null`. Tokens go to Phase A's existing `TokenStorage` and `MauiAuthenticationStateProvider`.

**Platforms:** social sign-in is supported on **Android, iOS and Mac Catalyst**. On **Windows** the provider buttons are **not rendered** (`DeviceInfo.Platform == DevicePlatform.WinUI`), and email/password still works there. Reason: `WebAuthenticator` doesn't support Windows and the apps are unpackaged. The README states this limitation.

**Callback scheme:** the lowercase project name with non-alphanumerics stripped, plus `.auth`. Collisions are tolerable because PKCE binds the code to the app that started the flow. Platform wiring is generated per platform:
- Android: `WebAuthenticatorCallbackActivity` with an intent filter (`Platforms/Android`).
- iOS and Mac Catalyst: `CFBundleURLTypes` in `Info.plist`.

**UI:** one button per selected provider on the Hybrid Login screen and on the Native XAML Login page. Buttons render whenever the provider was selected at generation time. If the server lacks the provider's keys, the challenge returns 400 and the client shows "This sign-in option isn't configured on the server."

**Android emulator development:** Google rejects private-IP redirect URIs, so `10.0.2.2` can't be used for social sign-in.
- The Android debug base address becomes **configurable**: one `ApiBaseAddress` setting in the app's `appsettings.Development.json`, defaulting to Phase A's `10.0.2.2`.
- The generated `README.md` documents the social-login dev path: `adb reverse tcp:7202 tcp:7202`, set `ApiBaseAddress` to `https://localhost:7202`, and register `https://localhost:7202/signin-google` with Google. A dev tunnel is the fallback if the emulator browser rejects the dev certificate.
- Email/password on the emulator is unaffected.

**Follow-ups (not this phase):** native Apple sheet via `AppleSignInAuthenticator`; mobile 2FA; Windows social sign-in through a loopback listener.

### 5.7 Scaffold patch register
Every deviation from the `dotnet new blazor --auth Individual` Account scaffold is listed in `Templates/WebPortal/Components/Account/SCAFFOLD-PATCHES.md`, with file, reason and a diff summary, so a future re-copy can re-apply them. This phase adds:
1. `ExternalLogin.razor_`: delegates linking to `ExternalAccountLinker` and renders `Conflict`.
2. `Pages/_Imports.razor_`: `@layout AccountLayout` (§6).
3. `Shared/ManageLayout.razor_`: nests in `AccountLayout` (§6).

## 6. Account page styling

- Inventory the class names actually used across `Templates/WebPortal/Components/Account/**` (expected: `form-floating`, `form-control`, `form-label`, `form-check-input`, `btn`, `btn-primary`, `btn-link`, `btn-danger`, `text-danger`, `alert`, `alert-*`, `row`, `col-*`, `nav`, `nav-pills`, `nav-link`, `mb-3`, `w-100`, `btn-lg`). Pages are not edited.
- **Wrapper layout.** No `AccountLayout` exists today. Add `Account/Shared/AccountLayout.razor_`, which renders `<div class="account-pages">@Body</div>` and nests inside the app's main layout. Apply it via `Account/Pages/_Imports.razor_`. `ManageLayout` nests inside `AccountLayout`.
- **Out of scope, recorded as a follow-up:** `ManageLayout.razor_:2` hard-codes `{{ProjectName}}.WebPortal.Client.Layout.MainLayout`, and WebPortal.Client exists only in Auto render mode (`WebPortalProjectsGenerator.cs:43`). During planning the lead found this is one instance of a wider, pre-existing defect: `WebPortal.csproj:13`, `Components/_Imports.razor_:11` and `Program.cs:128` reference WebPortal.Client unconditionally, so **ServerOnly and StaticSSR projects fail to build regardless of auth**. Fixing render modes is its own piece of work. `AccountLayout` follows the same `WebPortal.Client.Layout.MainLayout` convention as the rest of the portal, and the build matrix stays on Auto.
- Generate `wwwroot/css/account.css` per framework, scoped under the `.account-pages` wrapper so these rules never leak into the rest of the app:
  - **Bootstrap:** empty; Bootstrap already styles it.
  - **Tailwind:** rules written with `@apply` using the project's Tailwind config, and the file included in the Tailwind content/input pipeline the HybridApp/WebPortal templates already have.
  - **Fluent UI:** plain CSS using Fluent design-token CSS variables (`--neutral-*`, `--accent-*`, `--control-corner-radius`).
  - **MudBlazor / Radzen:** a minimal, neutral fallback (spacing, inputs, buttons) using plain CSS.
- Verification: screenshot Login, Register and Manage/Index per framework (Playwright) and attach them to the PR. Visual quality is judged by a human, not asserted.

## 7. Secure-by-default controllers

When `IncludeAuthentication` is on:
- **Generated sample:** `ProductFormController` gets `[Authorize]`. `ProductListingController` gets `[AllowAnonymous]`, so a fresh project demonstrates both patterns. It also gives the runtime test (§9.3) a public endpoint.
- **SliceFactory:** all **four** controller kinds (Form, Listing, Action, SelectList with its variants under `Templates/SliceFactory/Templates/Controllers/SelectList/`) emit `[Authorize]` by default.
- **Public option:** SliceFactory gains a per-slice option, **"Public (no sign-in required)"**, which emits `[AllowAnonymous]` instead. SelectList slices that feed dropdowns on public pages use this option. Its UI and CLI surfaces follow the existing SliceFactory option patterns.
- **Wiring:** `IncludeAuthentication` is added to SliceFactory's generation parameters (§3) and persisted in its project profile, so slices generated later follow the project's setting.

When auth is off, neither attribute is emitted.

**API responses on WebPortal.** WebPortal hosts the same controllers under cookie auth, so by default an anonymous API call gets a **302 to the login page**, and the WebAssembly `HttpCookieClient` would receive HTML. Fix:
- WebPortal configures the application cookie's `OnRedirectToLogin` and `OnRedirectToAccessDenied` to return **401/403 without a redirect** for API requests. An API request is one whose path starts with the controllers' route prefix (the builder confirms the prefix from the controller templates) or whose `Accept` header isn't `text/html`.
- `HttpCookieClient` maps 401 to navigation to `/Account/Login?ReturnUrl=…`, the same contract `HttpTokenClient` follows with `UnauthorizedAccessException`.

## 8. .NET 11 support, .NET 9 removal

- `DotNetVersion` enum: remove `Net9`, add `Net11 = 3`, keep `Net10 = 2`. Nothing persists the .NET version. It arrives only in generation requests (wizard and generation API), so there's no migration. A request carrying `Net9` or `1` fails validation in `ProjectValidationService` with ".NET 9 is no longer supported; choose .NET 10 (LTS) or .NET 11."
- `DotNetVersionProfile` (§4.3) holds: TFM, `AspNetCoreVersion`, `MauiVersion`, MAUI TFMs, Windows TFM, `AspireVersion` and SDK shape, resilience and service-discovery versions, `NpgsqlVersion`, `OpenTelemetryVersion`, `AppleAuthVersion`. All Net9-only branches (e.g. the two-element Aspire project format) are deleted.
- Package versions are **looked up at build time by the builder** (`dotnet package search <id> --exact-match`) and pinned to the latest stable that supports each TFM. Versions observed on 2026-12-10, for orientation only: Identity EF Core 11.0.1, MAUI Controls 11.0.20, Http.Resilience and ServiceDiscovery 11.1.0, Aspire.AppHost.Sdk 17.0.1, AspNet.Security.OAuth.Apple 11.0.0.
- Fix hard-coded versions found during recon:
  - `Microsoft.AspNetCore.Components.Web 9.0.8` → `{{AspNetCoreVersion}}`
  - `CommunityToolkit.Maui 9.1.0` → per-profile version compatible with the MAUI major
  - MudBlazor 7.8.0, Radzen 5.2.12 and Fluent UI 4.12.1: verify that each builds on net11. Bump only if needed. Fluent UI 5.x is a breaking major and **is not** adopted here.
- Wizard: two cards, **.NET 10 (LTS, recommended)** and **.NET 11 (STS)**, using the existing LTS/STS label pattern.
- Template-shipped EF migrations (`ServerData/Migrations/*`) reference product versions in their designer and snapshot files. Regenerate them so a fresh project starts with a clean migration for its TFM.
- VanillaStudio itself and the test project stay on `net10.0` (LTS). Only generated output gains `net11.0`.

## 9. Verification (deliverables, not follow-ups)

1. **Unit/generation tests** (existing harness) for every wizard option added: per-provider parameters, Apple force-select, `[Authorize]`/`[AllowAnonymous]` emission across all four controller kinds, version profile lookup, Net9 request rejection, and no Identity references in auth-off output.
2. **Build matrix** (web, API, server projects):
   - {net10, net11} × {Bootstrap, Tailwind, Fluent}, with auth on and all three providers selected.
   - net11 × all five frameworks, with auth off. This fails today (§1 item 6).
   - **MAUI build job:** HybridApp and MauiNativeApp built for `net11.0-android` and `net11.0-windows…`, with auth on and all providers. It compiles `MauiExternalBrowserAuthenticator`, the Android callback activity and the Windows button gate. The job is skipped, not failed, when the MAUI/Android workloads are missing. iOS/Mac Catalyst builds need a Mac and are excluded; `Info.plist` edits are covered by generation tests that assert the file's content.
3. **Runtime flow test** (new; this is what Phase A was missing). Generate a project with SQLite, `dotnet run` WebAPI and WebPortal on free ports, then over HTTP:
   - **API (WebAPI):**
     1. Register, read the link from `sent-emails/`, confirm, log in.
     2. `ProductForm` endpoint with the token returns 200; without a token, 401.
     3. Refresh returns new tokens.
     4. `ProductListing` returns 200 anonymously.
   - **Web (WebPortal):**
     1. GET `/Account/Register`, then POST the form with its antiforgery token; confirm; POST login.
     2. An authenticated GET of a protected page returns 200.
     3. An anonymous API call to `ProductForm` returns **401, not 302** (§7).
     4. POST logout; the protected page now redirects to login.
   - **External exchange:** a test-only fake external scheme, registered only when the test-only `appsettings.Testing.json` is present, drives `/identity/external/*` end to end. Checks: the code is single-use, a wrong verifier returns 400, a disallowed `redirect_uri` returns 400, an unverified-email collision redirects with `error=account_exists`, and success returns the token shape.
   - SQL Server variant runs when `VANILLASLICE_TEST_SQLSERVER` is set.
   - Note: **bearer logout does not revoke an issued access token** (opaque Identity tokens are validated without a security-stamp check until expiry; refresh *is* checked). The test asserts the client discards tokens, and the README states the access-token lifetime. Phase A spec §7's "logout then 401" assertion was incorrect for bearer tokens.
4. **Device check (manual, recorded in the PR):**
   - MAUI Hybrid on **Windows**: email login and logout; provider buttons absent.
   - MAUI Hybrid on an **Android emulator**: email login, Google login (via the §5.6 `adb reverse` path, which needs real Google dev keys in user-secrets), and logout.
   - iOS stays unverified unless a Mac is available, and the README says so.
5. **README:** update the matrix to what the tests prove. Separate "build-verified" from "runtime-verified", list social providers, and list .NET 10/11.

## 10. Left to the builder

- Exact package versions (§8 procedure).
- Task ordering and commit granularity. Recommended order:
  1. Auth-off fix and its build test, because it's a live defect.
  2. .NET profile, so every later test also runs on net11.
  3. Secure-by-default and the WebPortal 401 behaviour.
  4. Runtime test harness.
  5. Social login, server side.
  6. Social login, MAUI.
  7. Styling and layout.
- How `IncludeAuthentication` gates `DevEmailSender` and the other email senders when auth is off (omit the files, or gate their content).
- Concrete CSS for each account stylesheet, within §6.
- Port allocation and process lifetime management in the runtime test harness.
- Fake-external-scheme implementation for tests.

## 11. Module-manifest notes (Phase B feed)

As in Phase A §9, record every file added, every DI registration and its ordering, every pipeline insertion, every wizard option and what it gates, and per-platform manifest edits (Android activity, `Info.plist`, `appxmanifest`). Social providers are the first **optional sub-features of a module**, and that shape matters for the manifest design.

---

## 12. Refinements during implementation

Where this section differs from the sections above, this section supersedes them. The original text is left as written.

### Versions and generation
- .NET 9 rejection lives in `GenerateProjectAsync`, not `ProjectValidationService` (which validates output files, not requests).
- Version profiles pin the latest stable per TFM. Net10: ASP.NET Core/EF 10.0.16, MAUI 10.0.130, CommunityToolkit.Maui 16.0.0, Aspire SDK 13.6.5, Resilience/ServiceDiscovery 10.11.1, Npgsql 10.0.4, OpenTelemetry 1.21.0, Apple auth 10.1.0. Net11: 11.0.1, MAUI 11.0.20, CommunityToolkit.Maui 17.0.0, Aspire 17.0.1, 11.1.0, Npgsql 11.0.0, OpenTelemetry 1.21.0, Apple 11.0.0. The unused `Microsoft.Maui.Controls.Compatibility` reference was removed (no 11.x on nuget). R19: `GeneratedProjectSmokeTests.Generated_project_with_aspire_builds` builds the wizard default (Aspire on; Bootstrap, auth on, all providers, SQLite, Auto, no MAUI) on Net10 and Net11, AppHost included, so both profiles' Aspire SDK and hosting pins are build-verified; no test starts the AppHost.
- The shipped SQL Server migration is generated only for SqlServer + auth + sample data (`UseShippedMigrations`); otherwise `EnsureCreated`. It was regenerated on Net10 (ProductVersion 10.0.16).
- With auth off, `EmailProvider` resolves to "None" and email senders are omitted.

### Secure by default and SliceFactory
- WebPortal API detection for 401/403 uses the `/api` path prefix only (no Accept-header heuristic).
- `HttpCookieClient` throws `UnauthorizedAccessException` on 401 (as `HttpTokenClient` does) instead of navigating. FormBase/ListingBase catch it and navigate to `Account/Login?ReturnUrl=...` via `NavigationManager.NavigateToLogin()`. The old `/identity/account/login` route never existed and is gone.
- SliceFactory bakes the project's auth setting in at generation; no persisted flag. Only `IsPublic` is per slice (manifest field `public`, CLI `--public`, UI checkbox shown only when auth is on).
- The listing sample route is `/api/ProductListing/GetPaginatedItems` (ASP.NET Core trims the `Async` suffix). Dev emails are written under the build output (`bin/.../sent-emails`).

### Social linking policy additions
- R10 reclaim: a verified external email matching an unconfirmed local account strips that account's password, other logins and 2FA/authenticator/recovery codes, clears lockout, confirms the email and rotates the security stamp, then links (pre-account-hijacking defence).
- R11: web sign-in after linking uses `ExternalLoginSignInAsync(bypassTwoFactor: false)`, so lockout, confirmation and 2FA still apply.
- R13/R13a: a verified email matching a confirmed account with 2FA enabled or currently locked out returns Conflict (the owner links from Manage); unconfirmed accounts go to reclaim.
- R17 (supersedes §5.5 rule 4's mobile "with the provider email if one is present"): mobile rule 4 always creates the user with the placeholder `{providerKey}@{provider}.invalid` as both `UserName` and `Email`, never the unverified provider address. Storing it would squat the address (e.g. an Entra account whose unverified `mail` is someone else's): the owner could not register, and "Resend email confirmation" plus a password reset would hand the owner an account the attacker's provider login still signs in to.
- R18: the web fast path for an already-linked login (`ExternalLogin.razor`, first `ExternalLoginSignInAsync`) uses `bypassTwoFactor: false` and sends `RequiresTwoFactor` to `Account/LoginWith2fa` (ReturnUrl kept, `rememberMe=false`), so a provider linked before the owner enabled 2FA cannot skip it. Scaffold patch 4; without a social provider the scaffold's `bypassTwoFactor: true` is unchanged.
- Concurrent first sign-in: a lost DB race joins the winner's link or fails with `ExternalLinkException`, never a 500.
- Google maps `email_verified` (handler uses OIDC v3 userinfo). Apple passes ID-token claims through, uses `UsePrivateKey`, and its handler Trace logging is filtered.

### Mobile endpoints and tests
- The exchange body is camelCase `{ code, codeVerifier }`.
- R12: no code is issued for users with 2FA enabled or currently locked out; the redirect carries `?error=sign_in_not_allowed` (re-checked at exchange). `ExternalLinkException` gives `?error=sign_in_failed`; Conflict gives `?error=account_exists`.
- R14: provider remote failure (user declines) redirects WebAPI to `{scheme}://auth?error=sign_in_failed` and WebPortal to `ExternalLogin?RemoteError=...`.
- Redirects use `Response.Redirect` so the framework never logs the one-time code (verified at Trace).
- The fake provider for tests is an `IHostingStartup` injected by the test, not `appsettings.Testing.json`; no test code ships in generated output.
- The single-use code store is per process. Multi-instance deployments need a distributed cache with atomic get-and-delete (e.g. Redis GETDEL).

### MAUI
- MAUI uses an `ApiEndpoints` constant, not `appsettings`. The "not configured" pre-check is a GET with redirects disabled (MapGet has no HEAD).
- Client messages (R15): cancel shows nothing; account_exists shows conflict copy; sign_in_not_allowed shows "This account can't use social sign-in in the app. Sign in with your email and password."; other errors show "Sign-in didn't complete. Please try again."; a 400 pre-check shows "This sign-in option isn't configured on the server."
- A generated README section covers emulator setup, `dotnet user-secrets init` in WebAPI (no UserSecretsId), keys per host, and Apple needing https locally.

### Styling
- Tailwind's `account.css` is `@import`ed from `Styles/app.css` (not content globs). MudBlazor and Radzen get a neutral fallback.
- The FluentUI generated web project had a pre-existing build break (ProductListing); fixed. FluentUI is now in all build theories.

### Known limitations and follow-ups
- MudBlazor and Radzen generated web projects do not build (pre-existing: MudChip/MudNumericField type inference; missing `AddRadzenComponents` in WebPortal.Client). They are not in the build theories.
- ServerOnly / StaticSSR render modes do not build (pre-existing; WebPortal.Client is referenced unconditionally).
- Windows MAUI has no social sign-in (WebAuthenticator unsupported, apps unpackaged); email/password works.
- iOS / Mac Catalyst are not built or device-checked (no Mac).
- Android: if the user backs out of the Custom Tab, MAUI's WebAuthenticator may leave the attempt pending until the next sign-in call.
- Follow-ups: native Apple sheet; mobile 2FA; Windows social sign-in via loopback; multi-instance code store; the WebAPI template has no appsettings.json / UserSecretsId.
