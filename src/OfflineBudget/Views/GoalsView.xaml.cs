using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OfflineBudget.Core.Models;
using OfflineBudget.Core.Services;
using OfflineBudget.Dialogs;

namespace OfflineBudget.Views;

public sealed class GoalCard
{
    public required SavingsGoal G { get; init; }
    public required decimal Saved { get; init; }
    public decimal? Needed { get; init; }

    public string Name => G.Name;
    public double Percent => G.Target <= 0 ? 0 : (double)Math.Clamp(Saved / G.Target * 100m, 0, 100);
    public string PercentText => $"{Percent:0}%";
    public string SavedText => $"{Session.Money(Saved)} of {Session.Money(G.Target)}";
    public string DateText => G.TargetDate is { } d ? $"Target date: {d.ToString("d MMMM yyyy", Session.Culture)}" : "No target date";
    public string NeededText => Saved >= G.Target
        ? "🎉 Goal reached!"
        : Needed is { } n
            ? (n == 0 ? "On track: nothing more needed this period." : $"Assign {Session.Money(n)} this period to stay on track.")
            : $"{Session.Money(G.Target - Saved)} to go.";
    public Brush NeededBrush => Saved >= G.Target ? Palette.Positive : Palette.Text;
    public bool CanAssign => Needed is > 0;
    public string CategoryText => "Category: " + Session.Data.CategoryName(G.CategoryId);
}

public partial class GoalsView : UserControl, IPage
{
    public GoalsView() => InitializeComponent();

    private Window? Owner => Window.GetWindow(this);

    public void Refresh()
    {
        var engine = Session.Engine;
        var p = engine.CurrentPeriod();
        var s = engine.Summarise(p);
        var cards = Session.Data.Goals.Select(g => new GoalCard
        {
            G = g,
            Saved = s.Categories.TryGetValue(g.CategoryId, out var cs) ? cs.Available : 0,
            Needed = engine.GoalNeededThisPeriod(g, p)
        }).OrderBy(c => c.Percent >= 100).ThenBy(c => c.G.TargetDate ?? DateOnly.MaxValue).ToList();
        Cards.ItemsSource = cards;
        EmptyText.Visibility = cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static CategoryGroup SavingsGroup()
    {
        var g = Session.Data.Groups.FirstOrDefault(x => x.Name.Equals("Savings Goals", StringComparison.OrdinalIgnoreCase));
        if (g is null)
        {
            g = new CategoryGroup { Name = "Savings Goals", Order = Session.Data.Groups.Count == 0 ? 0 : Session.Data.Groups.Max(x => x.Order) + 1 };
            Session.Data.Groups.Add(g);
        }
        return g;
    }

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        var used = Session.Data.Goals.Select(g => g.CategoryId).ToHashSet();
        var cats = Session.CategoryChoices(includeIncome: false, includeNone: false).Where(c => !used.Contains((Guid)c.Value!)).ToList();
        cats.Insert(0, new Combo(Guid.Empty, "➕ Create a new category for this goal"));

        var f = new FormDialog("New savings goal", "Create")
            .Text("name", "What are you saving for?", "", "e.g. Emergency fund, Japan trip, New car")
            .Money("target", "Target amount (£)", null)
            .Check("hasdate", "I want to reach it by a date", true)
            .Date("date", "Target date", DateOnly.FromDateTime(DateTime.Today).AddMonths(12))
            .Combo("cat", "Keep the money in", cats, Guid.Empty);
        f.Validate = x =>
            x.GetText("name").Length == 0 ? "Enter a name." :
            !x.TryGetMoney("target", out var t) || t <= 0 ? "Enter a target amount." :
            x.GetBool("hasdate") && x.GetDate("date") is null ? "Pick a target date (or untick the option)." : null;
        if (!f.ShowFor(Owner)) return;

        var catId = f.GetValue<Guid>("cat");
        if (catId == Guid.Empty)
        {
            var group = SavingsGroup();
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
        Session.Save();
        Refresh();
    }

    private static GoalCard? CardOf(object sender) => (sender as FrameworkElement)?.Tag as GoalCard;

    private void OnAssignNeeded(object sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is not { Needed: > 0 } card) return;
        var engine = Session.Engine;
        var p = engine.CurrentPeriod();
        var rta = engine.Summarise(p).ReadyToAssign;
        var needed = card.Needed!.Value;
        if (rta < needed &&
            !FormDialog.Confirm(Owner, $"You only have {Session.Money(rta)} in Ready to Assign, but this needs {Session.Money(needed)}. Assign it anyway? (Ready to Assign will go negative until more income arrives.)"))
            return;
        // Set this period's assignment so Available reaches the on-track amount.
        var current = engine.GetAssigned(card.G.CategoryId, p);
        engine.SetAssigned(card.G.CategoryId, p, Math.Max(current, needed));
        Session.Save();
        Refresh();
    }

    private void OnAddMoney(object sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is not { } card) return;
        var engine = Session.Engine;
        var p = engine.CurrentPeriod();
        var f = new FormDialog($"Add money to {card.Name}", "Assign")
            .Info($"Ready to Assign: {Session.Money(engine.Summarise(p).ReadyToAssign)}")
            .Money("amount", "Extra to assign this period (£)", null);
        f.Validate = x => !x.TryGetMoney("amount", out var a) || a == 0 ? "Enter an amount." : null;
        if (!f.ShowFor(Owner)) return;
        engine.SetAssigned(card.G.CategoryId, p, engine.GetAssigned(card.G.CategoryId, p) + f.GetMoney("amount"));
        Session.Save();
        Refresh();
    }

    private void OnEdit(object sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is not { } card) return;
        var g = card.G;
        var f = new FormDialog("Edit goal")
            .Text("name", "Name", g.Name)
            .Money("target", "Target amount (£)", g.Target)
            .Check("hasdate", "Has a target date", g.TargetDate is not null)
            .Date("date", "Target date", g.TargetDate ?? DateOnly.FromDateTime(DateTime.Today).AddMonths(12));
        f.Validate = x => x.GetText("name").Length == 0 ? "Enter a name." : !x.TryGetMoney("target", out var t) || t <= 0 ? "Enter a target amount." : null;
        if (!f.ShowFor(Owner)) return;
        g.Name = f.GetText("name");
        g.Target = Math.Abs(f.GetMoney("target"));
        g.TargetDate = f.GetBool("hasdate") ? f.GetDate("date") : null;
        Session.Save();
        Refresh();
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is not { } card) return;
        if (!FormDialog.Confirm(Owner, $"Delete the goal \"{card.Name}\"?\n\nThe category and the money in it stay in your budget. Delete the category on the Budget page if you no longer need it.")) return;
        Session.Data.Goals.Remove(card.G);
        Session.Save();
        Refresh();
    }
}
