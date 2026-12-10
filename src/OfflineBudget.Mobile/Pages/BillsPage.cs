using OfflineBudget.Core.Models;

namespace OfflineBudget.Mobile.Pages;

public sealed class BillVm
{
    public required RecurringBill B { get; init; }
    public string Name { get; init; } = "";
    public string Detail { get; init; } = "";
    public string AmountText { get; init; } = "";
    public string When { get; init; } = "";
    public Color WhenBg { get; init; } = Ui.NeutralBg;
}

public sealed class BillsPage : RefreshingPage
{
    private readonly Label _monthly = Ui.L("", 13, Ui.Muted);
    private readonly CollectionView _list;

    private static readonly Combo[] Frequencies = Enum.GetValues<Frequency>().Select(f => new Combo(f, Session.FrequencyLabel(f))).ToArray();
    private static readonly Combo[] Kinds = { new(false, "Bill (rent, energy, phone…)"), new(true, "Subscription (streaming, gym, apps…)") };

    public BillsPage() : base("Bills & subscriptions")
    {
        ToolbarItems.Add(Ui.Tool("+ Add", () => _ = Add()));
        _list = new CollectionView
        {
            SelectionMode = SelectionMode.None,
            Header = new VerticalStackLayout { Padding = new Thickness(14, 12, 14, 8), Children = { Ui.Card(_monthly) } },
            ItemTemplate = new DataTemplate(() =>
            {
                var name = new Label { FontSize = 16, TextColor = Ui.Text };
                name.SetBinding(Label.TextProperty, static (BillVm v) => v.Name);
                var detail = new Label { FontSize = 12, TextColor = Ui.Muted };
                detail.SetBinding(Label.TextProperty, static (BillVm v) => v.Detail);
                var amount = new Label { FontSize = 16, FontAttributes = FontAttributes.Bold, TextColor = Ui.Text, HorizontalOptions = LayoutOptions.End };
                amount.SetBinding(Label.TextProperty, static (BillVm v) => v.AmountText);
                var whenText = new Label { FontSize = 12, TextColor = Ui.Text };
                whenText.SetBinding(Label.TextProperty, static (BillVm v) => v.When);
                var when = new Border { Content = whenText, Padding = new Thickness(8, 2), StrokeThickness = 0, HorizontalOptions = LayoutOptions.End,
                    StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 } };
                when.SetBinding(BackgroundColorProperty, static (BillVm v) => v.WhenBg);
                var row = Ui.Row(new VerticalStackLayout { Spacing = 1, Children = { name, detail } },
                                 new VerticalStackLayout { Spacing = 3, Children = { amount, when } });
                row.Padding = new Thickness(16, 10);
                row.BackgroundColor = Colors.White;
                var tap = new TapGestureRecognizer();
                tap.Tapped += (s, e) => { if ((s as BindableObject)?.BindingContext is BillVm v) _ = OnTapped(v.B); };
                row.GestureRecognizers.Add(tap);
                return new VerticalStackLayout { Children = { row, new BoxView { HeightRequest = 1, Color = Ui.Line } } };
            }),
            EmptyView = new VerticalStackLayout
            {
                Padding = new Thickness(24, 40),
                Children = { Ui.L("No bills yet. Add rent, council tax, energy, phone, streaming… and you'll get reminders when they're due.", 15, Ui.Muted).With(l => l.HorizontalTextAlignment = TextAlignment.Center) }
            },
            Footer = new VerticalStackLayout
            {
                Padding = new Thickness(16, 12, 16, 30),
                Children = { Ui.L("Already imported a payment from your bank? Use “Skip” instead of “Mark paid” so it isn't counted twice.", 12, Ui.Muted) }
            }
        };
        Content = _list;
    }

    protected override void Refresh()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        int remind = Session.Data.Settings.BillReminderDays;
        var bills = Session.Data.Bills;
        _list.ItemsSource = bills.OrderBy(b => !b.Active).ThenBy(b => b.NextDue).Select(b =>
        {
            int days = b.NextDue.DayNumber - today.DayNumber;
            var parts = new List<string> { Session.FrequencyLabel(b.Frequency) };
            if (b.IsSubscription) parts.Add("Subscription");
            if (b.CategoryId is not null) parts.Add(Session.Data.CategoryName(b.CategoryId));
            return new BillVm
            {
                B = b,
                Name = b.Name,
                Detail = string.Join(" · ", parts),
                AmountText = Session.Money(b.Amount),
                When = b.Active ? $"{Session.Date(b.NextDue)} · {Session.DaysAway(days)}" : "Paused",
                WhenBg = !b.Active ? Ui.NeutralBg : days < 0 ? Ui.NegativeBg : days <= remind ? Ui.WarningBg : Ui.NeutralBg
            };
        }).ToList();

        var active = bills.Where(b => b.Active).ToList();
        var billsMonthly = active.Where(b => !b.IsSubscription).Sum(b => b.MonthlyEquivalent);
        var subsMonthly = active.Where(b => b.IsSubscription).Sum(b => b.MonthlyEquivalent);
        _monthly.Text = $"Bills ≈ {Session.Money(billsMonthly)}/month\nSubscriptions ≈ {Session.Money(subsMonthly)}/month ({Session.Money(subsMonthly * 12)}/year)";
    }

    private async Task Add()
    {
        var b = new RecurringBill { NextDue = DateOnly.FromDateTime(DateTime.Today), AccountId = Session.Data.Accounts.FirstOrDefault(a => !a.Closed)?.Id };
        if (!await Editor(b, "Add bill or subscription")) return;
        Session.Data.Bills.Add(b);
        Session.Commit();
    }

    private async Task<bool> Editor(RecurringBill b, string title)
    {
        var accounts = Session.AccountChoices().ToList();
        accounts.Insert(0, new Combo(Guid.Empty, "— Don't record payments —"));
        var f = new FormPage(title)
            .Text("name", "Name", b.Name, "e.g. Rent, Council Tax, Netflix")
            .Picker("kind", "Kind", Kinds, b.IsSubscription)
            .Money("amount", $"Amount each time ({Session.CurrencySymbol})", b.Amount == 0 ? null : b.Amount)
            .Picker("freq", "How often", Frequencies, b.Frequency)
            .Date("due", "Next due date", b.NextDue)
            .Picker("cat", "Budget category", Session.CategoryChoices(includeIncome: false), b.CategoryId ?? Guid.Empty, "“Fund bills” on the Budget tab uses this.")
            .Picker("acc", "Paid from", accounts, b.AccountId ?? Guid.Empty, "“Mark paid” records the payment in this account.");
        f.Validate = x =>
            x.GetText("name").Length == 0 ? "Enter a name." :
            !x.TryGetMoney("amount", out var a) || a <= 0 ? "Enter the amount." : null;
        if (!await f.ShowAsync(Navigation)) return false;
        b.Name = f.GetText("name");
        b.IsSubscription = f.GetValue<bool>("kind");
        b.Amount = Math.Abs(f.GetMoney("amount"));
        b.Frequency = f.GetValue<Frequency>("freq");
        b.NextDue = f.GetDate("due");
        var cat = f.GetValue<Guid>("cat"); b.CategoryId = cat == Guid.Empty ? null : cat;
        var acc = f.GetValue<Guid>("acc"); b.AccountId = acc == Guid.Empty ? null : acc;
        return true;
    }

    private async Task OnTapped(RecurringBill b)
    {
        var choice = await Ui.Choose($"{b.Name}  {Session.Money(b.Amount)}", "Mark paid", "Skip this one", "Edit", b.Active ? "Pause" : "Resume", "Delete");
        switch (choice)
        {
            case "Mark paid":
            {
                if (b.AccountId is null) { await Ui.Alert("No account", "Edit this bill and choose “Paid from” to record payments, or use Skip."); return; }
                var amount = await Ui.AskMoney("Mark paid", $"Amount paid for {b.Name}", b.Amount);
                if (amount is null) return;
                var today = DateOnly.FromDateTime(DateTime.Today);
                var t = Session.Engine.MarkBillPaid(b, b.NextDue <= today ? b.NextDue : today);
                if (t is not null) t.Amount = -Math.Abs(amount.Value);
                Session.Commit();
                break;
            }
            case "Skip this one":
                b.NextDue = RecurringBill.Step(b.NextDue, b.Frequency);
                Session.Commit();
                break;
            case "Edit":
                if (await Editor(b, "Edit")) Session.Commit();
                break;
            case "Pause":
            case "Resume":
                b.Active = !b.Active;
                Session.Commit();
                break;
            case "Delete":
                if (await Ui.Confirm("Delete?", $"Delete “{b.Name}”? Payments already recorded stay in your transactions.", "Delete"))
                {
                    Session.Data.Bills.Remove(b);
                    Session.Commit();
                }
                break;
        }
    }
}
