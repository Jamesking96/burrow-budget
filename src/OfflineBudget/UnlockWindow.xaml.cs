using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using OfflineBudget.Core.Models;
using OfflineBudget.Core.Services;

namespace OfflineBudget;

public partial class UnlockWindow : Window
{
    private string _path;
    private int _failedAttempts;
    private bool _opened;

    public UnlockWindow()
    {
        InitializeComponent();
        for (int d = 1; d <= 28; d++) PayDayCombo.Items.Add(d);
        PayDayCombo.SelectedItem = 1;
        foreach (AccountType t in Enum.GetValues<AccountType>())
            AccountTypeCombo.Items.Add(new Combo(t, Session.AccountTypeLabel(t)));
        AccountTypeCombo.SelectedIndex = 0;

        _path = AppPaths.LastUsedPath;
        SetPath(_path);
        ShowMode(File.Exists(_path) ? Mode.Unlock : Mode.Create);
        Closed += (_, _) => { if (!_opened) Application.Current.Shutdown(); };
    }

    private enum Mode { Unlock, Create }

    private void ShowMode(Mode m)
    {
        UnlockPanel.Visibility = m == Mode.Unlock ? Visibility.Visible : Visibility.Collapsed;
        CreatePanel.Visibility = m == Mode.Create ? Visibility.Visible : Visibility.Collapsed;
        ErrorText.Visibility = Visibility.Collapsed;
        Dispatcher.BeginInvoke(() => (m == Mode.Unlock ? UnlockPassword : (UIElement)NewPassword).Focus());
    }

    private void SetPath(string path)
    {
        _path = path;
        PathBox.Text = path;
        var warn = AppPaths.CloudSyncWarning(path);
        CloudWarning.Text = warn ?? "";
        CloudWarning.Visibility = warn is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowError(string msg)
    {
        ErrorText.Text = msg;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void SetBusy(string? msg)
    {
        BusyText.Text = msg ?? "";
        BusyText.Visibility = msg is null ? Visibility.Collapsed : Visibility.Visible;
        UnlockButton.IsEnabled = CreateButton.IsEnabled = msg is null;
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var choice = MessageBox.Show(this, "Open an existing budget file?\n\nYes = open existing\nNo = choose where to save a new budget",
            "Budget file", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (choice == MessageBoxResult.Cancel) return;

        if (choice == MessageBoxResult.Yes)
        {
            var dlg = new OpenFileDialog { Filter = "Burrow budget (*.obudget)|*.obudget|All files|*.*", CheckFileExists = true };
            if (dlg.ShowDialog(this) == true) { SetPath(dlg.FileName); ShowMode(Mode.Unlock); }
        }
        else
        {
            var dlg = new SaveFileDialog { Filter = "Burrow budget (*.obudget)|*.obudget", FileName = "budget.obudget", OverwritePrompt = true };
            if (dlg.ShowDialog(this) == true) { SetPath(dlg.FileName); ShowMode(Mode.Create); }
        }
    }

    private void OnSwitchToCreate(object sender, RoutedEventArgs e)
    {
        if (File.Exists(_path))
        {
            var dlg = new SaveFileDialog
            {
                Filter = "Burrow budget (*.obudget)|*.obudget",
                FileName = "budget-new.obudget",
                InitialDirectory = Path.GetDirectoryName(_path),
                OverwritePrompt = true,
                Title = "Where should the new budget be saved?"
            };
            if (dlg.ShowDialog(this) != true) return;
            SetPath(dlg.FileName);
        }
        ShowMode(Mode.Create);
    }

    private void OnSwitchToUnlock(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(_path))
        {
            var dlg = new OpenFileDialog { Filter = "Burrow budget (*.obudget)|*.obudget|All files|*.*", CheckFileExists = true };
            if (dlg.ShowDialog(this) != true) return;
            SetPath(dlg.FileName);
        }
        ShowMode(Mode.Unlock);
    }

    private void OnUnlockKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnUnlock(sender, e);
    }

    private async void OnUnlock(object sender, RoutedEventArgs e)
    {
        if (!UnlockButton.IsEnabled) return;
        var pw = UnlockPassword.Password;
        if (pw.Length == 0) { ShowError("Enter your password."); return; }
        ErrorText.Visibility = Visibility.Collapsed;
        SetBusy("Unlocking…");
        var path = _path;
        try
        {
            // Small growing delay after wrong attempts to slow down guessing.
            if (_failedAttempts > 0) await Task.Delay(Math.Min(_failedAttempts, 5) * 1000);
            var (store, data) = await Task.Run(() => EncryptedStore.Open(path, pw));
            Open(store, data);
        }
        catch (WrongPasswordException ex) { _failedAttempts++; ShowError(ex.Message); UnlockPassword.SelectAll(); UnlockPassword.Focus(); }
        catch (InvalidBudgetFileException ex) { ShowError(ex.Message); }
        catch (Exception ex) { ShowError("Couldn't open the file: " + ex.Message); }
        finally { SetBusy(null); }
    }

    private async void OnCreate(object sender, RoutedEventArgs e)
    {
        var err = EncryptedStore.ValidateNewPassword(NewPassword.Password, ConfirmPassword.Password);
        if (err is not null) { ShowError(err); return; }
        if (!Session.TryParseMoney(StartingBalance.Text, out var balance)) { ShowError("The starting balance isn't a valid amount."); return; }
        if (string.IsNullOrWhiteSpace(AccountName.Text)) { ShowError("Give your account a name."); return; }
        if (File.Exists(_path) &&
            MessageBox.Show(this, $"{_path}\n\nalready exists. Replace it with a new, empty budget?", "Replace budget?",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        int payDay = (int)PayDayCombo.SelectedItem;
        var data = BudgetData.CreateStarter(payDay, StarterCategories.IsChecked == true ? BudgetData.StarterSet.UK : BudgetData.StarterSet.Empty);
        var type = (AccountType)((Combo)AccountTypeCombo.SelectedItem).Value!;
        var account = new Account { Name = AccountName.Text.Trim(), Type = type };
        data.Accounts.Add(account);
        var engine = new BudgetEngine(data);
        if (balance != 0) engine.AddStartingBalance(account, balance, DateOnly.FromDateTime(DateTime.Today));

        ErrorText.Visibility = Visibility.Collapsed;
        SetBusy("Encrypting…");
        var path = _path;
        var pw = NewPassword.Password;
        try
        {
            var store = await Task.Run(() => EncryptedStore.Create(path, pw, data));
            Open(store, data);
        }
        catch (Exception ex) { ShowError("Couldn't create the file: " + ex.Message); }
        finally { SetBusy(null); }
    }

    private void Open(EncryptedStore store, BudgetData data)
    {
        AppPaths.LastUsedPath = store.FilePath;
        Session.Start(store, data);
        _opened = true;
        var main = new MainWindow();
        main.Show();
        Close();
    }
}
