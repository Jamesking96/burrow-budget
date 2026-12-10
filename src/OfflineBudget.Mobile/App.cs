using System.Globalization;
using OfflineBudget.Mobile.Pages;

namespace OfflineBudget.Mobile;

public sealed class App : Application
{
    private DateTime? _backgroundedAt;

    public App()
    {
        UserAppTheme = AppTheme.Light;
        var gb = CultureInfo.GetCultureInfo("en-GB");
        CultureInfo.DefaultThreadCurrentCulture = gb;
        CultureInfo.DefaultThreadCurrentUICulture = gb;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
#if OB_SCREENSHOTS
        if (DemoData.TryOpen()) return new Window(new MainTabs());
#endif
        return new Window(new NavigationPage(new UnlockPage()) { BarBackgroundColor = Ui.Accent, BarTextColor = Colors.White });
    }

    /// <summary>Replace whatever is on screen (used after unlocking and when locking).</summary>
    public static void SetRoot(Page page)
    {
        var w = Current?.Windows.FirstOrDefault();
        if (w is not null) w.Page = page;
    }

    public static void ShowUnlock() =>
        SetRoot(new NavigationPage(new UnlockPage()) { BarBackgroundColor = Ui.Accent, BarTextColor = Colors.White });

    protected override void OnSleep()
    {
        _backgroundedAt = DateTime.UtcNow;
        Session.Save();
    }

    protected override void OnResume()
    {
        if (!Session.IsOpen || _backgroundedAt is null) return;
        int minutes = Session.Data.Settings.AutoLockMinutes;
        if (minutes > 0 && DateTime.UtcNow - _backgroundedAt.Value >= TimeSpan.FromMinutes(minutes))
            Session.Lock();
    }
}
