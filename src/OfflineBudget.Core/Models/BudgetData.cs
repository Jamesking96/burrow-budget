namespace OfflineBudget.Core.Models;

/// <summary>Well-known ids for built-in pseudo categories.</summary>
public static class SystemIds
{
    /// <summary>Transactions in this "category" are income and go to Ready to Assign.</summary>
    public static readonly Guid Income = new("00000000-0000-0000-0000-000000000001");
}

public enum AccountType { Current, Savings, CreditCard, Cash }

/// <summary>
/// Anything that can be synced between devices. <see cref="Modified"/> is stamped automatically
/// on save (see <see cref="Services.SyncMerge.StampChanges"/>) so the UI code never has to set it.
/// </summary>
public interface ISyncRecord
{
    DateTime Modified { get; set; }
    string SyncKey { get; }
}

/// <summary>Remembers that a record was deleted, so a merge doesn't bring it back from the other device.</summary>
public sealed class Tombstone
{
    public string Key { get; set; } = "";
    public DateTime DeletedUtc { get; set; }
}

public enum Frequency { Weekly, Fortnightly, FourWeekly, Monthly, Quarterly, Yearly }

public sealed class Settings : ISyncRecord
{
    public DateTime Modified { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string SyncKey => "S";

    /// <summary>Day of the month your pay arrives (1-28). Budget periods run from this day to the day before it next month.</summary>
    public int PayStartDay { get; set; } = 1;

    /// <summary>Culture used for currency formatting. en-GB gives £.</summary>
    public string Culture { get; set; } = "en-GB";

    /// <summary>Lock the app after this many idle minutes. 0 = never.</summary>
    public int AutoLockMinutes { get; set; } = 10;

    /// <summary>How many days ahead bills count as "upcoming".</summary>
    public int BillReminderDays { get; set; } = 7;
}

public sealed class Account : ISyncRecord
{
    public DateTime Modified { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string SyncKey => "Acc:" + Id;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public AccountType Type { get; set; } = AccountType.Current;
    public bool Closed { get; set; }
    public int Order { get; set; }
}

public sealed class CategoryGroup : ISyncRecord
{
    public DateTime Modified { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string SyncKey => "Grp:" + Id;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public int Order { get; set; }
}

public sealed class Category : ISyncRecord
{
    public DateTime Modified { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string SyncKey => "Cat:" + Id;

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid GroupId { get; set; }
    public string Name { get; set; } = "";
    public bool Hidden { get; set; }
    public int Order { get; set; }
}

public sealed class Transaction : ISyncRecord
{
    public DateTime Modified { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string SyncKey => "Tx:" + Id;

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AccountId { get; set; }
    public DateOnly Date { get; set; }
    public string Payee { get; set; } = "";
    public string Memo { get; set; } = "";

    /// <summary>Signed amount: negative = money out, positive = money in.</summary>
    public decimal Amount { get; set; }

    /// <summary>Envelope category, <see cref="SystemIds.Income"/> for income, or null if uncategorised.</summary>
    public Guid? CategoryId { get; set; }

    /// <summary>For transfers: the other account. Transfers never touch the budget.</summary>
    public Guid? TransferAccountId { get; set; }

    /// <summary>For transfers: id of the matching transaction in the other account.</summary>
    public Guid? TransferPairId { get; set; }

    /// <summary>Fingerprint of the CSV row this came from, used to skip duplicates on re-import.</summary>
    public string? ImportFingerprint { get; set; }

    /// <summary>The opening-balance entry created with an account. Counts towards Ready to Assign but not towards "income" in reports.</summary>
    public bool IsStartingBalance { get; set; }

    public bool IsTransfer => TransferAccountId.HasValue;
}

/// <summary>Money assigned to a category within a single budget period.</summary>
public sealed class Assignment : ISyncRecord
{
    public DateTime Modified { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string SyncKey => $"Asg:{Period}:{CategoryId}";

    /// <summary>Period index, see <see cref="Services.BudgetPeriod.Index"/>.</summary>
    public int Period { get; set; }
    public Guid CategoryId { get; set; }
    public decimal Amount { get; set; }
}

public sealed class RecurringBill : ISyncRecord
{
    public DateTime Modified { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string SyncKey => "Bill:" + Id;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    /// <summary>Positive amount of each payment.</summary>
    public decimal Amount { get; set; }
    public Frequency Frequency { get; set; } = Frequency.Monthly;
    public DateOnly NextDue { get; set; }
    public Guid? CategoryId { get; set; }
    public Guid? AccountId { get; set; }
    public bool IsSubscription { get; set; }
    public bool Active { get; set; } = true;

    public static DateOnly Step(DateOnly date, Frequency f) => f switch
    {
        Frequency.Weekly => date.AddDays(7),
        Frequency.Fortnightly => date.AddDays(14),
        Frequency.FourWeekly => date.AddDays(28),
        Frequency.Monthly => date.AddMonths(1),
        Frequency.Quarterly => date.AddMonths(3),
        Frequency.Yearly => date.AddYears(1),
        _ => date.AddMonths(1)
    };

    /// <summary>All due dates of this bill in [from, to], starting from NextDue.</summary>
    public IEnumerable<DateOnly> OccurrencesBetween(DateOnly from, DateOnly to)
    {
        var d = NextDue;
        int guard = 0;
        while (d <= to && guard++ < 1000)
        {
            if (d >= from) yield return d;
            d = Step(d, Frequency);
        }
    }

    /// <summary>Approximate cost per month, for summaries.</summary>
    public decimal MonthlyEquivalent => Frequency switch
    {
        Frequency.Weekly => Amount * 52m / 12m,
        Frequency.Fortnightly => Amount * 26m / 12m,
        Frequency.FourWeekly => Amount * 13m / 12m,
        Frequency.Monthly => Amount,
        Frequency.Quarterly => Amount / 3m,
        Frequency.Yearly => Amount / 12m,
        _ => Amount
    };
}

public sealed class SavingsGoal : ISyncRecord
{
    public DateTime Modified { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string SyncKey => "Goal:" + Id;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public decimal Target { get; set; }
    public DateOnly? TargetDate { get; set; }
    /// <summary>The envelope category that holds this goal's money.</summary>
    public Guid CategoryId { get; set; }
}

/// <summary>Auto-categorisation rule applied when importing CSVs.</summary>
public sealed class ImportRule : ISyncRecord
{
    public DateTime Modified { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string SyncKey => "Rule:" + Id;

    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Case-insensitive text the payee/description must contain.</summary>
    public string Contains { get; set; } = "";
    public Guid CategoryId { get; set; }
    /// <summary>Optional tidy payee name to use instead of the bank's description.</summary>
    public string? RenamePayee { get; set; }
}

/// <summary>A saved column mapping for a bank CSV format the user mapped by hand.</summary>
public sealed class CsvMapping : ISyncRecord
{
    public DateTime Modified { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string SyncKey => "Map:" + HeaderSignature;

    public string Name { get; set; } = "";
    public string HeaderSignature { get; set; } = "";
    public int DateColumn { get; set; } = -1;
    public int PayeeColumn { get; set; } = -1;
    public int MemoColumn { get; set; } = -1;
    public int AmountColumn { get; set; } = -1;
    public int DebitColumn { get; set; } = -1;
    public int CreditColumn { get; set; } = -1;
    public bool HasHeader { get; set; } = true;
    /// <summary>If true, a positive value in the Amount column means money OUT (some credit card exports).</summary>
    public bool InvertAmount { get; set; }
}

/// <summary>The whole budget. This object is serialised to JSON, compressed and encrypted.</summary>
public sealed class BudgetData
{
    public int Version { get; set; } = 1;

