using Microsoft.AspNetCore.Components;

namespace {{ProjectName}}.Framework.Extensions;

public static class NavigationManagerExtensions
{
    /// <summary>
    /// Sends the user to the sign-in page, remembering the current page as ReturnUrl.
    /// The path is relative to the base URI so it resolves for both WebPortal and Hybrid
    /// (Blazor routing is case-insensitive, so it matches "/Account/Login" and "/account/login").
    /// No forceLoad: the interactive router handles it, and a Blazor Web App falls back to the
    /// server for routes the router does not know; Hybrid has no server to fall back to.
    /// </summary>
    public static void NavigateToLogin(this NavigationManager navigation)
    {
        var returnUrl = Uri.EscapeDataString(navigation.ToBaseRelativePath(navigation.Uri));
        navigation.NavigateTo($"Account/Login?ReturnUrl={returnUrl}");
    }
}
