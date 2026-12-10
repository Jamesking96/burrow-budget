using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace OfflineBudget.Controls;

public sealed record BarItem(string Label, decimal Value, string? Detail = null);
public sealed record ColumnPair(string Label, decimal A, decimal B);

internal static class ChartText
{
    public static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    public static readonly Typeface Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    public static FormattedText Make(Visual v, string text, double size, Brush brush, bool bold = false) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold ? Bold : Face, size, brush, VisualTreeHelper.GetDpi(v).PixelsPerDip);

    public static Brush B(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    public static readonly Brush Label = B("#374151");
    public static readonly Brush Muted = B("#9CA3AF");
    public static readonly Brush Grid = B("#EEF0F3");
    public static readonly Pen GridPen = new(Grid, 1);
    public static readonly Brush[] Series = { B("#0F766E"), B("#14B8A6"), B("#0EA5E9"), B("#6366F1"), B("#F59E0B"), B("#EF4444"), B("#84CC16"), B("#EC4899") };
}

/// <summary>Horizontal bar chart: one labelled bar per item, value printed at the end.</summary>
public sealed class HBarChart : FrameworkElement
{
    private IReadOnlyList<BarItem> _items = Array.Empty<BarItem>();
    private Func<decimal, string> _format = v => v.ToString("N2");
    private const double RowH = 30, LabelW = 190, ValueW = 150;

    public void SetData(IReadOnlyList<BarItem> items, Func<decimal, string> format)
    {
        _items = items;
        _format = format;
        InvalidateMeasure();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size available) =>
        new(double.IsInfinity(available.Width) ? 600 : available.Width, Math.Max(40, _items.Count * RowH + 8));

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (_items.Count == 0)
        {
            dc.DrawText(ChartText.Make(this, "No spending in this period yet.", 13, ChartText.Muted), new Point(4, 10));
            return;
        }
        decimal max = Math.Max(_items.Max(i => i.Value), 0.01m);
        double barArea = Math.Max(40, ActualWidth - LabelW - ValueW);

        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            double y = i * RowH;
            var label = ChartText.Make(this, it.Label, 13, ChartText.Label);
            label.MaxTextWidth = LabelW - 12;
            label.MaxLineCount = 1;
            label.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(label, new Point(0, y + (RowH - label.Height) / 2));

            double w = Math.Max(2, (double)(it.Value / max) * barArea);
            var brush = ChartText.Series[i % ChartText.Series.Length];
            dc.DrawRoundedRectangle(brush, null, new Rect(LabelW, y + 7, w, RowH - 14), 3, 3);

            var text = _format(it.Value) + (it.Detail is null ? "" : "  " + it.Detail);
            var val = ChartText.Make(this, text, 12, ChartText.Label, bold: true);
            dc.DrawText(val, new Point(LabelW + w + 8, y + (RowH - val.Height) / 2));
        }
    }
}

/// <summary>Grouped column chart with two series (e.g. income vs spending) per period.</summary>
public sealed class ColumnChart : FrameworkElement
{
    private IReadOnlyList<ColumnPair> _items = Array.Empty<ColumnPair>();
    private Func<decimal, string> _format = v => v.ToString("N0");
    private static readonly Brush BrushA = ChartText.B("#0E8A5F");
    private static readonly Brush BrushB = ChartText.B("#94A3B8");

    public string SeriesA { get; set; } = "Income";
    public string SeriesB { get; set; } = "Spending";

    public void SetData(IReadOnlyList<ColumnPair> items, Func<decimal, string> format)
    {
        _items = items;
        _format = format;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size available) =>
        new(double.IsInfinity(available.Width) ? 600 : available.Width, 260);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        const double left = 70, bottom = 34, top = 30;
        double h = ActualHeight - bottom - top, w = ActualWidth - left - 10;
        if (_items.Count == 0 || h <= 0 || w <= 0) return;

        decimal max = Math.Max(_items.Max(i => Math.Max(i.A, i.B)), 1m);
        // Nice rounded axis maximum
        double mag = Math.Pow(10, Math.Floor(Math.Log10((double)max)));
        double niceMax = Math.Ceiling((double)max / mag) * mag;

        for (int g = 0; g <= 4; g++)
        {
            double v = niceMax * g / 4, y = top + h - h * g / 4;
            dc.DrawLine(ChartText.GridPen, new Point(left, y), new Point(left + w, y));
            var t = ChartText.Make(this, _format((decimal)v), 11, ChartText.Muted);
            dc.DrawText(t, new Point(left - t.Width - 8, y - t.Height / 2));
        }

        double slot = w / _items.Count, barW = Math.Min(22, slot * 0.32);
        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            double cx = left + slot * i + slot / 2;
            double ha = h * (double)it.A / niceMax, hb = h * (double)it.B / niceMax;
            if (ha > 0) dc.DrawRoundedRectangle(BrushA, null, new Rect(cx - barW - 1, top + h - ha, barW, ha), 2, 2);
            if (hb > 0) dc.DrawRoundedRectangle(BrushB, null, new Rect(cx + 1, top + h - hb, barW, hb), 2, 2);
            var lbl = ChartText.Make(this, it.Label, 11, ChartText.Label);
            dc.DrawText(lbl, new Point(cx - lbl.Width / 2, top + h + 8));
        }

        // Legend
        double lx = left;
        foreach (var (name, brush) in new[] { (SeriesA, BrushA), (SeriesB, BrushB) })
        {
            dc.DrawRoundedRectangle(brush, null, new Rect(lx, 6, 12, 12), 2, 2);
            var t = ChartText.Make(this, name, 12, ChartText.Label);
            dc.DrawText(t, new Point(lx + 18, 12 - t.Height / 2));
            lx += 18 + t.Width + 20;
        }
    }
}
