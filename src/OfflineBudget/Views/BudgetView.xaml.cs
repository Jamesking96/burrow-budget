using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OfflineBudget.Core.Models;
using OfflineBudget.Core.Services;
using OfflineBudget.Dialogs;

namespace OfflineBudget.Views;

public sealed class BudgetRow : INotifyPropertyChanged
{
    private readonly Action<BudgetRow, decimal> _assign;

    public BudgetRow(Category c, CategoryGroup g, Action<BudgetRow, decimal> assign)
    {
        Category = c;
        Group = g;
        _assign = assign;
    }

    public Category Category { get; }
    public CategoryGroup Group { get; }
    public string GroupName => Group.Name;
    public string DisplayName => Category.Hidden ? Category.Name + "  (hidden)" : Category.Name;

    public decimal Assigned { get; private set; }
    public decimal Activity { get; private set; }
    public decimal Available { get; private set; }
    public string Note { get; private set; } = "";
    public string GroupTotalsText { get; private set; } = "";

    public string AssignedText
    {
        get => Session.Money(Assigned);
        set
        {
            if (Session.TryParseMoney(value, out var v) && v != Assigned) _assign(this, v);
        }
    }

    public string ActivityText => Session.Money(Activity);
    public string AvailableText => Session.Money(Available);
    public Brush AvailableBrush => Palette.ForAmount(Available);
    public Brush AvailableBg => Palette.BgForAmount(Available);

