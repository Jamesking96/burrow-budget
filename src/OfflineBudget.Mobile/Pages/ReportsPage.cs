using OfflineBudget.Core.Services;

namespace OfflineBudget.Mobile.Pages;

public sealed class ReportsPage : RefreshingPage
{
    private BudgetPeriod _period;
    private bool _set;
    private bool _byGroup;
    private readonly Label _periodLabel = Ui.L("", 17, Ui.Text, bold: true);
    private readonly Label _totals = Ui.L("", 14, Ui.Text);
    private readonly Label _uncat = Ui.L("", 12, Ui.Muted);
    private readonly HBarDrawable _bars = new();
    private readonly GraphicsView _barsView;
    private readonly ColumnDrawable _columns = new();
    private readonly GraphicsView _columnsView;

    public ReportsPage() : base("Reports")
    {
        ToolbarItems.Add(Ui.Tool("Categories / groups", () => { _byGroup = !_byGroup; RefreshNow(); }, ToolbarItemOrder.Secondary));
        _barsView = new GraphicsView { Drawable = _bars, HeightRequest = 100 };
        _columnsView = new GraphicsView { Drawable = _columns, HeightRequest = 240 };

        var nav = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) } };
        _periodLabel.HorizontalTextAlignment = TextAlignment.Center;
        _periodLabel.VerticalOptions = LayoutOptions.Center;
        nav.Add(Ui.SmallButton("‹", () => { _period = _period.Previous; RefreshNow(); }));
        nav.Add(_periodLabel, 1);
        nav.Add(Ui.SmallButton("›", () => { _period = _period.Next; RefreshNow(); }), 2);

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(14, 12, 14, 30),
                Spacing = 12,
                Children =
                {
                    nav,
                    Ui.Card(_totals),
                    Ui.Card(new VerticalStackLayout { Spacing = 6, Children = { Ui.L("Spending by category", 15, Ui.Text, bold: true), _barsView, _uncat } }),
                    Ui.Card(new VerticalStackLayout { Spacing = 6, Children = { Ui.L("Income vs spending (last 6 periods)", 15, Ui.Text, bold: true), _columnsView } })
                }
            }
        };
    }

    protected override void Refresh()
    {
        var engine = Session.Engine;
        if (!_set || _period.StartDay != Session.Data.Settings.PayStartDay) { _period = engine.CurrentPeriod(); _set = true; }
        var culture = Session.Culture;
        _periodLabel.Text = _period.Label(culture);

        var spend = engine.SpendingByCategory(_period);
        var items = _byGroup
            ? spend.GroupBy(s => s.Group?.Name ?? "Other").Select(g => (g.Key, g.Sum(x => x.Spent))).OrderByDescending(x => x.Item2).ToList()
            : spend.Select(s => (s.Category.Name, s.Spent)).ToList();
        decimal total = items.Sum(i => i.Item2);
        _bars.Items = items.Select(i => (i.Item1, i.Item2, Session.Money(i.Item2) + (total > 0 ? $" ({i.Item2 / total:P0})" : ""))).ToList();
        _barsView.HeightRequest = Math.Max(40, _bars.Items.Count * HBarDrawable.RowHeight + 6);
        _barsView.Invalidate();

        var s = engine.Summarise(_period);
        _uncat.Text = s.UncategorisedCount > 0 ? $"Plus {Session.Money(-s.UncategorisedAmount)} in {s.UncategorisedCount} uncategorised transaction(s)." : "";

        var trend = engine.IncomeVsSpending(_period, 6);
        _columns.Items = trend.Select(t => (t.Period.ShortLabel(culture), t.Income, Math.Max(0, t.Spending))).ToList();
        _columns.Format = v => v.ToString("C0", culture);
        _columnsView.Invalidate();

        var cur = trend[^1];
        var net = cur.Income - cur.Spending;
        _totals.Text = $"Income {Session.Money(cur.Income)}\nSpending {Session.Money(cur.Spending)}\nLeft over {Session.Money(net)}" +
                       (cur.Income > 0 ? $" ({net / cur.Income:P0} of income)" : "");
    }
}

/// <summary>Horizontal bars drawn with MAUI Graphics (no chart library).</summary>
public sealed class HBarDrawable : IDrawable
{
    public const float RowHeight = 34;
    public List<(string Label, decimal Value, string Text)> Items { get; set; } = new();
    private static readonly Color[] Palette = { Color.FromArgb("#0F766E"), Color.FromArgb("#14B8A6"), Color.FromArgb("#0EA5E9"), Color.FromArgb("#6366F1"), Color.FromArgb("#F59E0B"), Color.FromArgb("#EF4444"), Color.FromArgb("#84CC16"), Color.FromArgb("#EC4899") };

