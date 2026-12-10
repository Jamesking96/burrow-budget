using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;

namespace OfflineBudget.Mobile;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    public const string HideContentKey = "hide_app_content";
    private const int CreateDocumentRequest = 4711;
    private TaskCompletionSource<Android.Net.Uri?>? _pendingCreate;

    public static MainActivity? Instance { get; private set; }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        Instance = this; // set first: the first page is built during base.OnCreate
        base.OnCreate(savedInstanceState);
        ApplyPrivacyFlag();
    }

    /// <summary>
    /// FLAG_SECURE hides the app's content in the recent-apps switcher and blocks screenshots /
    /// screen recording, so your numbers can't leak that way. Can be turned off in Settings.
    /// </summary>
    public void ApplyPrivacyFlag()
    {
#if OB_SCREENSHOTS
        bool hide = false;
#else
        bool hide = Microsoft.Maui.Storage.Preferences.Default.Get(HideContentKey, true);
#endif
        if (hide) Window?.SetFlags(WindowManagerFlags.Secure, WindowManagerFlags.Secure);
        else Window?.ClearFlags(WindowManagerFlags.Secure);
    }

    /// <summary>Opens Android's "Save as" screen and returns where the user chose to save.</summary>
    public Task<Android.Net.Uri?> CreateDocumentAsync(string fileName, string mimeType)
    {
        _pendingCreate?.TrySetResult(null);
        _pendingCreate = new TaskCompletionSource<Android.Net.Uri?>();
        var intent = new Intent(Intent.ActionCreateDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        intent.SetType(mimeType);
        intent.PutExtra(Intent.ExtraTitle, fileName);
#pragma warning disable CA1422 // StartActivityForResult is deprecated but still fully supported
        StartActivityForResult(intent, CreateDocumentRequest);
#pragma warning restore CA1422
        return _pendingCreate.Task;
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == CreateDocumentRequest)
        {
            _pendingCreate?.TrySetResult(resultCode == Result.Ok ? data?.Data : null);
            _pendingCreate = null;
        }
    }
}
