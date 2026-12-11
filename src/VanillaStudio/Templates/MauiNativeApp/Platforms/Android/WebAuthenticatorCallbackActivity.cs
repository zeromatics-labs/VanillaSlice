using Android.App;
using Android.Content;
using Android.Content.PM;

namespace {{ProjectName}}.MauiNativeApp;

/// <summary>Receives the {{CallbackScheme}}://auth redirect that ends a social sign-in and hands it back to WebAuthenticator.</summary>
[Activity(NoHistory = true, LaunchMode = LaunchMode.SingleTop, Exported = true)]
[IntentFilter(new[] { Intent.ActionView },
    Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
    DataScheme = "{{CallbackScheme}}")]
public class WebAuthenticatorCallbackActivity : Microsoft.Maui.Authentication.WebAuthenticatorCallbackActivity
{
}