    public void Draw(ICanvas canvas, RectF rect)
    {
        if (Items.Count == 0)
        {
            canvas.FontColor = Ui.Muted; canvas.FontSize = 14;
            canvas.DrawString("No spending in this period yet.", rect.X, rect.Y + 10, rect.Width, 20, HorizontalAlignment.Left, VerticalAlignment.Center);
            return;
        }
        decimal max = Math.Max(Items.Max(i => i.Value), 0.01m);
        float labelW = Math.Min(130, rect.Width * 0.36f), valueW = 120;
        float barArea = Math.Max(20, rect.Width - labelW - valueW);
        for (int i = 0; i < Items.Count; i++)
        {
            var (label, value, text) = Items[i];
            float y = rect.Y + i * RowHeight;
            canvas.FontColor = Ui.Text; canvas.FontSize = 13;
            canvas.DrawString(label, rect.X, y, labelW - 8, RowHeight, HorizontalAlignment.Left, VerticalAlignment.Center, TextFlow.ClipBounds);
            float w = Math.Max(2, (float)(value / max) * barArea);
            canvas.FillColor = Palette[i % Palette.Length];
            canvas.FillRoundedRectangle(rect.X + labelW, y + 9, w, RowHeight - 18, 3);
            canvas.FontSize = 12;
            canvas.DrawString(text, rect.X + labelW + w + 6, y, valueW + 40, RowHeight, HorizontalAlignment.Left, VerticalAlignment.Center);
        }
    }
}

/// <summary>Paired columns (income vs spending) per period.</summary>
public sealed class ColumnDrawable : IDrawable
{
    public List<(string Label, decimal A, decimal B)> Items { get; set; } = new();
    public Func<decimal, string> Format { get; set; } = v => v.ToString("N0");
    private static readonly Color A = Color.FromArgb("#0E8A5F"), B = Color.FromArgb("#94A3B8");

    public void Draw(ICanvas canvas, RectF rect)
    {
        if (Items.Count == 0) return;
        const float left = 58, bottom = 26, top = 26;
        float h = rect.Height - bottom - top, w = rect.Width - left - 4;
        decimal max = Math.Max(Items.Max(i => Math.Max(i.A, i.B)), 1m);
        double mag = Math.Pow(10, Math.Floor(Math.Log10((double)max)));
        double niceMax = Math.Ceiling((double)max / mag) * mag;

        canvas.FontSize = 10;
        for (int g = 0; g <= 4; g++)
        {
            float y = rect.Y + top + h - h * g / 4f;
            canvas.StrokeColor = Ui.Line; canvas.StrokeSize = 1;
            canvas.DrawLine(rect.X + left, y, rect.X + left + w, y);
            canvas.FontColor = Ui.Muted;
            canvas.DrawString(Format((decimal)(niceMax * g / 4)), rect.X, y - 8, left - 6, 16, HorizontalAlignment.Right, VerticalAlignment.Center);
        }
        float slot = w / Items.Count, barW = Math.Min(18, slot * 0.3f);
        for (int i = 0; i < Items.Count; i++)
        {
            var it = Items[i];
            float cx = rect.X + left + slot * i + slot / 2;
            float ha = (float)(h * (double)it.A / niceMax), hb = (float)(h * (double)it.B / niceMax);
            canvas.FillColor = A; if (ha > 0) canvas.FillRoundedRectangle(cx - barW - 1, rect.Y + top + h - ha, barW, ha, 2);
            canvas.FillColor = B; if (hb > 0) canvas.FillRoundedRectangle(cx + 1, rect.Y + top + h - hb, barW, hb, 2);
            canvas.FontColor = Ui.Text; canvas.FontSize = 11;
            canvas.DrawString(it.Label, cx - slot / 2, rect.Y + top + h + 4, slot, 18, HorizontalAlignment.Center, VerticalAlignment.Top);
        }
        // legend
        canvas.FillColor = A; canvas.FillRoundedRectangle(rect.X + left, rect.Y + 4, 10, 10, 2);
        canvas.FontColor = Ui.Text; canvas.FontSize = 11;
        canvas.DrawString("Income", rect.X + left + 14, rect.Y, 60, 18, HorizontalAlignment.Left, VerticalAlignment.Center);
        canvas.FillColor = B; canvas.FillRoundedRectangle(rect.X + left + 76, rect.Y + 4, 10, 10, 2);
        canvas.DrawString("Spending", rect.X + left + 90, rect.Y, 70, 18, HorizontalAlignment.Left, VerticalAlignment.Center);
    }
}
