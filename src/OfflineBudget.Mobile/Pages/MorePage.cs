using OfflineBudget.Core.Models;

namespace OfflineBudget.Mobile.Pages;

public sealed class MorePage : ContentPage
{
    public MorePage()
    {
        this.Styled("More");
        var stack = new VerticalStackLayout { Padding = new Thickness(14, 12), Spacing = 10 };
        void Item(string glyph, string title, string sub, Action onTap)
        {
            var row = Ui.Row(new VerticalStackLayout { Spacing = 1, Children = { Ui.L($"{glyph}  {title}", 17, Ui.Text, bold: true), Ui.L(sub, 13, Ui.Muted) } },
                             Ui.L("›", 22, Ui.Muted).With(l => l.VerticalOptions = LayoutOptions.Center));
            var card = Ui.Card(row);
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) => onTap();
            card.GestureRecognizers.Add(tap);
            stack.Add(card);
        }
        Item("🏦", "Accounts", "Balances, add accounts, transfers", () => _ = Navigation.PushAsync(new AccountsPage()));
        Item("📊", "Reports", "Spending by category, income vs spending", () => _ = Navigation.PushAsync(new ReportsPage()));
        Item("🔄", "Sync with PC", "Keep this phone and your PC budget the same", () => _ = Navigation.PushAsync(new SyncPage()));
        Item("📥", "Import bank CSV", "Monzo, Starling, Barclays, Lloyds, Halifax, NatWest, Santander, HSBC or any bank", () => _ = Navigation.PushAsync(new CsvImportPage(null)));
        Item("⚙", "Settings", "Pay day, currency, password, backups, rules", () => _ = Navigation.PushAsync(new SettingsPage()));
        Item("🔒", "Lock now", "Close the budget until you enter your password", Session.Lock);
#if WIFI_SYNC
        stack.Add(Ui.L("● Wi‑Fi sync edition. The app only connects to your PC on your home network, and only while you're syncing. Your budget is AES-256 encrypted on this phone.", 12, Ui.Accent)
            .With(l => l.Margin = new Thickness(4, 10)));
#else
        stack.Add(Ui.L("● Offline only. This app has no internet permission, so Android blocks it from going online. Your budget is AES-256 encrypted on this phone.", 12, Ui.Positive)
            .With(l => l.Margin = new Thickness(4, 10)));
#endif
        Content = new ScrollView { Content = stack };
    }
}

public sealed class AccountVm
{
    public required Account A { get; init; }
    public string Name { get; init; } = "";
    public string Detail { get; init; } = "";
    public string Balance { get; init; } = "";
    public Color BalanceColor { get; init; } = Ui.Text;
}

public sealed class AccountsPage : RefreshingPage
{
    private readonly Label _netWorth = Ui.L("", 24, Ui.Text, bold: true);
    private readonly Label _split = Ui.L("", 13, Ui.Muted);
    private readonly CollectionView _list;

    private static readonly Combo[] Types = Enum.GetValues<AccountType>().Select(t => new Combo(t, Session.AccountTypeLabel(t))).ToArray();

    public AccountsPage() : base("Accounts")
    {
        ToolbarItems.Add(Ui.Tool("+ Add", () => _ = Add()));
        ToolbarItems.Add(Ui.Tool("Transfer between accounts", async () => { if (await TransactionEditor.Transfer(Navigation, null)) Session.Commit(); }, ToolbarItemOrder.Secondary));
        _list = new CollectionView
        {
            SelectionMode = SelectionMode.None,
            Header = new VerticalStackLayout
            {
                Padding = new Thickness(14, 12, 14, 8),
                Children = { Ui.Card(new VerticalStackLayout { Children = { Ui.L("Net worth (open accounts)", 13, Ui.Muted), _netWorth, _split } }) }
            },
            ItemTemplate = new DataTemplate(() =>
            {
                var name = new Label { FontSize = 16, TextColor = Ui.Text };
                name.SetBinding(Label.TextProperty, static (AccountVm v) => v.Name);
                var detail = new Label { FontSize = 12, TextColor = Ui.Muted };
                detail.SetBinding(Label.TextProperty, static (AccountVm v) => v.Detail);
                var bal = new Label { FontSize = 16, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center };
                bal.SetBinding(Label.TextProperty, static (AccountVm v) => v.Balance);
                bal.SetBinding(Label.TextColorProperty, static (AccountVm v) => v.BalanceColor);
                var row = Ui.Row(new VerticalStackLayout { Spacing = 1, Children = { name, detail } }, bal);
                row.Padding = new Thickness(16, 12);
                row.BackgroundColor = Colors.White;
                var tap = new TapGestureRecognizer();
                tap.Tapped += (s, e) => { if ((s as BindableObject)?.BindingContext is AccountVm v) _ = OnTapped(v.A); };
                row.GestureRecognizers.Add(tap);
                return new VerticalStackLayout { Children = { row, new BoxView { HeightRequest = 1, Color = Ui.Line } } };
            }),
            Footer = new VerticalStackLayout
            {
                Padding = new Thickness(16, 12, 16, 30),
                Children = { Ui.L("Credit cards: spending goes into budget categories; paying the card off is a transfer.", 12, Ui.Muted) }
            }
        };
        Content = _list;
    }

