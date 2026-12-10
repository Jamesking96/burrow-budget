using OfflineBudget.Core.Models;

namespace OfflineBudget.Mobile.Pages;

public sealed class TxVm
{
    public required Transaction T { get; init; }
    public string Payee { get; init; } = "";
    public string Detail { get; init; } = "";
    public Color DetailColor { get; init; } = Ui.Muted;
    public string AmountText { get; init; } = "";
    public Color AmountColor { get; init; } = Ui.Text;
}

public sealed class TxDayVm : List<TxVm>
{
    public TxDayVm(string name, IEnumerable<TxVm> items) : base(items) => Name = name;
    public string Name { get; }
}

public sealed class TransactionsPage : RefreshingPage
{
    private readonly SearchBar _search = new() { Placeholder = "Search payee, memo, category or amount", BackgroundColor = Colors.White };
    private readonly Picker _account = new() { Title = "Account", BackgroundColor = Colors.White, ItemDisplayBinding = new Binding(nameof(Combo.Label)) };
    private readonly Switch _uncatOnly = new() { OnColor = Ui.AccentSoft, ThumbColor = Ui.Accent };
    private readonly Label _footer = Ui.L("", 12, Ui.Muted);
    private readonly CollectionView _list;
    private bool _loading;
    private const int MaxShown = 500;

