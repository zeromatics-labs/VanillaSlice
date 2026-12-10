namespace {{ProjectName}}.NativeMauiApp.Services;

/// <summary>
/// Where the app reaches the WebAPI. One constant: MAUI apps do not load appsettings.Development.json
/// without extra embedding. Change it here for a deployed API or for the social sign-in dev path
/// (see the README: adb reverse, then use https://localhost:7202 on Android too).
/// </summary>
public static class ApiEndpoints
{
    public static Uri BaseAddress { get; } =
#if ANDROID
        // Android emulators reach the host loopback via 10.0.2.2; "localhost" is the emulated device itself.
        new Uri("https://10.0.2.2:7202");
#else
        new Uri("https://localhost:7202");
#endif
}
