using OfflineBudget.Core.Models;
using OfflineBudget.Core.Services;

namespace OfflineBudget.Mobile.Pages;

public sealed class SyncPage : ContentPage
{
#if WIFI_SYNC
    private const bool WifiEdition = true;
    private CancellationTokenSource? _hostCts;
    private readonly Label _wifiStatus = Ui.L("", 14, Ui.Text);
    private readonly Label _wifiCode = Ui.L("", 40, Ui.Accent, bold: true);
    private readonly Button _wifiButton;
#else
    private const bool WifiEdition = false;
#endif

    public SyncPage()
    {
        this.Styled("Sync with PC");
        var stack = new VerticalStackLayout { Padding = new Thickness(14, 10, 14, 40), Spacing = 8 };

        stack.Add(Ui.Button("❓  How to sync", () => _ = Navigation.PushAsync(new HelpPage(SyncHelp.Title, SyncHelp.Text(WifiEdition)))));

        stack.Add(Ui.Section("Sync by file (no network)"));
        stack.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 4,
            Children =
            {
                Ui.L("Merges your PC's copy into this phone. Changes from both are kept.", 13, Ui.Muted),
                Ui.Button("Sync with a file from your PC…", () => _ = SyncFromFile(), primary: true),
                Ui.Button("Save a sync file for your PC…", () => _ = SaveForPc()),
                Ui.L("Copy the saved file to your PC with a USB cable, then use Sync on the PC.", 12, Ui.Muted)
            }
        }));

        stack.Add(Ui.Section("Sync over Wi‑Fi"));
#if WIFI_SYNC
        _wifiButton = Ui.Button("Start Wi‑Fi sync", () => _ = ToggleHost(), primary: true);
        _wifiCode.HorizontalTextAlignment = TextAlignment.Center;
        _wifiCode.IsVisible = false;
        stack.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 6,
            Children =
            {
                Ui.L("The phone waits for your PC on your home Wi‑Fi. Type the address and code shown here into the PC's Sync page.", 13, Ui.Muted),
                _wifiButton, _wifiCode, _wifiStatus
            }
        }));
#else
        stack.Add(Ui.Card(Ui.L("This is the offline edition, which has no network access at all, so Wi‑Fi sync isn't available. Use sync by file above, or install the Wi‑Fi edition on both devices (see How to sync).", 13, Ui.Text), bg: Ui.NeutralBg));
#endif
        Content = new ScrollView { Content = stack };
    }

    /// <summary>Decrypts another copy of the budget: same key if possible, otherwise asks for its password.</summary>
    private async Task<BudgetData?> OpenOther(byte[] bytes)
    {
        var store = Session.Store!;
        if (store.TryDecryptSameKey(bytes, out var data)) return data;
        var f = new FormPage("Password for that file", "Unlock")
            .Info("That copy uses a different password from this phone's budget. Enter its password to merge it. Using the same password on both devices makes syncing quicker.")
            .Password("pw", "Password of the other copy");
        if (!await f.ShowAsync(Navigation)) return null;
        var pw = f.GetPassword("pw");
        try { return await Task.Run(() => EncryptedStore.DecryptWithPassword(bytes, pw)); }
        catch (WrongPasswordException) { await Ui.Alert("Wrong password", "That password doesn't open the file."); return null; }
    }

    private async Task SyncFromFile()
    {
        var file = await Files.PickAsync("Choose the sync file from your PC");
        if (file is null) return;
        try
        {
            var bytes = await Files.ReadAllBytesAsync(file);
            var theirs = await OpenOther(bytes);
            if (theirs is null) return;
            Session.Save(); // stamp our latest changes first
            var report = SyncMerge.Merge(Session.Data, theirs);
            Session.Commit();
            await Ui.Alert("Synced", report + "\n\nIf the PC doesn't have this phone's changes yet, tap “Save a sync file for your PC” and sync it there.");
        }
        catch (DifferentBudgetException ex) { await Ui.Alert("Different budgets", ex.Message); }
        catch (Exception ex) { await Ui.Alert("Couldn't sync", ex.Message); }
    }

    private async Task SaveForPc()
    {
        try
        {
            var bytes = Session.Store!.ExportBytes(Session.Data);
            Session.Save();
            if (await Files.SaveAsync($"budget-sync-{DateTime.Now:yyyy-MM-dd-HHmm}.obudget", "application/octet-stream", bytes))
                await Ui.Alert("Saved", "Now copy it to your PC (USB cable → phone's Download folder) and use Sync → “Sync with a file from your phone…” on the PC.");
        }
        catch (Exception ex) { await Ui.Alert("Couldn't save", ex.Message); }
    }

#if WIFI_SYNC
    private async Task ToggleHost()
    {
        if (_hostCts is not null) { _hostCts.Cancel(); return; }

        var addresses = OfflineBudget.LanSync.LanSyncChannel.LocalAddresses();
        if (addresses.Count == 0)
        {
            await Ui.Alert("Not on Wi‑Fi", "Connect this phone to your home Wi‑Fi first.");
            return;
        }
        var code = OfflineBudget.LanSync.LanSyncChannel.NewCode();
        _hostCts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        _wifiButton.Text = "Stop";
        _wifiCode.Text = code;
        _wifiCode.IsVisible = true;
        _wifiStatus.Text = $"On the PC, enter address {string.Join(" or ", addresses)} and the code above.\n\nWaiting for the other device…";
        DeviceDisplay.Current.KeepScreenOn = true;
        try
        {
            await OfflineBudget.LanSync.LanSyncChannel.HostOnceAsync(code, async incoming =>
            {
                // Merge on the UI thread so the screens don't read half-merged data.
                return await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    var store = Session.Store ?? throw new InvalidOperationException("The phone's budget is locked.");
                    if (!store.TryDecryptSameKey(incoming, out var theirs) || theirs is null)
                        throw new InvalidOperationException("Your phone and PC budgets use different passwords. Sync by file once (it asks for the other password), or set the same password on both.");
                    Session.Save();
                    var report = SyncMerge.Merge(Session.Data, theirs);
                    Session.Commit();
                    _wifiStatus.Text = "Synced: " + report;
                    return store.ExportBytes(Session.Data);
                });
            }, _hostCts.Token);
            _wifiStatus.Text += "\n\n✓ Done. Both devices now match.";
        }
        catch (OperationCanceledException) { _wifiStatus.Text = "Stopped."; }
        catch (Exception ex) { _wifiStatus.Text = "Sync failed: " + ex.Message; }
        finally
        {
            DeviceDisplay.Current.KeepScreenOn = false;
            _hostCts?.Dispose();
            _hostCts = null;
            _wifiButton.Text = "Start Wi‑Fi sync";
            _wifiCode.IsVisible = false;
        }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _hostCts?.Cancel();
    }
#endif
}

/// <summary>Simple scrollable help text page.</summary>
public sealed class HelpPage : ContentPage
{
    public HelpPage(string title, string text)
    {
        this.Styled("How to sync");
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(18, 14, 18, 40),
                Spacing = 10,
                Children = { Ui.L(title, 19, Ui.Text, bold: true), Ui.L(text, 14, Ui.Text) }
            }
        };
    }
}
