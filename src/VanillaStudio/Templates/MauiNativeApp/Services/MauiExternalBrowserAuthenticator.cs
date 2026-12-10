using {{ProjectName}}.ClientShared.Identity;

namespace {{ProjectName}}.NativeMauiApp.Services;

/// <summary>
/// Runs social sign-in in the system browser through WebAuthenticator. Android, iOS and Mac Catalyst
/// only: WebAuthenticator does not support unpackaged Windows apps, so the UI hides the provider
/// buttons there.
/// </summary>
public sealed class MauiExternalBrowserAuthenticator : IExternalBrowserAuthenticator
{
    public async Task<Uri?> AuthenticateAsync(Uri start, Uri callback, CancellationToken ct = default)
    {
        try
        {
            var result = await WebAuthenticator.Default.AuthenticateAsync(
                new WebAuthenticatorOptions
                {
                    Url = start,
                    CallbackUrl = callback,
                    PrefersEphemeralWebBrowserSession = true,
                },
                ct);

            // Only the two values the server sets are carried over; nothing else is read or kept.
            var pairs = new List<string>();
            foreach (var key in new[] { "code", "error" })
            {
                if (result.Properties.TryGetValue(key, out var value))
                {
                    pairs.Add($"{key}={Uri.EscapeDataString(value)}");
                }
            }

            return new Uri($"{callback.Scheme}://{callback.Host}?{string.Join('&', pairs)}");
        }
        catch (TaskCanceledException)
        {
            // The user closed the browser.
            return null;
        }
    }
}
