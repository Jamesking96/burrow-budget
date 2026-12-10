using System.Globalization;
using OfflineBudget.Core.Models;
using OfflineBudget.Core.Services;

namespace OfflineBudget.Mobile;

/// <summary>A value + label pair for pickers and action sheets.</summary>
public sealed record Combo(object? Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>The unlocked budget while the app is open. Cleared on lock.</summary>
public static class Session
{
    public static EncryptedStore? Store { get; private set; }
    public static BudgetData Data { get; private set; } = new();
    public static BudgetEngine Engine { get; private set; } = new(new BudgetData());
    public static bool IsOpen => Store is not null;

    /// <summary>The budget lives in the app's private storage, which other apps can't read and which is excluded from backups.</summary>
    public static string BudgetPath => Path.Combine(FileSystem.AppDataDirectory, "budget.obudget");

    /// <summary>Raised after any change so other tabs know to refresh.</summary>
    public static event Action? Changed;

    public static readonly Combo[] Currencies =
    {
        new("en-GB", "£  British pound"),
        new("en-IE", "€  Euro"),
        new("en-US", "$  US dollar"),
        new("en-CA", "$  Canadian dollar"),
        new("en-AU", "$  Australian dollar"),
        new("en-NZ", "$  New Zealand dollar"),
        new("en-IN", "₹  Indian rupee"),
        new("en-ZA", "R  South African rand"),
    };

    public static CultureInfo Culture
    {
        get
        {
            try { return CultureInfo.GetCultureInfo(Data.Settings.Culture); }
            catch { return CultureInfo.GetCultureInfo("en-GB"); }
        }
    }

    public static string CurrencySymbol => Culture.NumberFormat.CurrencySymbol;

    public static void Start(EncryptedStore store, BudgetData data)
    {
        Store = store;
        Data = data;
        Engine = new BudgetEngine(data);
    }

    public static void Save()
    {
        if (Store is null) return;
        try { Store.Save(Data); }
        catch (Exception ex) { _ = Ui.Alert("Couldn't save", ex.Message); }
    }

    /// <summary>Save, then tell every page to refresh.</summary>
    public static void Commit()
    {
        Save();
        Changed?.Invoke();
    }

    public static void Lock()
    {
        Save();
        Store?.Dispose();
        Store = null;
        Data = new BudgetData();
        Engine = new BudgetEngine(Data);
        Changed = null;
        App.ShowUnlock();
    }

    // ------------------------------------------------------------------ formatting

    public static string Money(decimal v) => v.ToString("C2", Culture);
    public static string MoneyShort(decimal v) => v.ToString("C0", Culture);
    public static string Date(DateOnly d) => d.ToString("d MMM yyyy", Culture);
    public static string DateLong(DateOnly d) => d.ToString("dddd d MMMM yyyy", Culture);

    public static bool TryParseMoney(string? text, out decimal value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (decimal.TryParse(text, NumberStyles.Currency, Culture, out value)) return true;
        return CsvImporter.TryParseAmount(text, out value);
    }

    public static string DaysAway(int days) => days switch
    {
        < -1 => $"{-days} days overdue",
        -1 => "1 day overdue",
        0 => "today",
        1 => "tomorrow",
        _ => $"in {days} days"
    };

    public static IEnumerable<Combo> CategoryChoices(bool includeIncome = true, bool includeNone = true)
    {
        if (includeNone) yield return new Combo(Guid.Empty, "— Uncategorised —");
        if (includeIncome) yield return new Combo(SystemIds.Income, "Income (Ready to Assign)");
        foreach (var g in Data.Groups.OrderBy(g => g.Order))
            foreach (var c in Data.Categories.Where(c => c.GroupId == g.Id && !c.Hidden).OrderBy(c => c.Order))
                yield return new Combo(c.Id, $"{g.Name}: {c.Name}");
    }

    public static IEnumerable<Combo> AccountChoices(bool includeClosed = false) =>
        Data.Accounts.Where(a => includeClosed || !a.Closed).OrderBy(a => a.Order).Select(a => new Combo(a.Id, a.Name));

    public static string AccountTypeLabel(AccountType t) => t switch
    {
        AccountType.Current => "Current account",
        AccountType.Savings => "Savings",
        AccountType.CreditCard => "Credit card",
        AccountType.Cash => "Cash",
        _ => t.ToString()
    };

    public static string FrequencyLabel(Frequency f) => f == Frequency.FourWeekly ? "Every 4 weeks" : f.ToString();
}
