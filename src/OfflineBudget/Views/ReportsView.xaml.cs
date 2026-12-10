using System.Windows;
using System.Windows.Controls;
using OfflineBudget.Controls;
using OfflineBudget.Core.Services;

namespace OfflineBudget.Views;

public partial class ReportsView : UserControl, IPage
{
    private BudgetPeriod _period;
    private bool _initialised;

    public ReportsView() => InitializeComponent();

    public void Refresh()
    {
        if (!_initialised || _period.StartDay != Session.Data.Settings.PayStartDay)
        {
            _period = Session.Engine.CurrentPeriod();
            _initialised = true;
        }
        Draw();
    }

    private void Draw()
    {
        var engine = Session.Engine;
        var culture = Session.Culture;
        PeriodLabel.Text = _period.Label(culture);

        var spend = engine.SpendingByCategory(_period);
        List<BarItem> bars;
        if (ByGroup.IsChecked == true)
            bars = spend.GroupBy(s => s.Group?.Name ?? "Other")
                .Select(g => new BarItem(g.Key, g.Sum(x => x.Spent)))
                .OrderByDescending(b => b.Value).ToList();
        else
            bars = spend.Select(s => new BarItem(s.Category.Name, s.Spent)).ToList();

        decimal total = bars.Sum(b => b.Value);
        bars = bars.Select(b => b with { Detail = total > 0 ? $"({b.Value / total:P0})" : null }).ToList();
        CategoryChart.SetData(bars, Session.Money);

        var summary = engine.Summarise(_period);
        UncatNote.Text = summary.UncategorisedCount > 0
            ? $"Plus {Session.Money(-summary.UncategorisedAmount)} across {summary.UncategorisedCount} uncategorised transaction(s), which aren't shown above."
            : "";

        var trend = engine.IncomeVsSpending(_period, 12);
        TrendChart.SetData(trend.Select(t => new ColumnPair(t.Period.ShortLabel(culture), t.Income, Math.Max(0, t.Spending))).ToList(),
            v => v.ToString("C0", culture));

        var cur = trend[^1];
        IncomeValue.Text = Session.Money(cur.Income);
        SpendValue.Text = Session.Money(cur.Spending);
        var net = cur.Income - cur.Spending;
        NetValue.Text = Session.Money(net);
        NetValue.Foreground = Palette.ForAmount(net);
        SavingsRate.Text = cur.Income > 0 ? $"{net / cur.Income:P0} of income" : "";
        var withData = trend.Where(t => t.Income != 0 || t.Spending != 0).ToList();
        AvgValue.Text = withData.Count == 0 ? Session.Money(0) : Session.Money(withData.Average(t => t.Spending));
    }

    private void OnPrev(object sender, RoutedEventArgs e) { _period = _period.Previous; Draw(); }
    private void OnNext(object sender, RoutedEventArgs e) { _period = _period.Next; Draw(); }
    private void OnToday(object sender, RoutedEventArgs e) { _period = Session.Engine.CurrentPeriod(); Draw(); }
    private void OnByGroupChanged(object sender, RoutedEventArgs e) { if (_initialised) Draw(); }
}
