using OfflineBudget.Core.Models;
using OfflineBudget.Core.Services;

namespace OfflineBudget.Mobile.Pages;

public sealed class BudgetRowVm
{
    public required Category Category { get; init; }
    public required CategoryGroup Group { get; init; }
    public string Name { get; init; } = "";
    public string Detail { get; init; } = "";
    public string AvailableText { get; init; } = "";
    public Color AvailableColor { get; init; } = Ui.Muted;
    public Color AvailableBg { get; init; } = Ui.NeutralBg;
}

public sealed class BudgetGroupVm : List<BudgetRowVm>
{
    public BudgetGroupVm(string name, string totals, IEnumerable<BudgetRowVm> rows) : base(rows) { Name = name; Totals = totals; }
    public string Name { get; }
    public string Totals { get; }
}

public sealed class BudgetPage : RefreshingPage
{
    private BudgetPeriod _period;
    private bool _periodSet;
    private bool _showHidden;
    private readonly Label _periodLabel = Ui.L("", 17, Ui.Text, bold: true);
    private readonly Label _rta = Ui.L("", 28, Ui.Text, bold: true);
    private readonly Label _rtaHint = Ui.L("", 13, Ui.Muted);
    private readonly Border _rtaCard;
    private readonly Label _summary = Ui.L("", 13, Ui.Muted);
    private readonly VerticalStackLayout _banners = new() { Spacing = 8 };
    private readonly CollectionView _list;

