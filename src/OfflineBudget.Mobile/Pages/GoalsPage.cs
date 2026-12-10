using OfflineBudget.Core.Models;

namespace OfflineBudget.Mobile.Pages;

public sealed class GoalVm
{
    public required SavingsGoal G { get; init; }
    public decimal? Needed { get; init; }
    public string Name { get; init; } = "";
    public string Saved { get; init; } = "";
    public string Percent { get; init; } = "";
    public double Progress { get; init; }
    public string Note { get; init; } = "";
}

public sealed class GoalsPage : RefreshingPage
{
    private readonly CollectionView _list;

    public GoalsPage() : base("Savings goals")
    {
        ToolbarItems.Add(Ui.Tool("+ New goal", () => _ = Add()));
        _list = new CollectionView
        {
            SelectionMode = SelectionMode.None,
            Header = new VerticalStackLayout
            {
                Padding = new Thickness(16, 12, 16, 4),
                Children = { Ui.L("Each goal is a budget category. Money you assign to it counts as saved and carries over until you hit the target.", 13, Ui.Muted) }
            },
            ItemTemplate = new DataTemplate(() =>
            {
                var name = new Label { FontSize = 17, FontAttributes = FontAttributes.Bold, TextColor = Ui.Text };
                name.SetBinding(Label.TextProperty, static (GoalVm v) => v.Name);
                var pct = new Label { FontSize = 17, FontAttributes = FontAttributes.Bold, TextColor = Ui.Accent };
                pct.SetBinding(Label.TextProperty, static (GoalVm v) => v.Percent);
                var saved = new Label { FontSize = 14, TextColor = Ui.Text };
                saved.SetBinding(Label.TextProperty, static (GoalVm v) => v.Saved);
                var bar = new ProgressBar { ProgressColor = Ui.Accent, BackgroundColor = Ui.NeutralBg, HeightRequest = 8, Margin = new Thickness(0, 6) };
                bar.SetBinding(ProgressBar.ProgressProperty, static (GoalVm v) => v.Progress);
                var note = new Label { FontSize = 13, TextColor = Ui.Muted };
                note.SetBinding(Label.TextProperty, static (GoalVm v) => v.Note);
                var card = Ui.Card(new VerticalStackLayout { Spacing = 2, Children = { Ui.Row(name, pct), saved, bar, note } });
                card.Margin = new Thickness(14, 6);
                var tap = new TapGestureRecognizer();
                tap.Tapped += (s, e) => { if ((s as BindableObject)?.BindingContext is GoalVm v) _ = OnTapped(v); };
                card.GestureRecognizers.Add(tap);
                return card;
            }),
            EmptyView = new VerticalStackLayout
            {
                Padding = new Thickness(24, 40),
                Children = { Ui.L("No goals yet. Try an emergency fund, a holiday or a new laptop.", 15, Ui.Muted).With(l => l.HorizontalTextAlignment = TextAlignment.Center) }
            }
        };
        Content = _list;
    }

    protected override void Refresh()
    {
        var engine = Session.Engine;
        var p = engine.CurrentPeriod();
        var s = engine.Summarise(p);
        _list.ItemsSource = Session.Data.Goals.Select(g =>
        {
            decimal saved = s.Categories.TryGetValue(g.CategoryId, out var cs) ? cs.Available : 0;
            decimal? needed = engine.GoalNeededThisPeriod(g, p);
            double progress = g.Target <= 0 ? 0 : (double)Math.Clamp(saved / g.Target, 0, 1);
            string note = saved >= g.Target ? "🎉 Goal reached!" :
                needed is { } n ? (n == 0 ? "On track for this period." : $"Assign {Session.Money(n)} this period to stay on track.") :
                $"{Session.Money(g.Target - saved)} to go.";
            if (g.TargetDate is { } d) note += $"\nTarget date {Session.Date(d)}";
            return new GoalVm
            {
                G = g, Needed = needed, Name = g.Name,
                Saved = $"{Session.Money(saved)} of {Session.Money(g.Target)}",
                Percent = $"{progress:P0}", Progress = progress, Note = note
            };
        }).OrderBy(v => v.Progress >= 1).ToList();
    }