    public TransactionsPage() : base("Transactions")
    {
        ToolbarItems.Add(Ui.Tool("+ Add", () => _ = Add()));
        ToolbarItems.Add(Ui.Tool("📷 Scan", () => _ = Scan()));
        ToolbarItems.Add(Ui.Tool("Transfer between accounts", () => _ = Transfer(), ToolbarItemOrder.Secondary));
        ToolbarItems.Add(Ui.Tool("Import bank CSV…", () => _ = Navigation.PushAsync(new CsvImportPage(SelectedAccount)), ToolbarItemOrder.Secondary));

        _search.TextChanged += (_, _) => { if (!_loading) Reload(); };
        _account.SelectedIndexChanged += (_, _) => { if (!_loading) Reload(); };
        _uncatOnly.Toggled += (_, _) => { if (!_loading) Reload(); };

        var filters = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto) }, ColumnSpacing = 6, Padding = new Thickness(12, 0, 12, 4) };
        filters.Add(_account);
        filters.Add(Ui.L("Needs category", 13, Ui.Muted).With(l => l.VerticalOptions = LayoutOptions.Center), 1);
        filters.Add(_uncatOnly, 2);

        _list = new CollectionView
        {
            IsGrouped = true,
            SelectionMode = SelectionMode.None,
            GroupHeaderTemplate = new DataTemplate(() =>
            {
                var l = new Label { FontSize = 13, FontAttributes = FontAttributes.Bold, TextColor = Ui.Muted, Padding = new Thickness(16, 12, 16, 4) };
                l.SetBinding(Label.TextProperty, static (TxDayVm d) => d.Name);
                return l;
            }),
            ItemTemplate = new DataTemplate(() =>
            {
                var payee = new Label { FontSize = 16, TextColor = Ui.Text, LineBreakMode = LineBreakMode.TailTruncation };
                payee.SetBinding(Label.TextProperty, static (TxVm v) => v.Payee);
                var detail = new Label { FontSize = 12, LineBreakMode = LineBreakMode.TailTruncation };
                detail.SetBinding(Label.TextProperty, static (TxVm v) => v.Detail);
                detail.SetBinding(Label.TextColorProperty, static (TxVm v) => v.DetailColor);
                var amount = new Label { FontSize = 16, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center };
                amount.SetBinding(Label.TextProperty, static (TxVm v) => v.AmountText);
                amount.SetBinding(Label.TextColorProperty, static (TxVm v) => v.AmountColor);
                var row = Ui.Row(new VerticalStackLayout { Spacing = 1, Children = { payee, detail } }, amount);
                row.Padding = new Thickness(16, 10);
                row.BackgroundColor = Colors.White;
                var tap = new TapGestureRecognizer();
                tap.Tapped += (s, e) => { if ((s as BindableObject)?.BindingContext is TxVm v) _ = OnTapped(v.T); };
                row.GestureRecognizers.Add(tap);
                return new VerticalStackLayout { Children = { row, new BoxView { HeightRequest = 1, Color = Ui.Line } } };
            }),
            EmptyView = new VerticalStackLayout
            {
                Padding = new Thickness(24, 40),
                Children = { Ui.L("No transactions here yet. Tap “+ Add”, or import a CSV from your bank (⋮ menu).", 15, Ui.Muted).With(l => l.HorizontalTextAlignment = TextAlignment.Center) }
            },
            Footer = new VerticalStackLayout { Padding = new Thickness(16, 10, 16, 30), Children = { _footer } }
        };

        var grid = new Grid { RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star) } };
        grid.Add(_search);
        grid.Add(filters, 0, 1);
        grid.Add(_list, 0, 2);
        Content = grid;
    }

    private Guid? SelectedAccount => (_account.SelectedItem as Combo)?.Value as Guid?;

    public void ApplyFilter(bool uncategorisedOnly, Guid? account)
    {
        _loading = true;
        _uncatOnly.IsToggled = uncategorisedOnly;
        _search.Text = "";
        FillAccounts(account);
        _loading = false;
        Reload();
    }

    private void FillAccounts(Guid? select)
    {
        var items = new List<Combo> { new(null, "All accounts") };
        items.AddRange(Session.AccountChoices(includeClosed: true));
        _account.ItemsSource = items;
        _account.SelectedItem = items.FirstOrDefault(c => Equals(c.Value, select)) ?? items[0];
    }

    protected override void Refresh()
    {
        _loading = true;
        FillAccounts(SelectedAccount);
        _loading = false;
        Reload();
    }

    private void Reload()
    {
        if (!Session.IsOpen) return;
        var d = Session.Data;
        IEnumerable<Transaction> q = d.Transactions;
        if (SelectedAccount is { } acc) q = q.Where(t => t.AccountId == acc);
        if (_uncatOnly.IsToggled) q = q.Where(t => !t.IsTransfer && t.CategoryId is null);
        var search = (_search.Text ?? "").Trim();
        if (search.Length > 0)
            q = q.Where(t => t.Payee.Contains(search, StringComparison.OrdinalIgnoreCase)
                             || t.Memo.Contains(search, StringComparison.OrdinalIgnoreCase)
                             || d.CategoryName(t.CategoryId).Contains(search, StringComparison.OrdinalIgnoreCase)
                             || t.Amount.ToString("0.00").Contains(search));

        var all = q.OrderByDescending(t => t.Date).ThenByDescending(t => t.Amount).ToList();
        var shown = all.Take(MaxShown).ToList();
        bool multiAccount = SelectedAccount is null && d.Accounts.Count > 1;

        var groups = shown.GroupBy(t => t.Date).Select(g => new TxDayVm(Session.DateLong(g.Key), g.Select(t =>
        {
            string cat = t.IsTransfer ? $"Transfer · {d.FindAccount(t.TransferAccountId)?.Name}" :
                         t.CategoryId is null ? "Needs a category" : d.CategoryName(t.CategoryId);
            var parts = new List<string> { cat };
            if (multiAccount && !t.IsTransfer) parts.Add(d.FindAccount(t.AccountId)?.Name ?? "");
            if (t.Memo.Length > 0) parts.Add(t.Memo);
            return new TxVm
            {
                T = t,
                Payee = t.Payee,
                Detail = string.Join(" · ", parts),
                DetailColor = !t.IsTransfer && t.CategoryId is null ? Color.FromArgb("#B45309") : Ui.Muted,
                AmountText = Session.Money(t.Amount),
                AmountColor = t.Amount < 0 ? Ui.Text : Ui.Positive
            };
        }))).ToList();
        _list.ItemsSource = groups;

        decimal inflow = all.Where(t => t.Amount > 0).Sum(t => t.Amount), outflow = all.Where(t => t.Amount < 0).Sum(t => t.Amount);
        _footer.Text = $"{all.Count} transactions · In {Session.Money(inflow)} · Out {Session.Money(-outflow)}" +
                       (all.Count > MaxShown ? $"\nShowing the latest {MaxShown}. Search or filter to find older ones." : "");
    }

    private async Task Add()
    {
        if (await TransactionEditor.Add(Navigation, SelectedAccount)) Session.Commit();
    }

    private async Task Scan()
    {
        if (await ReceiptScan.Start(Navigation, SelectedAccount)) Session.Commit();
    }

    private async Task Transfer()
    {
        if (await TransactionEditor.Transfer(Navigation, SelectedAccount)) Session.Commit();
    }

    private async Task OnTapped(Transaction t)
    {
        if (t.IsTransfer)
        {
            var c = await Ui.Choose(t.Payee, "Edit transfer", "Delete transfer");
            if (c == "Edit transfer" && await TransactionEditor.EditTransfer(Navigation, t)) Session.Commit();
            if (c == "Delete transfer" && await Ui.Confirm("Delete transfer?", "Both sides of the transfer are deleted.", "Delete"))
            {
                Session.Engine.DeleteTransaction(t);
                Session.Commit();
            }
            return;
        }

        var choice = await Ui.Choose($"{t.Payee}  {Session.Money(t.Amount)}", "Set category", "Edit", "Delete");
        switch (choice)
        {
            case "Set category":
            {
                var pick = await Ui.Pick(Navigation, "Category", Session.CategoryChoices());
                if (pick is null) return;
                var id = (Guid)pick.Value!;
                t.CategoryId = id == Guid.Empty ? null : id;
                if (t.CategoryId is { } cid && await Ui.Confirm("Remember this?",
                        $"Always put imported transactions containing “{t.Payee}” into {pick.Label}?", "Yes, add a rule", "Just this once"))
                {
                    Session.Data.Rules.RemoveAll(r => r.Contains.Equals(t.Payee, StringComparison.OrdinalIgnoreCase));
                    Session.Data.Rules.Insert(0, new ImportRule { Contains = t.Payee, CategoryId = cid });
                }
                Session.Commit();
                break;
            }
            case "Edit":
                if (await TransactionEditor.Edit(Navigation, t)) Session.Commit();
                break;
            case "Delete":
                if (await Ui.Confirm("Delete?", $"Delete “{t.Payee}” ({Session.Money(t.Amount)}) on {Session.Date(t.Date)}?", "Delete"))
                {
                    Session.Engine.DeleteTransaction(t);
                    Session.Commit();
                }
                break;
        }
    }
}

