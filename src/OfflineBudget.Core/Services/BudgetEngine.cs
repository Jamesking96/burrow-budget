using OfflineBudget.Core.Models;

namespace OfflineBudget.Core.Services;

public sealed class CategorySummary
{
    public required Category Category { get; init; }
    public decimal Assigned { get; set; }
    public decimal Activity { get; set; }
    /// <summary>Carry-over from earlier periods + assigned + activity. Negative = overspent.</summary>
    public decimal Available { get; set; }
    public decimal CarriedIn => Available - Assigned - Activity;
}

public sealed class PeriodSummary
{
    public required BudgetPeriod Period { get; init; }
    public decimal ReadyToAssign { get; set; }
    public decimal IncomeThisPeriod { get; set; }
    public decimal AssignedThisPeriod { get; set; }
    /// <summary>Net category spending this period, shown as a positive number for money out.</summary>
    public decimal SpentThisPeriod { get; set; }
    public int UncategorisedCount { get; set; }
    public decimal UncategorisedAmount { get; set; }
    public Dictionary<Guid, CategorySummary> Categories { get; } = new();
}

public sealed record CategorySpend(Category Category, CategoryGroup? Group, decimal Spent);
public sealed record PeriodTotals(BudgetPeriod Period, decimal Income, decimal Spending);
public sealed record UpcomingBill(RecurringBill Bill, DateOnly Due, int DaysAway);

/// <summary>
/// Zero-based (envelope) budgeting rules:
///  * Income and opening balances go to "Ready to Assign".
///  * You assign that money to categories each period until Ready to Assign is £0.
///  * Spending in a category reduces that category's Available.
///  * Whatever is left (or overspent) in a category carries over into the next period.
///  * Transfers between your accounts never affect the budget.
///  * Uncategorised spending is taken out of Ready to Assign until you categorise it.
/// </summary>
public sealed class BudgetEngine
{
    private readonly BudgetData _d;

    public BudgetEngine(BudgetData data) => _d = data;

    public BudgetData Data => _d;
    public int StartDay => _d.Settings.PayStartDay;

    public BudgetPeriod PeriodFor(DateOnly date) => BudgetPeriod.ForDate(date, StartDay);
    public BudgetPeriod CurrentPeriod() => PeriodFor(DateOnly.FromDateTime(DateTime.Today));

    // ------------------------------------------------------------------ summaries

    public PeriodSummary Summarise(BudgetPeriod p)
    {
        var s = new PeriodSummary { Period = p };
        foreach (var c in _d.Categories)
            s.Categories[c.Id] = new CategorySummary { Category = c };

        decimal incomeToDate = 0, uncategorisedToDate = 0;

        foreach (var a in _d.Assignments)
        {
            if (!s.Categories.TryGetValue(a.CategoryId, out var cs)) continue;
            if (a.Period <= p.Index) cs.Available += a.Amount;
            if (a.Period == p.Index) { cs.Assigned += a.Amount; s.AssignedThisPeriod += a.Amount; }
        }

        foreach (var t in _d.Transactions)
        {
            if (t.IsTransfer || t.Date > p.End) continue;
            bool inPeriod = t.Date >= p.Start;

            if (t.CategoryId == SystemIds.Income)
            {
                incomeToDate += t.Amount;
                if (inPeriod && !t.IsStartingBalance) s.IncomeThisPeriod += t.Amount;
            }
            else if (t.CategoryId is { } cid && s.Categories.TryGetValue(cid, out var cs))
            {
                cs.Available += t.Amount;
                if (inPeriod) { cs.Activity += t.Amount; s.SpentThisPeriod -= t.Amount; }
            }
            else
            {
                // Uncategorised (or a deleted category): comes out of Ready to Assign.
                uncategorisedToDate += t.Amount;
                if (inPeriod) { s.UncategorisedCount++; s.UncategorisedAmount += t.Amount; }
            }
        }

        // Money assigned in later periods is also already spoken for.
        decimal assignedAll = _d.Assignments.Where(a => _d.Categories.Any(c => c.Id == a.CategoryId)).Sum(a => a.Amount);
        s.ReadyToAssign = incomeToDate + uncategorisedToDate - assignedAll;
        return s;
    }

    public decimal AccountBalance(Guid accountId, DateOnly? asOf = null) =>
        _d.Transactions.Where(t => t.AccountId == accountId && (asOf is null || t.Date <= asOf)).Sum(t => t.Amount);

    public decimal NetWorth() =>
        _d.Accounts.Where(a => !a.Closed).Sum(a => AccountBalance(a.Id));

    // ------------------------------------------------------------------ assigning

    public decimal GetAssigned(Guid categoryId, BudgetPeriod p) =>
        _d.Assignments.Where(a => a.CategoryId == categoryId && a.Period == p.Index).Sum(a => a.Amount);

    public void SetAssigned(Guid categoryId, BudgetPeriod p, decimal amount)
    {
        _d.Assignments.RemoveAll(a => a.CategoryId == categoryId && a.Period == p.Index);
        if (amount != 0)
            _d.Assignments.Add(new Assignment { CategoryId = categoryId, Period = p.Index, Amount = decimal.Round(amount, 2) });
    }

