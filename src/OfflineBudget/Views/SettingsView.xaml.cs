using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using OfflineBudget.Core.Models;
using OfflineBudget.Core.Services;
using OfflineBudget.Dialogs;

namespace OfflineBudget.Views;

public sealed class RuleRow
{
    public required ImportRule R { get; init; }
    public string Contains => R.Contains;
    public string CategoryText => Session.Data.CategoryName(R.CategoryId);
    public string Rename => R.RenamePayee ?? "";
}

public partial class SettingsView : UserControl, IPage
{
    public SettingsView()
    {
        InitializeComponent();
        for (int d = 1; d <= 28; d++) PayDay.Items.Add(new Combo(d, d == 1 ? "1st (calendar month)" : Ordinal(d)));
        foreach (var m in new[] { 0, 2, 5, 10, 15, 30, 60 }) AutoLock.Items.Add(new Combo(m, m == 0 ? "Never" : $"{m} minutes"));
        foreach (var d in new[] { 3, 5, 7, 10, 14 }) ReminderDays.Items.Add(new Combo(d, $"{d} days"));
    }

    private static string Ordinal(int n) => n + (n % 100 is 11 or 12 or 13 ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" });

    private Window? Owner => Window.GetWindow(this);

    private static void Select(ComboBox cb, int v) =>
        cb.SelectedItem = cb.Items.Cast<Combo>().FirstOrDefault(c => (int)c.Value! == v) ?? cb.Items[0];

    public void Refresh()
    {
        var s = Session.Data.Settings;
        Select(PayDay, s.PayStartDay);
        Select(AutoLock, s.AutoLockMinutes);
        Select(ReminderDays, s.BillReminderDays);
        FilePath.Text = Session.Store?.FilePath ?? "";
        CloudWarning.Text = AppPaths.CloudSyncWarning(FilePath.Text) ?? "";
        RulesGrid.ItemsSource = Session.Data.Rules.Select(r => new RuleRow { R = r }).ToList();
        MappingsList.ItemsSource = Session.Data.CsvMappings.ToList();
        PwMessage.Text = "";
    }

    private void OnSaveSettings(object sender, RoutedEventArgs e)
    {
        var s = Session.Data.Settings;
        s.PayStartDay = (int)((Combo)PayDay.SelectedItem).Value!;
        s.AutoLockMinutes = (int)((Combo)AutoLock.SelectedItem).Value!;
        s.BillReminderDays = (int)((Combo)ReminderDays.SelectedItem).Value!;
        Session.Save();
        FormDialog.Tell(Owner, "Settings saved.");
    }

    private async void OnChangePassword(object sender, RoutedEventArgs e)
    {
        var store = Session.Store;
        if (store is null) return;
        PwMessage.Foreground = Palette.Negative;
        var current = CurrentPw.Password;
        if (!await Task.Run(() => store.VerifyPassword(current))) { PwMessage.Text = "The current password is wrong."; return; }
        var err = EncryptedStore.ValidateNewPassword(NewPw.Password, ConfirmPw.Password);
        if (err is not null) { PwMessage.Text = err; return; }
        var pw = NewPw.Password;
        var data = Session.Data;
        PwMessage.Foreground = Palette.Neutral;
        PwMessage.Text = "Re-encrypting…";
        try
        {
            await Task.Run(() => store.ChangePassword(pw, data));
            // The .bak still uses the OLD password: replace it so the old password unlocks nothing.
            await Task.Run(() => store.Save(data));
            CurrentPw.Clear(); NewPw.Clear(); ConfirmPw.Clear();
            PwMessage.Foreground = Palette.Positive;
            PwMessage.Text = "Password changed. Older backup copies you saved elsewhere still open with the old password.";
        }
        catch (Exception ex)
        {
            PwMessage.Foreground = Palette.Negative;
            PwMessage.Text = "Couldn't change the password: " + ex.Message;
        }
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        var dir = Path.GetDirectoryName(FilePath.Text);
        if (dir is not null && Directory.Exists(dir))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    private void OnBackup(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Filter = "Burrow budget (*.obudget)|*.obudget",
            FileName = $"budget-backup-{DateTime.Today:yyyy-MM-dd}.obudget",
            Title = "Save encrypted backup copy"
        };
        if (dlg.ShowDialog(Owner) != true) return;
        if (string.Equals(Path.GetFullPath(dlg.FileName), Path.GetFullPath(FilePath.Text), StringComparison.OrdinalIgnoreCase))
        {
            FormDialog.Tell(Owner, "Pick a different file from the one you're using.");
            return;
        }
        Session.Store!.ExportCopy(dlg.FileName, Session.Data);
        var warn = AppPaths.CloudSyncWarning(dlg.FileName);
        FormDialog.Tell(Owner, "Backup saved. It opens with your current password." + (warn is null ? "" : "\n\nNote: " + warn));
    }

    private void OnExportCsv(object sender, RoutedEventArgs e)
    {
        if (!FormDialog.Confirm(Owner, "The exported CSV is NOT encrypted. Anyone who can open the file can read your transactions.\n\nContinue?", "Unencrypted export")) return;
        var dlg = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = $"transactions-{DateTime.Today:yyyy-MM-dd}.csv" };
        if (dlg.ShowDialog(Owner) != true) return;

        static string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder("Date,Account,Payee,Category,Memo,Amount\r\n");
        foreach (var t in Session.Data.Transactions.OrderBy(t => t.Date))
        {
            var cat = t.IsTransfer ? "Transfer" : Session.Data.CategoryName(t.CategoryId);
            sb.Append(t.Date.ToString("yyyy-MM-dd")).Append(',')
              .Append(Q(Session.Data.FindAccount(t.AccountId)?.Name ?? "")).Append(',')
              .Append(Q(t.Payee)).Append(',').Append(Q(cat)).Append(',').Append(Q(t.Memo)).Append(',')
              .Append(t.Amount.ToString("0.00", CultureInfo.InvariantCulture)).Append("\r\n");
        }
        File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
        FormDialog.Tell(Owner, $"Exported {Session.Data.Transactions.Count} transactions.");
    }