public static class TransactionEditor
{
    private static readonly Combo[] Directions = { new("out", "Money out (spending)"), new("in", "Money in (income / refund)") };

    public static async Task<bool> Add(INavigation nav, Guid? defaultAccount)
    {
        if (!Session.Data.Accounts.Any(a => !a.Closed)) { await Ui.Alert("No accounts", "Add an account first (More → Accounts)."); return false; }
        var t = new Transaction { Date = DateOnly.FromDateTime(DateTime.Today), AccountId = defaultAccount ?? Session.Data.Accounts.First(a => !a.Closed).Id };
        if (!await ShowEditor(nav, t, "Add transaction")) return false;
        Session.Data.Transactions.Add(t);
        return true;
    }

    public static Task<bool> Edit(INavigation nav, Transaction t) => ShowEditor(nav, t, "Edit transaction");

    private static async Task<bool> ShowEditor(INavigation nav, Transaction t, string title)
    {
        var f = new FormPage(title)
            .Picker("dir", "Type", Directions, t.Amount > 0 ? "in" : "out")
            .Money("amount", $"Amount ({Session.CurrencySymbol})", t.Amount == 0 ? null : Math.Abs(t.Amount))
            .Text("payee", "Payee", t.Payee)
            .Picker("cat", "Category", Session.CategoryChoices(), t.CategoryId ?? Guid.Empty, "Income goes to Ready to Assign. Refunds can go back to the category you spent from.")
            .Picker("account", "Account", Session.AccountChoices(includeClosed: true), t.AccountId)
            .Date("date", "Date", t.Date)
            .Text("memo", "Memo (optional)", t.Memo);
        f.Validate = x =>
            x.GetText("payee").Length == 0 ? "Enter a payee." :
            !x.TryGetMoney("amount", out var a) || a == 0 ? "Enter an amount." : null;
        if (!await f.ShowAsync(nav)) return false;

        var amount = Math.Abs(f.GetMoney("amount"));
        t.Amount = f.GetValue<string>("dir") == "in" ? amount : -amount;
        t.Payee = f.GetText("payee");
        var cat = f.GetValue<Guid>("cat");
        t.CategoryId = cat == Guid.Empty ? null : cat;
        t.AccountId = f.GetValue<Guid>("account");
        t.Date = f.GetDate("date");
        t.Memo = f.GetText("memo");
        return true;
    }

    public static async Task<bool> Transfer(INavigation nav, Guid? from)
    {
        var accounts = Session.AccountChoices().ToList();
        if (accounts.Count < 2) { await Ui.Alert("Need two accounts", "Add another account first (More → Accounts)."); return false; }
        var fromId = from ?? (Guid)accounts[0].Value!;
        var toId = (Guid)accounts.First(a => !Equals(a.Value, fromId)).Value!;
        var f = new FormPage("Transfer", "Transfer")
            .Info("Moves money between your own accounts without changing your budget. Paying off a credit card is a transfer.")
            .Picker("from", "From", accounts, fromId)
            .Picker("to", "To", accounts, toId)
            .Money("amount", $"Amount ({Session.CurrencySymbol})")
            .Date("date", "Date", null)
            .Text("memo", "Memo (optional)");
        f.Validate = x =>
            Equals(x.GetValue("from"), x.GetValue("to")) ? "Choose two different accounts." :
            !x.TryGetMoney("amount", out var a) || a == 0 ? "Enter an amount." : null;
        if (!await f.ShowAsync(nav)) return false;
        Session.Engine.CreateTransfer(f.GetValue<Guid>("from"), f.GetValue<Guid>("to"), f.GetMoney("amount"), f.GetDate("date"), f.GetText("memo"));
        return true;
    }

    public static async Task<bool> EditTransfer(INavigation nav, Transaction t)
    {
        var pair = Session.Data.Transactions.FirstOrDefault(x => x.Id == t.TransferPairId);
        var f = new FormPage("Edit transfer")
            .Info(t.Payee)
            .Money("amount", $"Amount ({Session.CurrencySymbol})", Math.Abs(t.Amount))
            .Date("date", "Date", t.Date)
            .Text("memo", "Memo", t.Memo);
        f.Validate = x => !x.TryGetMoney("amount", out var a) || a == 0 ? "Enter an amount." : null;
        if (!await f.ShowAsync(nav)) return false;
        var amount = Math.Abs(f.GetMoney("amount"));
        foreach (var x in new[] { t, pair })
        {
            if (x is null) continue;
            x.Amount = x.Amount < 0 ? -amount : amount;
            x.Date = f.GetDate("date");
            x.Memo = f.GetText("memo");
        }
        return true;
    }
}
