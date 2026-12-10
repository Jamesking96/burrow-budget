using System.Globalization;
using System.Text;
using OfflineBudget.Core.Models;
using OfflineBudget.Core.Services;

namespace OfflineBudget.Mobile.Pages;

public sealed class SettingsPage : ContentPage
{
    private readonly Picker _payDay = MakePicker("Pay day");
    private readonly Picker _currency = MakePicker("Currency");
    private readonly Picker _autoLock = MakePicker("Lock after");
    private readonly Picker _reminder = MakePicker("Bill reminders");
    private readonly Switch _hideContent = new() { OnColor = Ui.AccentSoft, ThumbColor = Ui.Accent };
    private readonly Switch _fingerprint = new() { OnColor = Ui.AccentSoft, ThumbColor = Ui.Accent };
    private bool _settingFingerprint;
    private readonly VerticalStackLayout _rules = new() { Spacing = 0 };

    public SettingsPage()
    {
        this.Styled("Settings");
        _payDay.ItemsSource = Enumerable.Range(1, 28).Select(d => new Combo(d, d == 1 ? "1st (calendar month)" : UnlockPage.Ordinal(d))).ToList();
        _currency.ItemsSource = Session.Currencies.ToList();
        _autoLock.ItemsSource = new List<Combo> { new(1, "1 minute"), new(2, "2 minutes"), new(5, "5 minutes"), new(10, "10 minutes"), new(30, "30 minutes"), new(0, "Never") };
        _reminder.ItemsSource = new List<Combo> { new(3, "3 days ahead"), new(5, "5 days ahead"), new(7, "7 days ahead"), new(14, "14 days ahead") };

        var s = Session.Data.Settings;
        Select(_payDay, s.PayStartDay);
        Select(_currency, s.Culture);
        Select(_autoLock, s.AutoLockMinutes);
        Select(_reminder, s.BillReminderDays);
        _hideContent.IsToggled = Preferences.Default.Get(MainActivity.HideContentKey, true);

        _payDay.SelectedIndexChanged += (_, _) => Apply(x => x.PayStartDay = (int)Value(_payDay)!);
        _currency.SelectedIndexChanged += (_, _) => Apply(x => x.Culture = (string)Value(_currency)!);
        _autoLock.SelectedIndexChanged += (_, _) => Apply(x => x.AutoLockMinutes = (int)Value(_autoLock)!);
        _reminder.SelectedIndexChanged += (_, _) => Apply(x => x.BillReminderDays = (int)Value(_reminder)!);
        _fingerprint.IsToggled = Fingerprint.IsEnabled;
        _fingerprint.Toggled += async (_, e) =>
        {
            if (_settingFingerprint) return;
            if (e.Value)
            {
                var store = Session.Store;
                string? err = store is null ? "Budget is locked." : await Fingerprint.EnableAsync(store.CopyKey());
                if (err is not null)
                {
                    _settingFingerprint = true; _fingerprint.IsToggled = false; _settingFingerprint = false;
                    await Ui.Alert("Fingerprint unlock", err);
                }
            }
            else Fingerprint.Disable();
        };
        _hideContent.Toggled += (_, e) =>
        {
            Preferences.Default.Set(MainActivity.HideContentKey, e.Value);
            MainActivity.Instance?.ApplyPrivacyFlag();
        };

        var stack = new VerticalStackLayout { Padding = new Thickness(14, 6, 14, 40), Spacing = 6 };
        stack.Add(Ui.Section("Budget"));
        stack.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 4,
            Children =
            {
                Labelled("Pay day (when each budget period starts)", _payDay),
                Labelled("Currency", _currency),
                Labelled("Remind me about bills", _reminder)
            }
        }));

        stack.Add(Ui.Section("Privacy & security"));
        stack.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                Labelled("Lock when I leave the app for", _autoLock),
                Ui.Row(Ui.L("👆 Unlock with fingerprint", 15).With(l => l.VerticalOptions = LayoutOptions.Center), _fingerprint)
                    .With(r => r.IsVisible = Fingerprint.IsAvailable),
                Ui.L(Fingerprint.IsAvailable
                        ? "Your password still works too. Adding a new fingerprint to the phone turns this off for safety."
                        : "Fingerprint unlock needs a fingerprint set up in your phone's settings.", 12, Ui.Muted),
                Ui.Row(Ui.L("Hide in recent apps & block screenshots", 15).With(l => l.VerticalOptions = LayoutOptions.Center), _hideContent),
                Ui.Button("Change password", () => _ = ChangePassword())
            }
        }));

        stack.Add(Ui.Section("Your data"));
        stack.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 4,
            Children =
            {
                Ui.L("Saved automatically after every change, encrypted, in this app's private storage. It's excluded from Google backups.", 13, Ui.Muted),
                Ui.Button("Save an encrypted copy…", () => _ = SaveCopy()),
                Ui.L("Use this to move your budget to your PC (copy it over USB) or keep a backup. It opens with the same password.", 12, Ui.Muted),
                Ui.Button("Export transactions as CSV (not encrypted)…", () => _ = ExportCsv())
            }
        }));

        stack.Add(Ui.Section("Import rules"));
        stack.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 4,
            Children =
            {
                Ui.L("When an imported bank description contains the text, its category is set automatically. Tap a rule to remove it.", 13, Ui.Muted),
                _rules,
                Ui.Button("+ Add rule", () => _ = AddRule())
            }
        }));

        stack.Add(Ui.Section("About"));
