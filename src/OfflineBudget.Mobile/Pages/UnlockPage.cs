using OfflineBudget.Core.Models;
using OfflineBudget.Core.Services;

namespace OfflineBudget.Mobile.Pages;

public sealed class UnlockPage : ContentPage
{
    private readonly Entry _password = new() { IsPassword = true, Placeholder = "Password", BackgroundColor = Colors.White, ReturnType = ReturnType.Go };
    private readonly Button _unlockButton;
    private readonly Label _status = Ui.L("", 14, Ui.Muted);
    private int _failed;

    public UnlockPage()
    {
        this.Styled("Burrow");
        NavigationPage.SetHasNavigationBar(this, false);
        _unlockButton = Ui.Button("Unlock", Unlock, primary: true);
        _password.Completed += (_, _) => Unlock();
        Build();
    }

    private void Build()
    {
        bool exists = File.Exists(Session.BudgetPath);
        var stack = new VerticalStackLayout { Padding = new Thickness(24, 48, 24, 24), Spacing = 10 };

        stack.Add(new Image { Source = "logo.png", HeightRequest = 110, WidthRequest = 110, HorizontalOptions = LayoutOptions.Center });
        stack.Add(Ui.L("Burrow", 26, Ui.Text, bold: true).With(l => l.HorizontalOptions = LayoutOptions.Center));
#if WIFI_SYNC
        const string tagline = "Your budget stays on this phone, encrypted. The app only goes on the network to sync with your PC over home Wi‑Fi.";
#else
        const string tagline = "Your budget stays on this phone, encrypted. This app has no internet access.";
#endif
        stack.Add(Ui.L(tagline, 14, Ui.Muted)
            .With(l => { l.HorizontalTextAlignment = TextAlignment.Center; l.Margin = new Thickness(0, 0, 0, 16); }));

        if (exists)
        {
            if (Fingerprint.IsEnabled && Fingerprint.IsAvailable)
                stack.Add(Ui.Button("👆  Unlock with fingerprint", () => _ = UnlockWithFingerprint(), primary: true));
            stack.Add(_password);
            stack.Add(_unlockButton);
            stack.Add(_status);
            stack.Add(new BoxView { HeightRequest = 1, Color = Ui.Line, Margin = new Thickness(0, 24, 0, 8) });
            stack.Add(Ui.Button("Open a budget file from your PC…", () => _ = ImportFile()));
            stack.Add(Ui.Button("Start a new budget…", () => _ = CreateNew(replacing: true)));
        }
        else
        {
            stack.Add(Ui.Button("Create a new budget", () => _ = CreateNew(replacing: false), primary: true));
            stack.Add(Ui.Button("Open a budget file from your PC…", () => _ = ImportFile()));
            stack.Add(Ui.L("Copy your .obudget file to the phone by USB cable, then open it here. It uses the same password as on your PC.", 13, Ui.Muted)
                .With(l => l.HorizontalTextAlignment = TextAlignment.Center));
        }
        Content = new ScrollView { Content = stack };
    }