    /// <summary>Identifies this budget across devices, so two unrelated budgets are never merged. Empty for files made before sync existed.</summary>
    public Guid BudgetId { get; set; }

    /// <summary>Content hash of every record at the last save, used to detect what changed (for sync).</summary>
    public Dictionary<string, string> SyncHashes { get; set; } = new();

    /// <summary>Deleted records, so a merge doesn't resurrect them.</summary>
    public List<Tombstone> Tombstones { get; set; } = new();
    public Settings Settings { get; set; } = new();
    public List<Account> Accounts { get; set; } = new();
    public List<CategoryGroup> Groups { get; set; } = new();
    public List<Category> Categories { get; set; } = new();
    public List<Transaction> Transactions { get; set; } = new();
    public List<Assignment> Assignments { get; set; } = new();
    public List<RecurringBill> Bills { get; set; } = new();
    public List<SavingsGoal> Goals { get; set; } = new();
    public List<ImportRule> Rules { get; set; } = new();
    public List<CsvMapping> CsvMappings { get; set; } = new();

    public Category? FindCategory(Guid? id) => id is null ? null : Categories.FirstOrDefault(c => c.Id == id);
    public Account? FindAccount(Guid? id) => id is null ? null : Accounts.FirstOrDefault(a => a.Id == id);

    public string CategoryName(Guid? id)
    {
        if (id is null) return "";
        if (id == SystemIds.Income) return "Income (Ready to Assign)";
        return FindCategory(id)?.Name ?? "(deleted)";
    }

    public enum StarterSet { UK, General, Empty }

    /// <summary>A sensible starter set of envelopes for a new budget (UK names by default).</summary>
    public static BudgetData CreateStarter(int payStartDay, StarterSet set = StarterSet.UK)
    {
        var data = new BudgetData { BudgetId = Guid.NewGuid() };
        data.Settings.PayStartDay = Math.Clamp(payStartDay, 1, 28);

        void Group(string name, params string[] cats)
        {
            var g = new CategoryGroup { Name = name, Order = data.Groups.Count };
            data.Groups.Add(g);
            int i = 0;
            foreach (var c in cats)
                data.Categories.Add(new Category { GroupId = g.Id, Name = c, Order = i++ });
        }

        if (set == StarterSet.Empty) return data;
        if (set == StarterSet.UK)
            Group("Bills", "Rent / Mortgage", "Council Tax", "Energy", "Water", "Broadband & Phone", "TV Licence", "Insurance");
        else
            Group("Bills", "Rent / Mortgage", "Utilities", "Internet & Phone", "Insurance", "Property Tax");
        Group("Everyday", "Groceries", "Transport / Fuel", "Eating Out", "Household", "Personal Care");
        Group("Subscriptions", "Streaming", "Software & Apps");
        Group("Savings Goals", "Emergency Fund");
        Group("Fun", "Entertainment", "Hobbies", "Gifts");
        Group("Irregular", "Clothing", "Car Maintenance", "Holidays");
        return data;
    }
}
