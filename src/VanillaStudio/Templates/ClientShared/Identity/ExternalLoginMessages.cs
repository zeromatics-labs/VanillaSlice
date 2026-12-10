namespace {{ProjectName}}.ClientShared.Identity;

/// <summary>User-facing copy for social sign-in on the MAUI apps, in one place so both apps agree.</summary>
public static class ExternalLoginMessages
{
    /// <summary>Format string: {0} is the provider's display name.</summary>
    public const string AccountExistsFormat =
        "An account with this email already exists. Sign in with your password, then add {0} under Manage → External logins.";

    public const string SignInNotAllowed =
        "This account can't use social sign-in in the app. Sign in with your email and password.";

    public const string SignInFailed = "Sign-in didn't complete. Please try again.";

    public const string NotConfigured = "This sign-in option isn't configured on the server.";

    public static string AccountExists(string provider) => string.Format(AccountExistsFormat, provider);
}
