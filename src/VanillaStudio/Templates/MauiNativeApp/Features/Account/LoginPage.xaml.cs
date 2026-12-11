using {{ProjectName}}.ClientShared.Identity;

namespace {{ProjectName}}.MauiNativeApp.Features.Account;

public partial class LoginPage : ContentPage
{
    private readonly MauiAuthenticationStateProvider _authStateProvider;

    public LoginPage(MauiAuthenticationStateProvider authStateProvider)
    {
        InitializeComponent();
        _authStateProvider = authStateProvider;
        BuildExternalProviderButtons();
    }

    // Providers selected when the solution was generated.
    private static readonly string[] Providers =
    [
{{#if (eq IncludeGoogle "True")}}
        "Google",
{{/if}}
{{#if (eq IncludeMicrosoft "True")}}
        "Microsoft",
{{/if}}
{{#if (eq IncludeApple "True")}}
        "Apple",
{{/if}}
    ];

    // Social sign-in uses the system browser (WebAuthenticator), which unpackaged Windows apps
    // don't support: the buttons are not shown there. Email and password still work.
    private void BuildExternalProviderButtons()
    {
        if (Providers.Length == 0 || DeviceInfo.Platform == DevicePlatform.WinUI)
        {
            return;
        }

        foreach (var provider in Providers)
        {
            var button = new Button { Text = $"Continue with {provider}" };
            button.Clicked += async (_, _) => await SignInWithProviderAsync(provider, button);
            ExternalProviders.Add(button);
        }

        ExternalProviders.IsVisible = true;
    }

    private async Task SignInWithProviderAsync(string provider, Button button)
    {
        button.IsEnabled = false;
        ErrorLabel.IsVisible = false;

        IdentityResultDto result;
        try
        {
            result = await _authStateProvider.LogInWithProviderAsync(provider);
        }
        catch (OperationCanceledException)
        {
            // Closing the browser is not an error: no message, and the page stays usable.
            return;
        }
        catch (Exception)
        {
            // Anything unexpected: the generic message, never the exception's text. This handler runs
            // from an async void event, so an escaping exception would crash the app.
            ErrorLabel.Text = ExternalLoginMessages.SignInFailed;
            ErrorLabel.IsVisible = true;
            return;
        }
        finally
        {
            // Always re-enable the button, whatever happened above.
            button.IsEnabled = true;
        }

        if (!result.Succeeded)
        {
            // Closing the browser is not an error: no message, and the page stays usable.
            if (!string.IsNullOrEmpty(result.Error))
            {
                ErrorLabel.Text = result.Error;
                ErrorLabel.IsVisible = true;
            }
            return;
        }

        await Shell.Current.GoToAsync("//MainPage");
    }

    private async void OnSignInClicked(object? sender, EventArgs e)
    {
        SignInButton.IsEnabled = false;
        ErrorLabel.IsVisible = false;

        var result = await _authStateProvider.LogInAsync(EmailEntry.Text ?? string.Empty,
                                                         PasswordEntry.Text ?? string.Empty);

        SignInButton.IsEnabled = true;

        if (!result.Succeeded)
        {
            ErrorLabel.Text = result.Error ?? "Sign in failed. Check your email and password.";
            ErrorLabel.IsVisible = true;
            return;
        }

        // "MainPage" is the ShellContent route declared by both AppShellTabs and
        // AppShellFlyout (Views/AppShellTabs.xaml, Views/AppShellFlyout.xaml). Routes
        // registered via Routing.RegisterRoute are global routes navigated relatively —
        // the double-slash prefix only addresses the Shell's visual hierarchy, and using
        // it with a route that isn't part of that hierarchy throws "unable to figure out
        // route" at runtime.
        await Shell.Current.GoToAsync("//MainPage");
    }

    private Task OnRegisterClickedAsync() => Shell.Current.GoToAsync("register");

    private async void OnRegisterClicked(object? sender, EventArgs e) => await OnRegisterClickedAsync();

    private async void OnForgotPasswordClicked(object? sender, EventArgs e) =>
        await Shell.Current.GoToAsync("forgot-password");
}