    /// <summary>Copies last period's assigned amounts into any category that has nothing assigned yet. Returns the total added.</summary>
    public decimal CopyFromPrevious(BudgetPeriod p)
    {
        decimal added = 0;
        foreach (var c in _d.Categories.Where(c => !c.Hidden))
        {
            if (GetAssigned(c.Id, p) != 0) continue;
            var prev = GetAssigned(c.Id, p.Previous);
            if (prev == 0) continue;
            SetAssigned(c.Id, p, prev);
            added += prev;
        }
        return added;
    }

    /// <summary>Tops up every category that is overspent this period back to £0. Returns the total added.</summary>
    public decimal CoverOverspending(BudgetPeriod p)
    {
        var s = Summarise(p);
        decimal added = 0;
        foreach (var cs in s.Categories.Values.Where(c => c.Available < 0))
        {
            SetAssigned(cs.Category.Id, p, cs.Assigned - cs.Available);
            added -= cs.Available;
        }
        return added;
    }

    /// <summary>Bill payments falling inside the period, totalled by category.</summary>
    public Dictionary<Guid, decimal> BillsDueByCategory(BudgetPeriod p)
    {
        var result = new Dictionary<Guid, decimal>();
        foreach (var b in _d.Bills.Where(b => b.Active && b.CategoryId is not null))
        {
            int count = b.OccurrencesBetween(p.Start, p.End).Count();
            if (count == 0) continue;
            result.TryGetValue(b.CategoryId!.Value, out var cur);
            result[b.CategoryId.Value] = cur + count * b.Amount;
        }
        return result;
    }

    /// <summary>
    /// Makes sure each bill category has enough Available to cover the bills still due
    /// this period (bills already marked paid have moved on to their next due date and are
    /// already reflected in Available). Returns the total extra assigned.
    /// </summary>
    public decimal FundBills(BudgetPeriod p)
    {
        var s = Summarise(p);
        decimal added = 0;
        foreach (var (catId, stillDue) in BillsDueByCategory(p))
        {
            if (!s.Categories.TryGetValue(catId, out var cs)) continue;
            decimal shortfall = stillDue - cs.Available;
            if (shortfall <= 0) continue;
            SetAssigned(catId, p, cs.Assigned + shortfall);
            added += shortfall;
        }
        return added;
    }

    // ------------------------------------------------------------------ goals

    /// <summary>How much to assign this period to hit the goal on time (null if there is no target date).</summary>
    public decimal? GoalNeededThisPeriod(SavingsGoal g, BudgetPeriod p)
    {
        if (g.TargetDate is null) return null;
        var s = Summarise(p);
        if (!s.Categories.TryGetValue(g.CategoryId, out var cs)) return null;
        decimal before = cs.Available - cs.Assigned; // what we'd have without this period's assignment
        decimal remaining = g.Target - before;
        if (remaining <= 0) return 0;
        int periodsLeft = Math.Max(1, PeriodFor(g.TargetDate.Value).Index - p.Index + 1);
        var perPeriod = Math.Ceiling(remaining / periodsLeft * 100m) / 100m;
        return perPeriod;
    }

    public decimal GoalSaved(SavingsGoal g, BudgetPeriod p) =>
        Summarise(p).Categories.TryGetValue(g.CategoryId, out var cs) ? cs.Available : 0;

    // ------------------------------------------------------------------ bills

    public IEnumerable<UpcomingBill> UpcomingBills(DateOnly today, int days)
    {
        foreach (var b in _d.Bills.Where(b => b.Active).OrderBy(b => b.NextDue))
        {
            int away = b.NextDue.DayNumber - today.DayNumber;
            if (away <= days) yield return new UpcomingBill(b, b.NextDue, away);
        }
    }

    /// <summary>Records a payment for the bill's current due date and moves it to the next one.</summary>
    public Transaction? MarkBillPaid(RecurringBill bill, DateOnly? paidOn = null)
    {
        Transaction? t = null;
        if (bill.AccountId is { } acc)
        {
            t = new Transaction
            {
                AccountId = acc,
                Date = paidOn ?? bill.NextDue,
                Payee = bill.Name,
                Memo = "Recurring bill",
                Amount = -Math.Abs(bill.Amount),
                CategoryId = bill.CategoryId
            };
            _d.Transactions.Add(t);
        }
        bill.NextDue = RecurringBill.Step(bill.NextDue, bill.Frequency);
        return t;
    }

    // ------------------------------------------------------------------ transactions

    public Transaction AddStartingBalance(Account account, decimal amount, DateOnly date)
    {
        var t = new Transaction
        {
            AccountId = account.Id,
            Date = date,
            Payee = "Starting balance",
            Amount = amount,
            CategoryId = SystemIds.Income,
            IsStartingBalance = true
        };
        _d.Transactions.Add(t);
        return t;
    }