#if WIFI_SYNC
        const string networkNote = "Wi‑Fi sync edition: the app may use your home network, and only while you're syncing with your PC. It never connects to the internet. ";
#else
        const string networkNote = "No internet permission: Android itself stops this app going online. ";
#endif
        stack.Add(Ui.Card(Ui.L(
            "Burrow 1.0\n\n" + networkNote + "No ads, no analytics, no accounts. " +
            "Your budget is encrypted with AES-256-GCM using a key derived from your password (PBKDF2-SHA256, 600,000 rounds). " +
            "Your password is never stored, and it can't be recovered.", 13, Ui.Text)));
        Content = new ScrollView { Content = stack };
        BuildRules();
    }

    private static Picker MakePicker(string title) => new() { Title = title, BackgroundColor = Colors.White, ItemDisplayBinding = new Binding(nameof(Combo.Label)) };
    private static object? Value(Picker p) => (p.SelectedItem as Combo)?.Value;
    private static void Select(Picker p, object v) => p.SelectedItem = ((List<Combo>)p.ItemsSource).FirstOrDefault(c => Equals(c.Value, v)) ?? ((List<Combo>)p.ItemsSource)[0];
    private static View Labelled(string label, View v) => new VerticalStackLayout { Spacing = 2, Children = { Ui.L(label, 13, Ui.Muted), v } };

    private static void Apply(Action<Settings> change)
    {
        change(Session.Data.Settings);
        Session.Commit();
    }

    private void BuildRules()
    {
        _rules.Clear();
        if (Session.Data.Rules.Count == 0) _rules.Add(Ui.L("No rules yet.", 13, Ui.Muted).With(l => l.Margin = new Thickness(0, 6)));
        foreach (var r in Session.Data.Rules)
        {
            var row = Ui.Row(new VerticalStackLayout { Children = { Ui.L($"“{r.Contains}”", 14, Ui.Text, bold: true), Ui.L("→ " + Session.Data.CategoryName(r.CategoryId), 13, Ui.Muted) } },
                             Ui.L("✕", 16, Ui.Negative).With(l => l.VerticalOptions = LayoutOptions.Center));
            row.Padding = new Thickness(0, 8);
            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, _) =>
            {
                if (!await Ui.Confirm("Remove rule?", $"Stop auto-categorising “{r.Contains}”?", "Remove")) return;
                Session.Data.Rules.Remove(r);
                Session.Commit();
                BuildRules();
            };
            row.GestureRecognizers.Add(tap);
            _rules.Add(row);
        }
    }

    private async Task AddRule()
    {
        var f = new FormPage("Add rule", "Add")
            .Text("contains", "Bank description contains", "", "Not case-sensitive, e.g. TESCO, NETFLIX, TFL")
            .Picker("cat", "Set category to", Session.CategoryChoices(includeNone: false))
            .Text("rename", "Rename payee to (optional)");
        f.Validate = x => x.GetText("contains").Length == 0 ? "Enter some text to match." : null;
        if (!await f.ShowAsync(Navigation)) return;
        Session.Data.Rules.Add(new ImportRule
        {
            Contains = f.GetText("contains"),
            CategoryId = f.GetValue<Guid>("cat"),
            RenamePayee = f.GetText("rename").Length == 0 ? null : f.GetText("rename")
        });
        Session.Commit();
        BuildRules();
    }

    private async Task ChangePassword()
    {
        var store = Session.Store;
        if (store is null) return;
        var f = new FormPage("Change password", "Change")
            .Password("current", "Current password")
            .Password("new", "New password (at least 8 characters)")
            .Password("confirm", "Confirm new password");
        f.Validate = x => EncryptedStore.ValidateNewPassword(x.GetPassword("new"), x.GetPassword("confirm"));
        if (!await f.ShowAsync(Navigation)) return;
        var current = f.GetPassword("current");
        if (!await Task.Run(() => store.VerifyPassword(current))) { await Ui.Alert("Wrong password", "The current password is wrong. Nothing was changed."); return; }
        var pw = f.GetPassword("new");
        var data = Session.Data;
        await Task.Run(() => { store.ChangePassword(pw, data); store.Save(data); }); // second save replaces the .bak that used the old password
        bool hadFingerprint = Fingerprint.IsEnabled;
        Fingerprint.Disable(); // it was tied to the old password's key
        _settingFingerprint = true; _fingerprint.IsToggled = false; _settingFingerprint = false;
        await Ui.Alert("Password changed", "Copies you saved elsewhere earlier still open with the old password. To keep syncing, change the password on your PC too (or sync by file, which asks for it)." +
            (hadFingerprint ? "\n\nFingerprint unlock was turned off. Turn it back on to use it with the new password." : ""));
    }

    private async Task SaveCopy()
    {
        var store = Session.Store;
        if (store is null) return;
        var tmp = Path.Combine(FileSystem.CacheDirectory, "export.obudget");
        try
        {
            store.ExportCopy(tmp, Session.Data);
            var bytes = await File.ReadAllBytesAsync(tmp);
            if (await Files.SaveAsync($"budget-{DateTime.Today:yyyy-MM-dd}.obudget", "application/octet-stream", bytes))
                await Ui.Alert("Saved", "Encrypted copy saved. It opens with your current password.");
        }
        catch (Exception ex) { await Ui.Alert("Couldn't save", ex.Message); }
        finally { try { File.Delete(tmp); } catch { } }
    }

    private async Task ExportCsv()
    {
        if (!await Ui.Confirm("Not encrypted", "The CSV is NOT encrypted. Anyone who can open the file can read your transactions. Continue?", "Continue")) return;
        static string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        var d = Session.Data;
        var sb = new StringBuilder("Date,Account,Payee,Category,Memo,Amount\r\n");
        foreach (var t in d.Transactions.OrderBy(t => t.Date))
        {
            var cat = t.IsTransfer ? "Transfer" : d.CategoryName(t.CategoryId);
            sb.Append(t.Date.ToString("yyyy-MM-dd")).Append(',').Append(Q(d.FindAccount(t.AccountId)?.Name ?? "")).Append(',')
              .Append(Q(t.Payee)).Append(',').Append(Q(cat)).Append(',').Append(Q(t.Memo)).Append(',')
              .Append(t.Amount.ToString("0.00", CultureInfo.InvariantCulture)).Append("\r\n");
        }
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
        if (await Files.SaveAsync($"transactions-{DateTime.Today:yyyy-MM-dd}.csv", "text/csv", bytes))
            await Ui.Alert("Exported", $"Exported {d.Transactions.Count} transactions.");
    }
}
