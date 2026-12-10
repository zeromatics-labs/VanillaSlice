# Identity A.2: device check and test results (2026-12-10)

Branch `feat/identity-a2-net11`. Only steps that were observed are recorded as done.

## Device check

| Target | Scenario | Result |
|---|---|---|
| Windows, HybridApp | Generated Net11 / Bootstrap / SQLite / auth on / Google + Microsoft + Apple / web + HybridMaui. WebAPI built and run with `ASPNETCORE_URLS=https://localhost:7202`, `ASPNETCORE_ENVIRONMENT=Development`, `dotnet run --no-build --no-launch-profile` (`/health` answered 200 over https with the trusted dev cert; the app's `ApiEndpoints` expects `https://localhost:7202`). HybridApp built for `net11.0-windows10.0.19041.0` (0 errors) and started as `DevCheck.HybridApp.exe` | Launch verified only. The process was still running after 15 s, main window title "DevCheck.HybridApp", WebView2 child process present. **The email flow (register, confirm, login, logout) was not driven and the absence of provider buttons was not observed: no UI automation was available in this session.** Both processes were then killed. (`dotnet build -t:Run` alone did not work here: the Run target started the exe without building it, exit code 3, so build and launch were done separately.) |
| Android emulator, email login | n/a | Not run: no emulator installed on the dev machine |
| Android emulator, Google login | n/a | Not run: no emulator installed on the dev machine, and no Google credentials (Google on-device: not run, no credentials) |
| iOS | n/a | Not run: no Mac |

## Test runs

Full suite, `dotnet test tests/VanillaSlice.Tests`:

```
Passed!  - Failed:     0, Passed:   274, Skipped:     0, Total:   274, Duration: 2 m 39 s - VanillaSlice.Tests.dll (net10.0)
```

MAUI category, `dotnet test tests/VanillaSlice.Tests --filter Category=Maui`:

```
Passed!  - Failed:     0, Passed:     4, Skipped:     0, Total:     4, Duration: 1 m 45 s - VanillaSlice.Tests.dll (net10.0)
```

SQL Server runtime variant (run separately by the lead on LocalDB, Net11): 2/2 passed (Api and Web flows).

Evidence from earlier tasks (not rerun here): runtime category covers API and web email flows on Net10 and Net11 (SQLite) and the external-login flows with a fake provider.