    // ------------------------------------------------------------------ rules

    private bool EditRule(ImportRule r, string title)
    {
        var f = new FormDialog(title)
            .Text("contains", "Bank description contains", r.Contains, "Not case-sensitive, e.g. TESCO, NETFLIX, TFL")
            .Combo("cat", "Set category to", Session.CategoryChoices(includeIncome: true, includeNone: false), r.CategoryId == Guid.Empty ? null : r.CategoryId)
            .Text("rename", "Rename payee to (optional)", r.RenamePayee ?? "");
        f.Validate = x => x.GetText("contains").Length == 0 ? "Enter some text to match." : x.GetValue("cat") is null ? "Pick a category." : null;
        if (!f.ShowFor(Owner)) return false;
        r.Contains = f.GetText("contains");
        r.CategoryId = f.GetValue<Guid>("cat");
        r.RenamePayee = f.GetText("rename").Length == 0 ? null : f.GetText("rename");
        return true;
    }

    private void OnAddRule(object sender, RoutedEventArgs e)
    {
        var r = new ImportRule();
        if (!EditRule(r, "Add import rule")) return;
        Session.Data.Rules.Add(r);
        Session.Save();
        Refresh();
    }

    private void OnEditRule(object sender, RoutedEventArgs e)
    {
        if (RulesGrid.SelectedItem is not RuleRow row) return;
        if (!EditRule(row.R, "Edit import rule")) return;
        Session.Save();
        Refresh();
    }

    private void OnDeleteRule(object sender, RoutedEventArgs e)
    {
        if (RulesGrid.SelectedItem is not RuleRow row) return;
        Session.Data.Rules.Remove(row.R);
        Session.Save();
        Refresh();
    }

    private void OnApplyRules(object sender, RoutedEventArgs e)
    {
        int n = 0;
        foreach (var t in Session.Data.Transactions.Where(t => t.CategoryId is null && !t.IsTransfer))
        {
            var (cat, payee) = Session.Engine.ApplyRules(t.Payee);
            if (cat is null) continue;
            t.CategoryId = cat;
            t.Payee = payee;
            n++;
        }
        Session.Save();
        FormDialog.Tell(Owner, n == 0 ? "No uncategorised transactions matched a rule." : $"Categorised {n} transaction(s).");
    }

    private void OnDeleteMapping(object sender, RoutedEventArgs e)
    {
        if (MappingsList.SelectedItem is not CsvMapping m) return;
        Session.Data.CsvMappings.Remove(m);
        Session.Save();
        Refresh();
    }
}