    private async Task Add()
    {
        var used = Session.Data.Goals.Select(g => g.CategoryId).ToHashSet();
        var cats = Session.CategoryChoices(includeIncome: false, includeNone: false).Where(c => !used.Contains((Guid)c.Value!)).ToList();
        cats.Insert(0, new Combo(Guid.Empty, "➕ Create a new category for it"));
        var f = new FormPage("New goal", "Create")
            .Text("name", "What are you saving for?", "", "e.g. Emergency fund, Holiday, New car")
            .Money("target", $"Target amount ({Session.CurrencySymbol})")
            .Switch("hasdate", "Reach it by a date", true)
            .Date("date", "Target date", DateOnly.FromDateTime(DateTime.Today).AddMonths(12))
            .Picker("cat", "Keep the money in", cats, Guid.Empty);
        f.Validate = x => x.GetText("name").Length == 0 ? "Enter a name." : !x.TryGetMoney("target", out var t) || t <= 0 ? "Enter a target amount." : null;
        if (!await f.ShowAsync(Navigation)) return;

        var catId = f.GetValue<Guid>("cat");
        if (catId == Guid.Empty)
        {
            var group = Session.Data.Groups.FirstOrDefault(g => g.Name.Equals("Savings Goals", StringComparison.OrdinalIgnoreCase));
            if (group is null)
            {
                group = new CategoryGroup { Name = "Savings Goals", Order = Session.Data.Groups.Count == 0 ? 0 : Session.Data.Groups.Max(g => g.Order) + 1 };
                Session.Data.Groups.Add(group);
            }
            var siblings = Session.Data.Categories.Where(c => c.GroupId == group.Id).ToList();
            var cat = new Category { Name = f.GetText("name"), GroupId = group.Id, Order = siblings.Count == 0 ? 0 : siblings.Max(c => c.Order) + 1 };
            Session.Data.Categories.Add(cat);
            catId = cat.Id;
        }
        Session.Data.Goals.Add(new SavingsGoal
        {
            Name = f.GetText("name"),
            Target = Math.Abs(f.GetMoney("target")),
            TargetDate = f.GetBool("hasdate") ? f.GetDate("date") : null,
            CategoryId = catId
        });
        Session.Commit();
    }

    private async Task OnTapped(GoalVm v)
    {
        var options = new List<string>();
        if (v.Needed is > 0) options.Add($"Assign {Session.Money(v.Needed.Value)} (on-track amount)");
        options.AddRange(new[] { "Add money", "Edit", "Delete goal" });
        var choice = await Ui.Choose(v.Name, options.ToArray());
        if (choice is null) return;

        var engine = Session.Engine;
        var p = engine.CurrentPeriod();
        var g = v.G;
        if (choice.StartsWith("Assign"))
        {
            engine.SetAssigned(g.CategoryId, p, Math.Max(engine.GetAssigned(g.CategoryId, p), v.Needed!.Value));
            Session.Commit();
        }
        else if (choice == "Add money")
        {
            var amt = await Ui.AskMoney("Add money", $"Extra to assign to {g.Name} this period.\nReady to assign: {Session.Money(engine.Summarise(p).ReadyToAssign)}");
            if (amt is null or 0) return;
            engine.SetAssigned(g.CategoryId, p, engine.GetAssigned(g.CategoryId, p) + amt.Value);
            Session.Commit();
        }
        else if (choice == "Edit")
        {
            var f = new FormPage("Edit goal")
                .Text("name", "Name", g.Name)
                .Money("target", $"Target amount ({Session.CurrencySymbol})", g.Target)
                .Switch("hasdate", "Has a target date", g.TargetDate is not null)
                .Date("date", "Target date", g.TargetDate ?? DateOnly.FromDateTime(DateTime.Today).AddMonths(12));
            f.Validate = x => x.GetText("name").Length == 0 ? "Enter a name." : !x.TryGetMoney("target", out var t) || t <= 0 ? "Enter a target amount." : null;
            if (!await f.ShowAsync(Navigation)) return;
            g.Name = f.GetText("name");
            g.Target = Math.Abs(f.GetMoney("target"));
            g.TargetDate = f.GetBool("hasdate") ? f.GetDate("date") : null;
            Session.Commit();
        }
        else if (choice == "Delete goal" &&
                 await Ui.Confirm("Delete goal?", "The category and the money in it stay in your budget.", "Delete"))
        {
            Session.Data.Goals.Remove(g);
            Session.Commit();
        }
    }
}