    /// <summary>Creates a linked pair of transactions moving money between two of your accounts.</summary>
    public (Transaction Out, Transaction In) CreateTransfer(Guid fromAccount, Guid toAccount, decimal amount, DateOnly date, string memo = "")
    {
        amount = Math.Abs(amount);
        var from = _d.FindAccount(fromAccount)?.Name ?? "?";
        var to = _d.FindAccount(toAccount)?.Name ?? "?";
        var outT = new Transaction { AccountId = fromAccount, Date = date, Amount = -amount, Payee = $"Transfer to {to}", Memo = memo, TransferAccountId = toAccount };
        var inT = new Transaction { AccountId = toAccount, Date = date, Amount = amount, Payee = $"Transfer from {from}", Memo = memo, TransferAccountId = fromAccount };
        outT.TransferPairId = inT.Id;
        inT.TransferPairId = outT.Id;
        _d.Transactions.Add(outT);
        _d.Transactions.Add(inT);
        return (outT, inT);
    }

    /// <summary>Deletes a transaction (and its transfer partner, if any).</summary>
    public void DeleteTransaction(Transaction t)
    {
        _d.Transactions.Remove(t);
        if (t.TransferPairId is { } pair)
            _d.Transactions.RemoveAll(x => x.Id == pair);
    }

    public void DeleteCategory(Category c)
    {
        _d.Categories.Remove(c);
        _d.Assignments.RemoveAll(a => a.CategoryId == c.Id);
        foreach (var t in _d.Transactions.Where(t => t.CategoryId == c.Id)) t.CategoryId = null;
        foreach (var b in _d.Bills.Where(b => b.CategoryId == c.Id)) b.CategoryId = null;
        _d.Rules.RemoveAll(r => r.CategoryId == c.Id);
        _d.Goals.RemoveAll(g => g.CategoryId == c.Id);
    }

    /// <summary>Applies the first matching import rule to a bank description.</summary>
    public (Guid? CategoryId, string Payee) ApplyRules(string description)
    {
        foreach (var r in _d.Rules)
        {
            if (string.IsNullOrWhiteSpace(r.Contains)) continue;
            if (description.Contains(r.Contains, StringComparison.OrdinalIgnoreCase))
                return (r.CategoryId, string.IsNullOrWhiteSpace(r.RenamePayee) ? description : r.RenamePayee!);
        }
        return (null, description);
    }

    // ------------------------------------------------------------------ receipt scanning helpers

    private static readonly string[] SystemPayees = { "Starting balance", "Balance adjustment" };

    /// <summary>Payee names you've used before (and rule texts), for matching against scanned receipts.</summary>
    public List<string> KnownPayees() =>
        _d.Transactions.Where(t => !t.IsTransfer && !SystemPayees.Contains(t.Payee)).Select(t => t.Payee)
            .Concat(_d.Rules.Select(r => r.RenamePayee ?? r.Contains))
            .Where(p => !string.IsNullOrWhiteSpace(p) && p.Trim().Length >= 3)
            .Select(p => p.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Best category for a payee: an import rule first, otherwise the category you used last time.</summary>
    public Guid? SuggestCategory(string payee)
    {
        if (string.IsNullOrWhiteSpace(payee)) return null;
        var (ruleCat, _) = ApplyRules(payee);
        if (ruleCat is not null) return ruleCat;
        return _d.Transactions
            .Where(t => t.CategoryId is not null && !t.IsTransfer && t.Payee.Equals(payee, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(t => t.Date)
            .Select(t => t.CategoryId)
            .FirstOrDefault();
    }

    /// <summary>An existing transaction that looks like the same payment (same amount, within 4 days), e.g. already imported from a bank CSV.</summary>
    public Transaction? FindLikelyDuplicate(Guid accountId, decimal amount, DateOnly date) =>
        _d.Transactions.FirstOrDefault(t => t.AccountId == accountId && t.Amount == amount && Math.Abs(t.Date.DayNumber - date.DayNumber) <= 4);

    // ------------------------------------------------------------------ reports

    public List<CategorySpend> SpendingByCategory(BudgetPeriod p)
    {
        var s = Summarise(p);
        return s.Categories.Values
            .Where(c => c.Activity < 0)
            .Select(c => new CategorySpend(c.Category, _d.Groups.FirstOrDefault(g => g.Id == c.Category.GroupId), -c.Activity))
            .OrderByDescending(x => x.Spent)
            .ToList();
    }

    public List<PeriodTotals> IncomeVsSpending(BudgetPeriod last, int count)
    {
        var list = new List<PeriodTotals>();
        for (int i = count - 1; i >= 0; i--)
        {
            var p = last with { Index = last.Index - i };
            decimal income = 0, spend = 0;
            foreach (var t in _d.Transactions)
            {
                if (t.IsTransfer || !p.Contains(t.Date)) continue;
                if (t.CategoryId == SystemIds.Income) { if (!t.IsStartingBalance) income += t.Amount; }
                else spend -= t.Amount;
            }
            list.Add(new PeriodTotals(p, income, spend));
        }
        return list;
    }
}