    public BudgetPage() : base("Budget")
    {
        ToolbarItems.Add(Ui.Tool("+ Category", () => _ = AddCategory(null)));
        ToolbarItems.Add(Ui.Tool("Copy last period", () => Quick(e => e.CopyFromPrevious(_period), "Nothing to copy. Every category already has an amount this period, or had nothing last period."), ToolbarItemOrder.Secondary));
        ToolbarItems.Add(Ui.Tool("Fund bills", () => Quick(e => e.FundBills(_period), "Your bill categories already cover the bills still due this period."), ToolbarItemOrder.Secondary));
        ToolbarItems.Add(Ui.Tool("Cover overspending", () => Quick(e => e.CoverOverspending(_period), "Nothing is overspent."), ToolbarItemOrder.Secondary));
        ToolbarItems.Add(Ui.Tool("Add group", () => _ = AddGroup(), ToolbarItemOrder.Secondary));
        ToolbarItems.Add(Ui.Tool("Show / hide hidden categories", () => { _showHidden = !_showHidden; RefreshNow(); }, ToolbarItemOrder.Secondary));

        var prev = Ui.SmallButton("‹", () => { _period = _period.Previous; RefreshNow(); });
        var next = Ui.SmallButton("›", () => { _period = _period.Next; RefreshNow(); });
        var nav = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) }, Margin = new Thickness(0, 0, 0, 10) };
        _periodLabel.HorizontalTextAlignment = TextAlignment.Center;
        _periodLabel.VerticalOptions = LayoutOptions.Center;
        var tapToday = new TapGestureRecognizer();
        tapToday.Tapped += (_, _) => { _period = Session.Engine.CurrentPeriod(); RefreshNow(); };
        _periodLabel.GestureRecognizers.Add(tapToday);
        nav.Add(prev); nav.Add(_periodLabel, 1); nav.Add(next, 2);

        _rtaCard = Ui.Card(new VerticalStackLayout { Spacing = 2, Children = { Ui.L("Ready to assign", 13, Ui.Muted), _rta, _rtaHint, _summary } });

        var header = new VerticalStackLayout { Padding = new Thickness(14, 12, 14, 6), Spacing = 10, Children = { nav, _rtaCard, _banners } };

        _list = new CollectionView
        {
            IsGrouped = true,
            SelectionMode = SelectionMode.None,
            Header = header,
            GroupHeaderTemplate = new DataTemplate(() =>
            {
                var name = new Label { FontAttributes = FontAttributes.Bold, TextColor = Ui.Text, FontSize = 14, VerticalOptions = LayoutOptions.Center };
                name.SetBinding(Label.TextProperty, static (BudgetGroupVm g) => g.Name);
                var totals = new Label { TextColor = Ui.Muted, FontSize = 12, VerticalOptions = LayoutOptions.Center };
                totals.SetBinding(Label.TextProperty, static (BudgetGroupVm g) => g.Totals);
                var row = Ui.Row(name, totals);
                row.Padding = new Thickness(16, 10);
                row.BackgroundColor = Ui.GroupBg;
                row.Margin = new Thickness(0, 8, 0, 0);
                return row;
            }),
            ItemTemplate = new DataTemplate(() =>
            {
                var name = new Label { FontSize = 16, TextColor = Ui.Text };
                name.SetBinding(Label.TextProperty, static (BudgetRowVm r) => r.Name);
                var detail = new Label { FontSize = 12, TextColor = Ui.Muted };
                detail.SetBinding(Label.TextProperty, static (BudgetRowVm r) => r.Detail);
                var pillText = new Label { FontAttributes = FontAttributes.Bold, FontSize = 14 };
                pillText.SetBinding(Label.TextProperty, static (BudgetRowVm r) => r.AvailableText);
                pillText.SetBinding(Label.TextColorProperty, static (BudgetRowVm r) => r.AvailableColor);
                var pill = new Border
                {
                    Content = pillText, Padding = new Thickness(10, 3), StrokeThickness = 0,
                    StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
                    VerticalOptions = LayoutOptions.Center
                };
                pill.SetBinding(BackgroundColorProperty, static (BudgetRowVm r) => r.AvailableBg);
                var row = Ui.Row(new VerticalStackLayout { Spacing = 1, Children = { name, detail } }, pill);
                row.Padding = new Thickness(16, 10);
                row.BackgroundColor = Colors.White;
                var tap = new TapGestureRecognizer();
                tap.Tapped += (s, e) => { if ((s as BindableObject)?.BindingContext is BudgetRowVm r) _ = OnRowTapped(r); };
                row.GestureRecognizers.Add(tap);
                return new VerticalStackLayout { Children = { row, new BoxView { HeightRequest = 1, Color = Ui.Line } } };
            }),
            Footer = new VerticalStackLayout
            {
                Padding = new Thickness(16, 14, 16, 30),
                Children = { Ui.L("Tap a category to assign money, move money or edit it. Tap the period name to jump back to today.", 12, Ui.Muted) }
            }
        };
        Content = _list;
    }

    protected override void Refresh()
    {
        var engine = Session.Engine;
        if (!_periodSet || _period.StartDay != Session.Data.Settings.PayStartDay)
        {
            _period = engine.CurrentPeriod();
            _periodSet = true;
        }
        var s = engine.Summarise(_period);
        _periodLabel.Text = _period.Label(Session.Culture);

        _rta.Text = Session.Money(s.ReadyToAssign);
        _rta.TextColor = s.ReadyToAssign < 0 ? Ui.Negative : s.ReadyToAssign > 0 ? Ui.Positive : Ui.Text;
        _rtaCard.BackgroundColor = s.ReadyToAssign < 0 ? Ui.NegativeBg : s.ReadyToAssign > 0 ? Ui.PositiveBg : Colors.White;
        _rtaHint.Text = s.ReadyToAssign switch
        {
            > 0 => "Give all of it a job: tap a category to assign money.",
            < 0 => "You've assigned more than you have. Reduce some categories.",
            _ => "All your money has a job. Nice."
        };
        _summary.Text = $"Income {Session.Money(s.IncomeThisPeriod)}  ·  Assigned {Session.Money(s.AssignedThisPeriod)}  ·  Spent {Session.Money(s.SpentThisPeriod)}";

        BuildBanners(s);

        var billsDue = engine.BillsDueByCategory(_period);
        var goals = Session.Data.Goals.ToDictionary(g => g.CategoryId, g => g);
        var groups = new List<BudgetGroupVm>();
        foreach (var g in Session.Data.Groups.OrderBy(g => g.Order))
        {
            var cats = Session.Data.Categories.Where(c => c.GroupId == g.Id && (_showHidden || !c.Hidden)).OrderBy(c => c.Order).ToList();
            if (cats.Count == 0) continue;
            var rows = cats.Select(c =>
            {
                var cs = s.Categories[c.Id];
                var notes = new List<string> { $"Assigned {Session.Money(cs.Assigned)}" };
                if (cs.Activity != 0) notes.Add($"Spent {Session.Money(-cs.Activity)}");
                if (billsDue.TryGetValue(c.Id, out var due)) notes.Add($"Bills due {Session.Money(due)}");
                if (goals.TryGetValue(c.Id, out var goal) && goal.Target > 0) notes.Add($"Goal {Math.Clamp(cs.Available / goal.Target, 0, 1):P0}");
                return new BudgetRowVm
                {
                    Category = c,
                    Group = g,
                    Name = c.Hidden ? c.Name + " (hidden)" : c.Name,
                    Detail = string.Join(" · ", notes),
                    AvailableText = Session.Money(cs.Available),
                    AvailableColor = Ui.ForAmount(cs.Available),
                    AvailableBg = Ui.BgForAmount(cs.Available)
                };
            }).ToList();
            var avail = cats.Sum(c => s.Categories[c.Id].Available);
            groups.Add(new BudgetGroupVm(g.Name, $"Available {Session.Money(avail)}", rows));
        }
        _list.ItemsSource = groups;
    }

    private void BuildBanners(PeriodSummary s)
    {
        _banners.Clear();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var upcoming = Session.Engine.UpcomingBills(today, Session.Data.Settings.BillReminderDays).ToList();
        if (upcoming.Count > 0)
        {
            var text = string.Join(", ", upcoming.Take(3).Select(u => $"{u.Bill.Name} {Session.Money(u.Bill.Amount)} ({Session.DaysAway(u.DaysAway)})"));
            if (upcoming.Count > 3) text += $" +{upcoming.Count - 3} more";
            _banners.Add(Ui.Banner($"📅 Due soon: {text}", "Bills", () => MainTabs.Current?.ShowTab(2)));
        }
        if (s.UncategorisedCount > 0)
            _banners.Add(Ui.Banner($"🏷 {s.UncategorisedCount} transaction{(s.UncategorisedCount == 1 ? " needs" : "s need")} a category.", "Fix",
                () => MainTabs.Current?.ShowTransactions(uncategorisedOnly: true)));
        int overspent = s.Categories.Values.Count(c => c.Available < 0);
        if (overspent > 0)
            _banners.Add(Ui.Banner($"⚠ {overspent} categor{(overspent == 1 ? "y is" : "ies are")} overspent.", "Cover",
                () => Quick(e => e.CoverOverspending(_period), "Nothing is overspent.")));
    }

    private void Quick(Func<BudgetEngine, decimal> action, string nothingMessage)
    {
        var added = action(Session.Engine);
        Session.Commit();
        if (added == 0) _ = Ui.Alert("Nothing to do", nothingMessage);
    }

    private async Task OnRowTapped(BudgetRowVm row)
    {
        var c = row.Category;
        var choice = await Ui.Choose(c.Name, "Assign money", "Move money from another category", "Rename", c.Hidden ? "Unhide" : "Hide", "Move to another group", "Delete category");
        switch (choice)
        {
            case "Assign money":
            {
                var current = Session.Engine.GetAssigned(c.Id, _period);
                var rta = Session.Engine.Summarise(_period).ReadyToAssign;
                var v = await Ui.AskMoney(c.Name, $"Amount assigned this period.\nReady to assign: {Session.Money(rta)}", current);
                if (v is null) return;
                Session.Engine.SetAssigned(c.Id, _period, v.Value);
                Session.Commit();
                break;
            }
            case "Move money from another category":
            {
                var s = Session.Engine.Summarise(_period);
                var sources = Session.Data.Categories
                    .Where(x => x.Id != c.Id && s.Categories[x.Id].Available > 0)
                    .Select(x => new Combo(x.Id, $"{x.Name}  ({Session.Money(s.Categories[x.Id].Available)} available)"));
                var src = await Ui.Pick(Navigation, $"Move money to {c.Name} from…", sources);
                if (src is null) return;
                var srcId = (Guid)src.Value!;
                var suggested = s.Categories[c.Id].Available < 0
                    ? Math.Min(-s.Categories[c.Id].Available, s.Categories[srcId].Available)
                    : (decimal?)null;
                var amount = await Ui.AskMoney("Move money", "How much?", suggested);
                if (amount is null or <= 0) return;
                Session.Engine.SetAssigned(srcId, _period, Session.Engine.GetAssigned(srcId, _period) - amount.Value);
                Session.Engine.SetAssigned(c.Id, _period, Session.Engine.GetAssigned(c.Id, _period) + amount.Value);
                Session.Commit();
                break;
            }
            case "Rename":
            {
                var name = await Ui.AskText("Rename category", "New name", c.Name);
                if (name is null) return;
                c.Name = name;
                Session.Commit();
                break;
            }
            case "Hide":
            case "Unhide":
                c.Hidden = !c.Hidden;
                Session.Commit();
                break;
            case "Move to another group":
            {
                var g = await Ui.Pick(Navigation, "Move to group", Session.Data.Groups.OrderBy(x => x.Order).Select(x => new Combo(x.Id, x.Name)));
                if (g is null) return;
                c.GroupId = (Guid)g.Value!;
                var siblings = Session.Data.Categories.Where(x => x.GroupId == c.GroupId && x != c).ToList();
                c.Order = siblings.Count == 0 ? 0 : siblings.Max(x => x.Order) + 1;
                Session.Commit();
                break;
            }
            case "Delete category":
            {
                int n = Session.Data.Transactions.Count(t => t.CategoryId == c.Id);
                if (!await Ui.Confirm("Delete category?",
                        $"Delete \"{c.Name}\"? {(n > 0 ? $"Its {n} transaction(s) become uncategorised. " : "")}Assigned money returns to Ready to Assign. Tip: hiding keeps its history.", "Delete"))
                    return;
                Session.Engine.DeleteCategory(c);
                Session.Commit();
                break;
            }
        }
    }

    private async Task<bool> AddCategory(Guid? groupId)
    {
        if (Session.Data.Groups.Count == 0)
        {
            await AddGroup();
            return true;
        }
        var f = new FormPage("New category", "Add")
            .Text("name", "Category name")
            .Picker("group", "Group", Session.Data.Groups.OrderBy(g => g.Order).Select(g => new Combo(g.Id, g.Name)), groupId)
            .Money("assign", "Assign this period (optional)");
        f.Validate = x => x.GetText("name").Length == 0 ? "Enter a name." : !x.TryGetMoney("assign", out _) ? "That amount isn't valid." : null;
        if (!await f.ShowAsync(Navigation)) return false;
        var gid = f.GetValue<Guid>("group");
        var siblings = Session.Data.Categories.Where(c => c.GroupId == gid).ToList();
        var cat = new Category { Name = f.GetText("name"), GroupId = gid, Order = siblings.Count == 0 ? 0 : siblings.Max(c => c.Order) + 1 };
        Session.Data.Categories.Add(cat);
        var amt = f.GetMoney("assign");
        if (amt != 0) Session.Engine.SetAssigned(cat.Id, _period, amt);
        Session.Commit();
        return true;
    }

    private async Task AddGroup()
    {
        var name = await Ui.AskText("New group", "Group name (e.g. Kids, Pets, Car)");
        if (name is null) return;
        var g = new CategoryGroup { Name = name, Order = Session.Data.Groups.Count == 0 ? 0 : Session.Data.Groups.Max(x => x.Order) + 1 };
        Session.Data.Groups.Add(g);
        // A group only shows once it has a category, so add the first one now.
        if (!await AddCategory(g.Id)) Session.Data.Groups.Remove(g);
        Session.Commit();
    }
}
