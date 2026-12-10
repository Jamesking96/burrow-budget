using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using OfflineBudget.Core.Models;
using OfflineBudget.Core.Services;
using OfflineBudget.Dialogs;

namespace OfflineBudget.Views;

public partial class SyncView : UserControl, IPage
{
#if WIFI_SYNC
    private const bool WifiEdition = true;
#else
    private const bool WifiEdition = false;
#endif

    public SyncView()
    {
        InitializeComponent();
        if (!WifiEdition)
        {
            WifiPanel.Visibility = Visibility.Collapsed;
            WifiUnavailable.Visibility = Visibility.Visible;
        }
    }

    private Window? Owner => Window.GetWindow(this);

    public void Refresh() { }

    private void OnHelp(object sender, RoutedEventArgs e) => FormDialog.ShowText(Owner, SyncHelp.Title, SyncHelp.Text(WifiEdition));

    /// <summary>Decrypts another copy: same key if possible, otherwise asks for that copy's password.</summary>
    private BudgetData? OpenOther(byte[] bytes)
    {
        var store = Session.Store!;
        if (store.TryDecryptSameKey(bytes, out var data)) return data;
        var f = new FormDialog("Password for that file", "Unlock")
            .Info("That copy uses a different password from this budget. Enter its password to merge it.\nUsing the same password on both devices makes syncing quicker.")
            .Password("pw", "Password of the other copy");
        if (!f.ShowFor(Owner)) return null;
        try { return EncryptedStore.DecryptWithPassword(bytes, f.GetPassword("pw")); }
        catch (WrongPasswordException) { FormDialog.Warn(Owner, "That password doesn't open the file."); return null; }
    }

    private void OnSyncFromFile(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Burrow budget (*.obudget)|*.obudget|All files|*.*", Title = "Choose the sync file from your phone" };
        if (dlg.ShowDialog(Owner) != true) return;
        try
        {
            var bytes = File.ReadAllBytes(dlg.FileName);
            if (string.Equals(Path.GetFullPath(dlg.FileName), Path.GetFullPath(Session.Store!.FilePath), StringComparison.OrdinalIgnoreCase))
            {
                FormDialog.Tell(Owner, "That's this PC's own budget file. Pick the file you copied from your phone.");
                return;
            }
            var theirs = OpenOther(bytes);
            if (theirs is null) return;
            Session.Save(); // stamp our latest edits first
            var report = SyncMerge.Merge(Session.Data, theirs);
            Session.Save();
            FileStatus.Foreground = Palette.Positive;
            FileStatus.Text = "✓ Merged: " + report;
            if (FormDialog.Confirm(Owner, $"Merged the phone's changes into this PC.\n\n{report}\n\nNow save a sync file to send this PC's changes back to the phone?", "Synced"))
                OnSaveForPhone(sender, e);
        }
        catch (DifferentBudgetException ex) { FormDialog.Warn(Owner, ex.Message, "Different budgets"); }
        catch (InvalidBudgetFileException ex) { FormDialog.Warn(Owner, ex.Message); }
        catch (Exception ex) { FormDialog.Warn(Owner, "Couldn't sync: " + ex.Message); }
    }

    private void OnSaveForPhone(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Filter = "Burrow budget (*.obudget)|*.obudget",
            FileName = $"budget-sync-{DateTime.Now:yyyy-MM-dd-HHmm}.obudget",
            Title = "Save a sync file for your phone"
        };
        if (dlg.ShowDialog(Owner) != true) return;
        if (string.Equals(Path.GetFullPath(dlg.FileName), Path.GetFullPath(Session.Store!.FilePath), StringComparison.OrdinalIgnoreCase))
        {
            FormDialog.Tell(Owner, "Pick a different file from the one this PC uses.");
            return;
        }
        Session.Store.ExportCopy(dlg.FileName, Session.Data);
        FileStatus.Foreground = Palette.Positive;
        FileStatus.Text = $"✓ Saved {Path.GetFileName(dlg.FileName)}. Copy it to the phone's Download folder, then on the phone: More → Sync → “Sync with a file from your PC…”.";
    }

    private async void OnWifiSync(object sender, RoutedEventArgs e)
    {
#if WIFI_SYNC
        if (!System.Net.IPAddress.TryParse(WifiAddress.Text.Trim(), out var ip)) { WifiStatus.Foreground = Palette.Negative; WifiStatus.Text = "Type the address the phone shows, like 192.168.1.23."; return; }
        var code = WifiCode.Text.Trim();
        if (code.Length != 6 || !code.All(char.IsDigit)) { WifiStatus.Foreground = Palette.Negative; WifiStatus.Text = "Type the 6-digit code the phone shows."; return; }

        WifiButton.IsEnabled = false;
        WifiStatus.Foreground = Palette.Neutral;
        WifiStatus.Text = "Connecting to the phone…";
        try
        {
            var store = Session.Store!;
            var mine = store.ExportBytes(Session.Data);
            Session.Save();
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var reply = await OfflineBudget.LanSync.LanSyncChannel.JoinAsync(ip, code, mine, cts.Token);
            if (!store.TryDecryptSameKey(reply, out var theirs) || theirs is null)
                throw new InvalidOperationException("The phone's budget uses a different password. Sync by file once, or set the same password on both.");
            var report = SyncMerge.Merge(Session.Data, theirs);
            Session.Save();
            WifiStatus.Foreground = Palette.Positive;
            WifiStatus.Text = "✓ Synced. Both devices now match. " + report;
            WifiCode.Text = "";
        }
        catch (Exception ex)
        {
            WifiStatus.Foreground = Palette.Negative;
            WifiStatus.Text = ex.Message;
        }
        finally { WifiButton.IsEnabled = true; }
#else
        await Task.CompletedTask;
#endif
    }
}