    private bool _autoPrompted;

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (!File.Exists(Session.BudgetPath)) return;
        if (!_autoPrompted && Fingerprint.IsEnabled && Fingerprint.IsAvailable)
        {
            _autoPrompted = true;
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(350), () => _ = UnlockWithFingerprint());
        }
        else _password.Focus();
    }

    private async Task UnlockWithFingerprint()
    {
        var (key, error) = await Fingerprint.UnlockAsync();
        if (key is null)
        {
            if (error is not null) { _status.TextColor = Ui.Negative; _status.Text = error; Build(); }
            _password.Focus();
            return;
        }
        _status.TextColor = Ui.Muted;
        _status.Text = "Unlocking…";
        try
        {
            var (store, data) = await Task.Run(() => EncryptedStore.OpenWithKey(Session.BudgetPath, key));
            Open(store, data);
        }
        catch (WrongPasswordException)
        {
            // The budget file was replaced (e.g. opened a copy with another password).
            Fingerprint.Disable();
            Build();
            _status.TextColor = Ui.Negative;
            _status.Text = "This budget needs its password. Fingerprint unlock has been turned off; turn it on again in Settings.";
        }
        catch (Exception ex) { _status.TextColor = Ui.Negative; _status.Text = "Couldn't open the budget: " + ex.Message; }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(key); }
    }

    private async void Unlock()
    {
        if (!_unlockButton.IsEnabled) return;
        var pw = _password.Text ?? "";
        if (pw.Length == 0) { _status.Text = "Enter your password."; return; }
        _unlockButton.IsEnabled = false;
        _status.TextColor = Ui.Muted;
        _status.Text = "Unlocking…";
        try
        {
            if (_failed > 0) await Task.Delay(Math.Min(_failed, 5) * 1000);
            var (store, data) = await Task.Run(() => EncryptedStore.Open(Session.BudgetPath, pw));
            Open(store, data);
        }
        catch (WrongPasswordException ex) { _failed++; _status.TextColor = Ui.Negative; _status.Text = ex.Message; _password.Text = ""; }
        catch (Exception ex) { _status.TextColor = Ui.Negative; _status.Text = "Couldn't open the budget: " + ex.Message; }
        finally { _unlockButton.IsEnabled = true; }
    }

    private static void Open(EncryptedStore store, BudgetData data)
    {
        Session.Start(store, data);
        App.SetRoot(new MainTabs());
    }

    private async Task ImportFile()
    {
        var src = await Files.PickAsync("Choose your .obudget file");
        if (src is null) return;
        if (File.Exists(Session.BudgetPath) &&
            !await Ui.Confirm("Replace budget?", "This replaces the budget on this phone with the file you chose. The current one is kept as a backup copy (budget.obudget.old).", "Replace"))
            return;
        try
        {
            var bytes = await Files.ReadAllBytesAsync(src);
            if (bytes.Length < 8 || System.Text.Encoding.ASCII.GetString(bytes, 0, 8) != "OBUDGET1")
            {
                await Ui.Alert("Not a budget file", "That file isn't an Burrow (.obudget) file.");
                return;
            }
            if (File.Exists(Session.BudgetPath)) File.Copy(Session.BudgetPath, Session.BudgetPath + ".old", overwrite: true);
            await File.WriteAllBytesAsync(Session.BudgetPath, bytes);
            Fingerprint.Disable();
            Build();
            _status.TextColor = Ui.Positive;
            _status.Text = "Budget copied to this phone. Enter its password to unlock.";
        }
        catch (Exception ex) { await Ui.Alert("Couldn't open the file", ex.Message); }
    }

    private async Task CreateNew(bool replacing)
    {
        if (replacing && !await Ui.Confirm("Start a new budget?",
                "The budget on this phone will be replaced by a new, empty one. The current one is kept as a backup copy (budget.obudget.old), which you can't open from the app.", "Continue"))
            return;

        var payDays = Enumerable.Range(1, 28).Select(d => new Combo(d, d == 1 ? "1st (calendar month)" : Ordinal(d)));
        var starters = new[]
        {
            new Combo(BudgetData.StarterSet.UK, "UK starter categories"),
            new Combo(BudgetData.StarterSet.General, "General starter categories"),
            new Combo(BudgetData.StarterSet.Empty, "No categories (I'll add my own)")
        };
        var types = Enum.GetValues<AccountType>().Select(t => new Combo(t, Session.AccountTypeLabel(t)));

        var f = new FormPage("New budget", "Create")
            .Password("pw", "Choose a password (at least 8 characters)")
            .Password("pw2", "Confirm password")
            .Info("There's no password reset. If you forget it, nobody can open the budget, including you. Keep it in a password manager.")
            .Picker("payday", "Which day of the month are you paid?", payDays, 1, "Budget periods start on this day.")
            .Picker("currency", "Currency", Session.Currencies, "en-GB")
            .Picker("starter", "Categories to start with", starters, BudgetData.StarterSet.UK)
            .Text("account", "Your main account", "Current account")
            .Picker("type", "Account type", types, AccountType.Current)
            .SignedMoney("balance", "Its balance right now", 0m, "For a credit card, enter what you owe as a negative number.");
        f.Validate = x =>
            EncryptedStore.ValidateNewPassword(x.GetPassword("pw"), x.GetPassword("pw2")) ??
            (x.GetText("account").Length == 0 ? "Give your account a name." :
             !x.TryGetMoney("balance", out _) ? "The balance isn't a valid amount." : null);
        if (!await f.ShowAsync(Navigation)) return;

        var data = BudgetData.CreateStarter(f.GetValue<int>("payday"), f.GetValue<BudgetData.StarterSet>("starter"));
        data.Settings.Culture = f.GetValue<string>("currency");
        var account = new Account { Name = f.GetText("account"), Type = f.GetValue<AccountType>("type") };
        data.Accounts.Add(account);
        var bal = f.GetMoney("balance");
        if (bal != 0) new BudgetEngine(data).AddStartingBalance(account, bal, DateOnly.FromDateTime(DateTime.Today));

        _status.Text = "Encrypting…";
        try
        {
            if (File.Exists(Session.BudgetPath)) File.Copy(Session.BudgetPath, Session.BudgetPath + ".old", overwrite: true);
            Fingerprint.Disable();
            var pw = f.GetPassword("pw");
            var store = await Task.Run(() => EncryptedStore.Create(Session.BudgetPath, pw, data));
            Open(store, data);
        }
        catch (Exception ex) { await Ui.Alert("Couldn't create the budget", ex.Message); }
    }

    public static string Ordinal(int n) => n + (n % 100 is 11 or 12 or 13 ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" });
}
