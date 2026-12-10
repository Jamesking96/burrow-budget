using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using OfflineBudget.Views;

namespace OfflineBudget;

public partial class MainWindow : Window
{
    private readonly Dictionary<string, UserControl> _pages = new();
    private readonly DispatcherTimer _idleTimer;
    private DateTime _lastInput = DateTime.UtcNow;
    private bool _locking;

    public static MainWindow? Current { get; private set; }

    public MainWindow()
    {
        InitializeComponent();
        Current = this;
        FileLabel.Text = Path.GetFileName(Session.Store?.FilePath ?? "");
        FileLabel.ToolTip = Session.Store?.FilePath;

        InputManager.Current.PreProcessInput += OnAnyInput;
        _idleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _idleTimer.Tick += OnIdleTick;
        _idleTimer.Start();

        Loaded += (_, _) => Navigate("budget");
        Closing += OnClosing;
    }

    public void Navigate(string tag)
    {
        foreach (var rb in Nav.Children.OfType<RadioButton>())
            if ((string)rb.Tag == tag && rb.IsChecked != true) { rb.IsChecked = true; return; } // OnNav will run

        if (!_pages.TryGetValue(tag, out var page))
        {
            page = tag switch
            {
                "budget" => new BudgetView(),
                "transactions" => new TransactionsView(),
                "accounts" => new AccountsView(),
                "bills" => new BillsView(),
                "goals" => new GoalsView(),
                "reports" => new ReportsView(),
                "sync" => new SyncView(),
                "settings" => new SettingsView(),
                _ => new BudgetView()
            };
            _pages[tag] = page;
        }
        Host.Content = page;
        (page as IPage)?.Refresh();
    }

    /// <summary>Jump to the transactions page filtered to uncategorised items.</summary>
    public void ShowUncategorised()
    {
        Navigate("transactions");
        if (_pages.TryGetValue("transactions", out var p) && p is TransactionsView tv) tv.ShowUncategorisedOnly();
    }

    private void OnNav(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { Tag: string tag } && IsLoaded) Navigate(tag);
    }

    private void OnAnyInput(object sender, PreProcessInputEventArgs e)
    {
        if (e.StagingItem.Input is MouseEventArgs or KeyboardEventArgs) _lastInput = DateTime.UtcNow;
    }

    private void OnIdleTick(object? sender, EventArgs e)
    {
        int minutes = Session.Data.Settings.AutoLockMinutes;
        if (minutes <= 0) return;
        if (DateTime.UtcNow - _lastInput > TimeSpan.FromMinutes(minutes)) Lock();
    }

    private void OnLock(object sender, RoutedEventArgs e) => Lock();

    public void Lock()
    {
        if (_locking) return;
        _locking = true;
        // Close any open dialogs first.
        foreach (Window w in Application.Current.Windows)
            if (w != this && w.Owner == this) w.Close();
        Session.Save();
        Close();
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _idleTimer.Stop();
        InputManager.Current.PreProcessInput -= OnAnyInput;
        Session.Save();
        Session.End();
        _pages.Clear();
        Current = null;
        if (_locking) Session.ShowUnlock();
        else Application.Current.Shutdown();
    }
}