    public void Update(CategorySummary s, string note, string groupTotals)
    {
        Assigned = s.Assigned;
        Activity = s.Activity;
        Available = s.Available;
        Note = note;
        GroupTotalsText = groupTotals;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty)); // refresh all bindings
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class BudgetView : UserControl, IPage
{
    private BudgetPeriod _period;
    private List<BudgetRow> _rows = new();
    private bool _initialised;

    public BudgetView()
    {
        InitializeComponent();
    }

    private BudgetEngine Engine => Session.Engine;
    private BudgetData Data => Session.Data;
    private Window? Owner => Window.GetWindow(this);

    public void Refresh()
    {
        if (!_initialised) { _period = Engine.CurrentPeriod(); _initialised = true; }
        // Pay day may have changed in settings.
        if (_period.StartDay != Data.Settings.PayStartDay) _period = Engine.CurrentPeriod();
        RebuildRows();
    }

    /// <summary>Rebuilds the row list (structure changed: categories added, moved, hidden...).</summary>
    private void RebuildRows()
    {
        _rows = new List<BudgetRow>();
        foreach (var g in Data.Groups.OrderBy(g => g.Order))
            foreach (var c in Data.Categories.Where(c => c.GroupId == g.Id && (ShowHidden.IsChecked == true || !c.Hidden)).OrderBy(c => c.Order))
                _rows.Add(new BudgetRow(c, g, OnAssign));

        var view = new ListCollectionView(_rows);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(BudgetRow.GroupName)));
        Grid.ItemsSource = view;
        UpdateValues();
    }

    /// <summary>Recalculates numbers in place (only amounts changed), keeping selection and scroll.</summary>
    private void UpdateValues()
    {
        var culture = Session.Culture;
        var s = Engine.Summarise(_period);
        PeriodLabel.Text = _period.Label(culture);

        RtaValue.Text = Session.Money(s.ReadyToAssign);
        RtaValue.Foreground = s.ReadyToAssign < 0 ? Palette.Negative : s.ReadyToAssign > 0 ? Palette.Positive : Palette.Text;
        RtaCard.Background = s.ReadyToAssign < 0 ? Palette.NegativeBg : s.ReadyToAssign > 0 ? Palette.PositiveBg : Brushes.White;
        RtaHint.Text = s.ReadyToAssign switch
        {
            > 0 => "Give every pound a job: assign it below.",
            < 0 => "You've assigned more than you have. Reduce some categories.",
            _ => "Every pound has a job. Nice."
        };
        IncomeValue.Text = Session.Money(s.IncomeThisPeriod);
        AssignedValue.Text = Session.Money(s.AssignedThisPeriod);
        SpentValue.Text = Session.Money(s.SpentThisPeriod);

        var billsDue = Engine.BillsDueByCategory(_period);
        var goals = Data.Goals.ToDictionary(g => g.CategoryId, g => g);

        var groupTotals = _rows.GroupBy(r => r.Group.Id).ToDictionary(
            grp => grp.Key,
            grp =>
            {
                decimal assigned = grp.Sum(r => s.Categories.TryGetValue(r.Category.Id, out var c) ? c.Assigned : 0);
                decimal available = grp.Sum(r => s.Categories.TryGetValue(r.Category.Id, out var c) ? c.Available : 0);
                return $"Assigned {Session.Money(assigned)}   ·   Available {Session.Money(available)}";
            });

        foreach (var row in _rows)
        {
            if (!s.Categories.TryGetValue(row.Category.Id, out var cs)) continue;
            var notes = new List<string>();
            if (cs.Available < 0) notes.Add("Overspent");
            if (billsDue.TryGetValue(row.Category.Id, out var due)) notes.Add($"Bills still due {Session.Money(due)}");
            if (goals.TryGetValue(row.Category.Id, out var goal) && goal.Target > 0)
            {
                var pct = Math.Clamp(cs.Available / goal.Target, 0, 1);
                notes.Add($"Goal {pct:P0} of {Session.Money(goal.Target)}");
            }
            row.Update(cs, string.Join(" · ", notes), groupTotals[row.Group.Id]);
        }

        BuildBanners(s);
    }

    private void BuildBanners(PeriodSummary s)
    {
        Banners.Children.Clear();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var upcoming = Engine.UpcomingBills(today, Data.Settings.BillReminderDays).ToList();
        if (upcoming.Count > 0)
        {
            var text = string.Join(",  ", upcoming.Take(4).Select(u => $"{u.Bill.Name} {Session.Money(u.Bill.Amount)} ({Session.DaysAway(u.DaysAway)})"));
            if (upcoming.Count > 4) text += $"  +{upcoming.Count - 4} more";
            AddBanner($"📅  {upcoming.Count} bill{(upcoming.Count == 1 ? "" : "s")} due soon: {text}", "View bills", () => MainWindow.Current?.Navigate("bills"));
        }
        if (s.UncategorisedCount > 0)
            AddBanner($"🏷  {s.UncategorisedCount} transaction{(s.UncategorisedCount == 1 ? " this period needs" : "s this period need")} a category ({Session.Money(s.UncategorisedAmount)}).",
                "Categorise", () => MainWindow.Current?.ShowUncategorised());
        int overspent = s.Categories.Values.Count(c => c.Available < 0);
        if (overspent > 0)
            AddBanner($"⚠  {overspent} categor{(overspent == 1 ? "y is" : "ies are")} overspent. Move money from another category, or cover it from Ready to Assign.",
                "Cover from Ready to Assign", () => OnCoverOverspending(this, new RoutedEventArgs()));
    }

    private void AddBanner(string text, string action, Action onClick)
    {
        var btn = new Button { Content = action, Margin = new Thickness(12, 0, 0, 0), Padding = new Thickness(10, 3, 10, 3) };
        btn.Click += (_, _) => onClick();
        var dock = new DockPanel();
        DockPanel.SetDock(btn, Dock.Right);
        dock.Children.Add(btn);
        dock.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        Banners.Children.Add(new Border { Style = (Style)FindResource("Banner"), Child = dock });
    }

    private void OnAssign(BudgetRow row, decimal amount)
    {
        Engine.SetAssigned(row.Category.Id, _period, amount);
        Session.Save();
        // Defer so the DataGrid can finish committing the edit first.
        Dispatcher.BeginInvoke(UpdateValues, DispatcherPriority.Background);
    }

    private void OnAssignedCellClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGridCell { IsEditing: false, IsReadOnly: false } cell)
        {
            if (!cell.IsFocused) cell.Focus();
            var row = DataGridRow.GetRowContainingElement(cell);
            if (row is not null) Grid.SelectedItem = row.Item;
            Grid.BeginEdit(e);
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------ period navigation

    private void OnPrev(object sender, RoutedEventArgs e) { _period = _period.Previous; UpdateValues(); }
    private void OnNext(object sender, RoutedEventArgs e) { _period = _period.Next; UpdateValues(); }
    private void OnToday(object sender, RoutedEventArgs e) { _period = Engine.CurrentPeriod(); UpdateValues(); }
    private void OnShowHiddenChanged(object sender, RoutedEventArgs e) { if (_initialised) RebuildRows(); }

    // ------------------------------------------------------------------ quick actions

    private void OnCopyLast(object sender, RoutedEventArgs e)
    {
        var added = Engine.CopyFromPrevious(_period);
        Session.Save();
        UpdateValues();
        if (added == 0) FormDialog.Tell(Owner, "Nothing to copy: every category either already has an amount this period or had nothing last period.");
    }

    private void OnFundBills(object sender, RoutedEventArgs e)
    {
        var added = Engine.FundBills(_period);
        Session.Save();
        UpdateValues();
        FormDialog.Tell(Owner, added == 0
            ? "Your bill categories already have enough to cover the bills still due this period."
            : $"Assigned an extra {Session.Money(added)} so your bills this period are covered.");
    }

    private void OnCoverOverspending(object sender, RoutedEventArgs e)
    {
        var added = Engine.CoverOverspending(_period);
        Session.Save();
        UpdateValues();
        if (added == 0) FormDialog.Tell(Owner, "Nothing is overspent.");
    }

    // ------------------------------------------------------------------ categories & groups

    private BudgetRow? Selected => Grid.SelectedItem as BudgetRow;

    private void OnAddGroup(object sender, RoutedEventArgs e)
    {
        var f = new FormDialog("New category group", "Add").Text("name", "Group name");
        f.Validate = x => x.GetText("name").Length == 0 ? "Enter a name." : null;
        if (!f.ShowFor(Owner)) return;
        var group = new CategoryGroup { Name = f.GetText("name"), Order = Data.Groups.Count == 0 ? 0 : Data.Groups.Max(g => g.Order) + 1 };
        Data.Groups.Add(group);
        // A group only shows once it has a category, so add the first one straight away.
        if (!AddCategory(group.Id)) Data.Groups.Remove(group);
        Session.Save();
        RebuildRows();
    }

    private void OnAddCategory(object sender, RoutedEventArgs e) => AddCategory(Selected?.Group.Id);
    private void OnAddCategoryToGroup(object sender, RoutedEventArgs e) => AddCategory(Selected?.Group.Id);

    private bool AddCategory(Guid? groupId)
    {
        if (Data.Groups.Count == 0) { FormDialog.Tell(Owner, "Add a category group first."); return false; }
        var f = new FormDialog("New category", "Add")
            .Text("name", "Category name")
            .Combo("group", "Group", Data.Groups.OrderBy(g => g.Order).Select(g => new Combo(g.Id, g.Name)), groupId)
            .Money("assign", "Assign this period (optional)", null);
        f.Validate = x => x.GetText("name").Length == 0 ? "Enter a name." : !x.TryGetMoney("assign", out _) ? "That amount isn't valid." : null;
        if (!f.ShowFor(Owner)) return false;
        var gid = f.GetValue<Guid>("group");
        var siblings = Data.Categories.Where(c => c.GroupId == gid).ToList();
        var cat = new Category { Name = f.GetText("name"), GroupId = gid, Order = siblings.Count == 0 ? 0 : siblings.Max(c => c.Order) + 1 };
        Data.Categories.Add(cat);
        var amt = f.GetMoney("assign");
        if (amt != 0) Engine.SetAssigned(cat.Id, _period, amt);
        Session.Save();
        RebuildRows();
        return true;
    }

    private void OnRenameCategory(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        var f = new FormDialog("Rename category").Text("name", "Name", row.Category.Name);
        f.Validate = x => x.GetText("name").Length == 0 ? "Enter a name." : null;
        if (!f.ShowFor(Owner)) return;
        row.Category.Name = f.GetText("name");
        Session.Save();
        RebuildRows();
    }

    private void OnMoveCategory(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        var f = new FormDialog("Move category", "Move")
            .Combo("group", "Move to group", Data.Groups.OrderBy(g => g.Order).Select(g => new Combo(g.Id, g.Name)), row.Group.Id);
        if (!f.ShowFor(Owner)) return;
        var gid = f.GetValue<Guid>("group");
        var siblings = Data.Categories.Where(c => c.GroupId == gid && c != row.Category).ToList();
        row.Category.GroupId = gid;
        row.Category.Order = siblings.Count == 0 ? 0 : siblings.Max(c => c.Order) + 1;
        Session.Save();
        RebuildRows();
    }

    private void OnMoveUp(object sender, RoutedEventArgs e) => Reorder(-1);
    private void OnMoveDown(object sender, RoutedEventArgs e) => Reorder(+1);

    private void Reorder(int dir)
    {
        if (Selected is not { } row) return;
        var siblings = Data.Categories.Where(c => c.GroupId == row.Group.Id).OrderBy(c => c.Order).ToList();
        int i = siblings.IndexOf(row.Category), j = i + dir;
        if (i < 0 || j < 0 || j >= siblings.Count) return;
        (siblings[i], siblings[j]) = (siblings[j], siblings[i]);
        for (int k = 0; k < siblings.Count; k++) siblings[k].Order = k;
        Session.Save();
        var id = row.Category.Id;
        RebuildRows();
        Grid.SelectedItem = _rows.FirstOrDefault(r => r.Category.Id == id);
    }

    private void OnToggleHidden(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        row.Category.Hidden = !row.Category.Hidden;
        Session.Save();
        RebuildRows();
    }

    private void OnDeleteCategory(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        int txns = Data.Transactions.Count(t => t.CategoryId == row.Category.Id);
        var msg = $"Delete \"{row.Category.Name}\"?\n\n" +
                  (txns > 0 ? $"Its {txns} transaction(s) will become uncategorised. " : "") +
                  "Any money assigned to it goes back to Ready to Assign. Linked goals and import rules are removed too.\n\nTip: hiding a category keeps its history.";
        if (!FormDialog.Confirm(Owner, msg, "Delete category")) return;
        Engine.DeleteCategory(row.Category);
        Session.Save();
        RebuildRows();
    }

    private void OnRenameGroup(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        var f = new FormDialog("Rename group").Text("name", "Group name", row.Group.Name);
        f.Validate = x => x.GetText("name").Length == 0 ? "Enter a name." : null;
        if (!f.ShowFor(Owner)) return;
        row.Group.Name = f.GetText("name");
        Session.Save();
        RebuildRows();
    }

    private void OnDeleteGroup(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        var cats = Data.Categories.Where(c => c.GroupId == row.Group.Id).ToList();
        var msg = $"Delete the group \"{row.Group.Name}\" and its {cats.Count} categor{(cats.Count == 1 ? "y" : "ies")}?\n\n" +
                  "Their transactions become uncategorised and assigned money returns to Ready to Assign.\n\nTip: to keep the categories, move them to another group first.";
        if (!FormDialog.Confirm(Owner, msg, "Delete group")) return;
        foreach (var c in cats) Engine.DeleteCategory(c);
        Data.Groups.Remove(row.Group);
        Session.Save();
        RebuildRows();
    }
}
