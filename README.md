
# VanillaSlice Framework

VanillaSlice is a .NET-first framework that blends Clean Architecture with Vertical Slices to enforce SOLID by design. It organizes your app into thin, feature-centric slices that encapsulate everything—UI, contracts, domain logic, and data—so each slice owns its responsibilities end-to-end. With VanillaStudio (bootstrapper) and SliceFactory, you can scaffold CRUD features across Blazor Web and MAUI Hybrid using Bootstrap 5 or Fluent UI out of the box. The result is a maintainable codebase with fewer regressions, faster delivery, and the agility to absorb .NET evolution—ready for team scale and AI co-authoring.

# VanillaStudio

🚀 A comprehensive .NET project generator that creates enterprise-ready applications with multiple platform support, modern UI frameworks, and integrated services. Along with projects, a SliceFactory is generated as per selected options to generated feature slice everytime you need a new featrue. [Access online hosted version here](https://vanillaslice.online/)

# SliceFactory
SliceFactory generates end-to-end feature slices—Listing and Form—each containing Razor/XAML UI, ViewModels, business models, a typed client service (via HttpClient), a server-side controller, and a server-side service with the actual business logic and queries. All code is plain C# and SOLID by default: the factory enforces structure through interfaces and generates safe, empty stubs so you focus on domain logic, not plumbing. Everything comes pre-wired (DI, routing, endpoints). Just add fields/properties to your models and UI, implement the query/commands, and your slice is ready.

## Key Features

### ✅ **Platforms Support**
- **Blazor Web Applications** - Modern web UI with server-side and WebAssembly support
- **MAUI Hybrid Apps** - Hybrid mobile applications using shared razor components
- **MAUI Native Apps** - Native mobile applications using XAML frontend and shared backend (coming soon)
- **Web API Integration** - RESTful API services with OpenAPI documentation
- **Entity Framework Core** - Database integration with multiple provider support
- **Aspire Orchestration Support** - Modern cloud-native application orchestration
- **Docker Support** - Containerization ready configurations (coming soon)


### ✅ **UI Framework Support**
- **Bootstrap 5** - ✅ **Fully Implemented** - Default responsive framework
- **Microsoft Fluent UI** - ✅ **Fully Implemented**  - Microsoft's design system
- **MudBlazor** - 🔄 **In Progress** - Material Design for Blazor
- **Radzen Components** - 🔄 **In Progress** - Rich component library
- **Tailwind CSS** - ✅ **Fully Implemented**  - Utility-first CSS framework

### ✅ **Database Support**
- **SQL Server** - ✅ **Fully Implemented** — EF Core + Identity + migrations
- **SQLite** - ✅ **Fully Implemented** — lightweight dev/test option; no EF migration is scaffolded, so `Development` startup calls `EnsureCreated()` instead — run `dotnet ef migrations add InitialCreate` yourself before relying on migrations for a production schema
- **PostgreSQL** - ✅ **Fully Implemented** — open-source production option; no EF migration is scaffolded, so `Development` startup calls `EnsureCreated()` instead — run `dotnet ef migrations add InitialCreate` yourself before relying on migrations for a production schema
- **No Database Option** - ✅ **Fully Implemented** — API-only or external data sources

### ✅ **Authentication & Security**
- **Identity Integration** - ✅ **Fully Implemented**
- **Authorization** - ✅ **Fully Implemented** — `[Authorize]` attributes and `AddAuthorization()`; no named policies are scaffolded
- **Bearer Token Authentication** - ✅ **Fully Implemented** — ASP.NET Core Identity tokens via `MapIdentityApi` (opaque Identity tokens, not JWTs)
- **Passkeys** - ⚠️ **Scaffolded, not enabled** — the passkey pages compile, but the generated project does not opt into `IdentitySchemaVersions.Version3` and ships no passkey migration, so using them fails at runtime until that's added by hand

## Implementation Status Matrix

| Feature | Status | Notes |
|---------|--------|-------|
| **Core Platform** |
| Web Application | ✅ **Complete** | Blazor Server/WebAssembly hybrid |
| Hybrid MAUI App | ✅ **Complete** | Hybrid MAUI from shared code base |
| Web API | ✅ **Complete** | RESTful services with OpenAPI |
| MAUI Native App | ✅ **Fully Implemented**  | Cross-platform mobile support |
| **UI Frameworks** |
| Bootstrap 5 | ✅ **Complete** | Default implementation |
| Microsoft Fluent UI | ✅ **Complete**  | Web project build-verified on Net10 and Net11; account pages styled (see "Verification status") |
| MudBlazor | 🔄 **In Progress** | Generated web project does not currently build (known issue) |
| Radzen Components | 🔄 **In Progress** | Generated web project does not currently build (known issue) |
| Tailwind CSS | ✅ **Complete**  | Utility-first CSS integration |
| **Services & Features** |
| Authentication | ✅ **Complete** | ASP.NET Core Identity — register, confirm, sign in, refresh, sign out. See "Verification status" below for exactly what is build-, runtime- and device-verified. |
| Database Integration | ✅ **Complete** | EF Core with multiple providers |
| Dialog Services | ✅ **Complete** | DialogService + DialogContainer generated in Framework project |
| Notification Services | ✅ **Complete** | ToastService + ToastContainer generated in Framework project; ShowSuccess/ShowError/ShowWarning/ShowInfo API |
| **Advanced Features** |
| Two-Factor Authentication | ✅ **Complete** | Web only — TOTP with QR and recovery codes |
| Social sign-in (Google, Microsoft, Apple) | ✅ **Implemented** | Optional wizard toggles; web and MAUI (Android build-verified, not device-verified; iOS and Mac Catalyst not built). On web, provider buttons appear only for providers whose keys are configured. On MAUI, buttons follow the wizard selection and show a not-configured message if the server lacks keys. Windows MAUI has no social sign-in. See "Verification status". |
| Push Notifications | 📅 **TBD** | Mobile and web push support |
| Offline Data Access | 📅 **TBD** | Local storage and sync |
| Real-time Chat | 📅 **TBD** | SignalR chat implementation |
| File Upload/Management | 📅 **TBD** | Blob storage integration |
| Reporting Services | 📅 **TBD** | PDF and Excel generation |


## Verification status

Targets: .NET 10 (LTS, default) and .NET 11 (STS). .NET 9 is not supported.

| Area | Build-verified | Runtime-verified | Device-verified |
|------|----------------|------------------|-----------------|
| Web + API, Bootstrap / Tailwind / Fluent UI (Net10, Net11) | Yes (automated tests) | Email/password flow: register, confirm, sign in, call protected endpoint, refresh, sign out. SQLite on Net10 and Net11; SQL Server (LocalDB, Net11) when the env var is set | n/a |
| Aspire orchestration, the wizard default (AppHost + ServiceDefaults, Net10 and Net11) | Yes (`GeneratedProjectSmokeTests.Generated_project_with_aspire_builds`) | Not run (no test starts the AppHost) | n/a |
| Auth-off generation | Yes (`GeneratedProjectSmokeTests.Generated_project_without_identity_builds`, Net11 x Bootstrap/Tailwind/Fluent UI) | Starts and serves: WebPortal /health and /, WebAPI /health (`RuntimeIdentityFlowTests.Auth_off_app_starts_and_serves_home`) | n/a |
| Secure-by-default controllers (`[Authorize]`, per-slice `Public` option) | Yes | Yes (anonymous request gets 401) | n/a |
| Social sign-in on web and mobile endpoints (Google, Microsoft, Apple) | Yes | Only with a fake external provider in tests (linking policy; mobile code + PKCE exchange; web sign-in, conflict, 2FA and remote-failure paths); not against the real providers | Not run (no credentials) |
| MAUI Hybrid / Native social sign-in clients | Android and Windows targets on Net11 (Maui category) | Unit-level client tests only | Android not run (no emulator on the dev machine); iOS not run (no Mac) |
| Account page styling (Bootstrap, Tailwind, Fluent UI) | Yes | Screenshots reviewed | n/a |

Device-check details: `docs/superpowers/verification/2026-12-identity-a2-device-check.md`.

### Known limitations and follow-ups
- MudBlazor and Radzen generated web projects do not build (pre-existing). They are not covered by the build tests.
- ServerOnly and StaticSSR render modes do not build (pre-existing).
- Windows MAUI has no social sign-in (WebAuthenticator is unsupported for unpackaged apps); email/password works.
- iOS and Mac Catalyst are not built or device-checked (no Mac).
- Android: if the user backs out of the Custom Tab, MAUI's WebAuthenticator may leave the attempt pending until the next sign-in call.
- The single-use mobile sign-in code store is per process; multi-instance deployments need a distributed cache with atomic get-and-delete (e.g. Redis GETDEL).
- The Aspire AppHost (wizard default) is build-verified only, on Net10 and Net11 with Bootstrap and SQLite; no test starts it.
- Not yet built: native Apple sheet, mobile 2FA, Windows social sign-in via loopback. The WebAPI template has no appsettings.json or UserSecretsId, so run `dotnet user-secrets init` before setting provider keys.

## Quick Start

### Prerequisites
- .NET 10 SDK or .NET 11 SDK (select your target version in the wizard; .NET 10 is the default)
- Visual Studio 2022 (17.12+) or VS Code with C# Dev Kit
- SQL Server (optional — SQLite available for development)

### Running the VanillaStudio

1. **Clone the repository:**
   ```bash
   git clone https://github.com/zero-know/VanillaSlice.git
   cd src
   ```

2. **Run the application:**
   ```bash
   cd VanillaStudio
   dotnet run
   ```

3. **Access the web interface:**
   - Open your browser to `https://localhost:5001`
   - Use the Project Wizard to configure your application

### Using the Project Wizard

1. **Project Configuration**
   - Enter your project name and root namespace
   - Choose your target platform (Web-only or Web + MAUI)
   - Select component strategy (Common library or Embedded)

2. **Platform Selection**
   - **Web Only**: Creates Blazor web application with API
   - **Web + MAUI**: Adds cross-platform mobile app support

3. **UI Framework Selection**
   - Choose from Bootstrap, Fluent UI, MudBlazor, Radzen, or Tailwind
   - Framework-specific components and styling will be configured

4. **Database Configuration**
   - Select database provider (SQL Server, PostgreSQL, SQLite, or None)
   - Configure connection strings and Entity Framework settings

5. **Additional Features**
   - Authentication and authorization setup
   - Sample components and data
   - Docker and Aspire orchestration support

6. **Generate Project**
   - Click "Generate Project" to create your solution
   - Download the generated ZIP file
   - Extract and open in your preferred IDE

## Generated Project Structure

```
YourProject/
├── src/
│   ├── YourProject.WebAPI/              # REST API services
│   ├── YourProject.WebPortal/           # Blazor web application
│   ├── YourProject.WebPortal.Client/    # Client-side components
│   ├── YourProject.HybridApp/           # MAUI hybrid app
│   ├── YourProject.Server.Data/         # Data access layer
│   ├── YourProject.Server.DataServices/ # Business logic services
│   ├── YourProject.ServiceContracts/    # Shared contracts
│   ├── YourProject.Common/              # Shared utilities
│   ├── YourProject.Client.Shared/       # Client shared components
│   └── YourProject.Framework/           # Core framework
├── YourProject.AppHost/                 # Aspire orchestration
├── YourProject.ServiceDefaults/         # Default configurations
└── YourProject.sln                      # Solution file
```

## Architecture Overview

The generated solutions follow **Clean Architecture** principles:

- **Presentation Layer**: Blazor components, Web API controllers
- **Application Layer**: Services, business logic, contracts
- **Infrastructure Layer**: Data access, external services
- **Domain Layer**: Entities, value objects, domain services

## Database Integration

### Supported Providers
- **SQL Server**: Production-ready with advanced features
- **PostgreSQL**: Open-source alternative with full feature support
- **SQLite**: Development and lightweight deployment scenarios
- **No Database**: In-memory or external data source integrations

> All four providers are fully selectable in the project wizard and generate correct EF Core configuration and connection string setup. Only SQL Server ships a checked-in EF migration; SQLite and PostgreSQL projects rely on `EnsureCreated()` in Development until you run `dotnet ef migrations add InitialCreate` yourself.

### Entity Framework Features
- Code-first migrations
- Seed data configuration
- Repository pattern implementation
- Unit of work pattern
- CRUD operations with validation

## UI Framework Integration

### Bootstrap 5 (Default)
- Responsive grid system
- Modern components
- Dark/light theme support
- Custom component implementations

### Framework-Specific Features (In Progress)
- **Fluent UI**: Microsoft design system integration
- **MudBlazor**: Material Design components with theming
- **Radzen**: Rich data grids, charts, and form components
- **Tailwind**: Utility-first styling with custom components

## Contributing

We welcome contributions! Please see our contributing guidelines and help us expand the framework support and add new features.

### Priority Areas
- UI framework implementations (MudBlazor, Radzen, Tailwind, Fluent UI)
- MAUI native app templates
- Dialog and notification services
- Advanced features (push notifications, offline sync, real-time chat)

## License

This project is licensed under the MIT License - see the LICENSE file for details.

## Support

- **Issues**: Report bugs and request features on GitHub Issues
- **Documentation**: Full documentation available in the `/docs` folder
- **Community**: Join our discussions for help and contributions

---

**Status Legend:**
- ✅ **Complete**: Fully implemented and tested
- 🔄 **In Progress**: Currently under development
- 📅 **TBD**: Planned for future releases
