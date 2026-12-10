using System.Globalization;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;

namespace OfflineBudget;

public partial class App : Application
{
    private void OnStartup(object sender, StartupEventArgs e)
    {
        // UK formatting everywhere (dates dd/MM/yyyy, £).
        var gb = CultureInfo.GetCultureInfo("en-GB");
        CultureInfo.DefaultThreadCurrentCulture = gb;
        CultureInfo.DefaultThreadCurrentUICulture = gb;
        Thread.CurrentThread.CurrentCulture = gb;
        Thread.CurrentThread.CurrentUICulture = gb;
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(gb.IetfLanguageTag)));

        DispatcherUnhandledException += OnUnhandled;
        Session.ShowUnlock();
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show("Something went wrong:\n\n" + e.Exception.Message + "\n\nYour data was last saved after your previous change.",
            "Burrow", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
