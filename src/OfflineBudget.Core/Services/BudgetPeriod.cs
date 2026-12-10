using System.Globalization;

namespace OfflineBudget.Core.Services;

/// <summary>
/// One budget period. With a pay day of 25 the period labelled "Nov 2026" runs 25 Nov – 24 Dec.
/// Index is (year * 12 + month - 1) of the month the period starts in.
/// </summary>
public readonly record struct BudgetPeriod(int Index, int StartDay)
{
    public int Year => Index / 12;
    public int Month => Index % 12 + 1;

    public DateOnly Start => new(Year, Month, StartDay);
    public DateOnly End => Next.Start.AddDays(-1);
    public BudgetPeriod Next => this with { Index = Index + 1 };
    public BudgetPeriod Previous => this with { Index = Index - 1 };

    public bool Contains(DateOnly d) => d >= Start && d <= End;

    public static BudgetPeriod ForDate(DateOnly d, int startDay)
    {
        startDay = Math.Clamp(startDay, 1, 28);
        int idx = d.Year * 12 + d.Month - 1;
        if (d.Day < startDay) idx--;
        return new BudgetPeriod(idx, startDay);
    }

    public string Label(CultureInfo culture) => StartDay == 1
        ? Start.ToString("MMMM yyyy", culture)
        : $"{Start.ToString("d MMM", culture)} – {End.ToString("d MMM yyyy", culture)}";

    public string ShortLabel(CultureInfo culture) => Start.ToString("MMM yy", culture);
}