    protected override void Refresh()
    {
        var d = Session.Data;
        var rows = d.Accounts.OrderBy(a => a.Closed).ThenBy(a => a.Order).Select(a =>
        {
            var bal = Session.Engine.AccountBalance(a.Id);
            return (a, bal);
        }).ToList();
        _list.ItemsSource = rows.Select(r => new AccountVm
        {
            A = r.a,
            Name = r.a.Name,
            Detail = Session.AccountTypeLabel(r.a.Type) + (r.a.Closed ? " · Closed" : ""),
            Balance = Session.Money(r.bal),
            BalanceColor = Ui.ForAmount(r.bal)
        }).ToList();
        var open = rows.Where(r => !r.a.Closed).ToList();
        _netWorth.Text = Session.Money(open.Sum(r => r.bal));
        _split.Text = $"Cash & savings {Session.Money(open.Where(r => r.a.Type != AccountType.CreditCard).Sum(r => r.bal))} · Cards {Session.Money(open.Where(r => r.a.Type == AccountType.CreditCard).Sum(r => r.bal))}";
    }

    private async Task Add()
    {
        var f = new FormPage("Add account", "Add")
            .Text("name", "Account name", "", "e.g. Monzo, Barclays, Amex")
            .Picker("type", "Type", Types, AccountType.Current)
            .SignedMoney("balance", $"Current balance ({Session.CurrencySymbol})", 0m, "For a credit card, enter what you owe as a negative number.")
            .Date("date", "Balance as of", null);
        f.Validate = x => x.GetText("name").Length == 0 ? "Enter a name." : !x.TryGetMoney("balance", out _) ? "That balance isn't valid." : null;
        if (!await f.ShowAsync(Navigation)) return;
        var a = new Account { Name = f.GetText("name"), Type = f.GetValue<AccountType>("type"), Order = Session.Data.Accounts.Count == 0 ? 0 : Session.Data.Accounts.Max(x => x.Order) + 1 };
        Session.Data.Accounts.Add(a);
        var bal = f.GetMoney("balance");
        if (bal != 0) Session.Engine.AddStartingBalance(a, bal, f.GetDate("date"));
        Session.Commit();
        if (bal > 0) await Ui.Alert("Added", $"{Session.Money(bal)} has gone into Ready to Assign. Head to the Budget tab to give it a job.");
    }

    private async Task OnTapped(Account a)
    {
        var choice = await Ui.Choose(a.Name, "View transactions", "Adjust balance", "Edit", a.Closed ? "Reopen" : "Close account", "Delete");
        switch (choice)
        {
            case "View transactions":
                await Navigation.PopToRootAsync();
                MainTabs.Current?.ShowTransactions(account: a.Id);
                break;
            case "Adjust balance":
            {
                var current = Session.Engine.AccountBalance(a.Id);
                var f = new FormPage($"Adjust {a.Name}", "Adjust")
                    .Info($"The app thinks this account holds {Session.Money(current)}. Enter the real balance from your bank and the difference is recorded as an adjustment.")
                    .SignedMoney("real", $"Real balance ({Session.CurrencySymbol})", current)
                    .Picker("cat", "Record the difference in", Session.CategoryChoices(), SystemIds.Income);
                f.Validate = x => !x.TryGetMoney("real", out _) ? "That amount isn't valid." : null;
                if (!await f.ShowAsync(Navigation)) return;
                var diff = f.GetMoney("real") - current;
                if (diff == 0) return;
                var cat = f.GetValue<Guid>("cat");
                Session.Data.Transactions.Add(new Transaction
                {
                    AccountId = a.Id, Date = DateOnly.FromDateTime(DateTime.Today), Payee = "Balance adjustment",
                    Amount = diff, CategoryId = cat == Guid.Empty ? null : cat
                });
                Session.Commit();
                break;
            }
            case "Edit":
            {
                var f = new FormPage("Edit account").Text("name", "Name", a.Name).Picker("type", "Type", Types, a.Type);
                f.Validate = x => x.GetText("name").Length == 0 ? "Enter a name." : null;
                if (!await f.ShowAsync(Navigation)) return;
                a.Name = f.GetText("name");
                a.Type = f.GetValue<AccountType>("type");
                Session.Commit();
                break;
            }
            case "Close account":
            case "Reopen":
                a.Closed = !a.Closed;
                Session.Commit();
                break;
            case "Delete":
            {
                int n = Session.Data.Transactions.Count(t => t.AccountId == a.Id);
                if (!await Ui.Confirm("Delete account?", n == 0 ? $"Delete {a.Name}?" : $"Delete {a.Name} AND its {n} transactions? Closing it is usually better.", "Delete")) return;
                foreach (var t in Session.Data.Transactions.Where(t => t.AccountId == a.Id).ToList()) Session.Engine.DeleteTransaction(t);
                foreach (var b in Session.Data.Bills.Where(b => b.AccountId == a.Id)) b.AccountId = null;
                Session.Data.Accounts.Remove(a);
                Session.Commit();
                break;
            }
        }
    }
}
