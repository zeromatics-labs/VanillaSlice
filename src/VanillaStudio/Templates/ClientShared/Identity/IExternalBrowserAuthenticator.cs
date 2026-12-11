namespace {{ProjectName}}.ClientShared.Identity;

/// <summary>
/// Opens the system browser at <paramref name="start"/> and waits for the browser to be sent back
/// to <paramref name="callback"/>. Implemented per MAUI app over WebAuthenticator; ClientShared
/// stays free of MAUI because the WebAssembly client references it too.
/// </summary>
public interface IExternalBrowserAuthenticator
{
    /// <returns>The callback URI the browser was sent to, or <c>null</c> when the user cancelled.</returns>
    Task<Uri?> AuthenticateAsync(Uri start, Uri callback, CancellationToken ct = default);
}
