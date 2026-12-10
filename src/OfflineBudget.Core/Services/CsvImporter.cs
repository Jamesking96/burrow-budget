using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using OfflineBudget.Core.Models;

namespace OfflineBudget.Core.Services;

public sealed class ImportRow
{
    public DateOnly Date { get; set; }
    public string Payee { get; set; } = "";
    public string RawDescription { get; set; } = "";
    public string Memo { get; set; } = "";
    public decimal Amount { get; set; }
    public Guid? CategoryId { get; set; }
    public bool IsDuplicate { get; set; }
    public bool Include { get; set; } = true;
    public string Fingerprint { get; set; } = "";
}

public sealed record DetectionResult(string FormatName, CsvMapping Mapping);

/// <summary>A known bank export layout, matched by its header names.</summary>
public sealed record BankProfile(
    string Name,
    string[] Signature,
    string Date,
    string[] Payee,
    string? Memo = null,
    string? Amount = null,
    string? Debit = null,
    string? Credit = null);

/// <summary>
/// Parses bank CSV exports (files you download yourself from online banking) into transactions.
/// Purely local text parsing – no bank connections or network access of any kind.
/// </summary>
public static class CsvImporter
{
    private static readonly CultureInfo GB = CultureInfo.GetCultureInfo("en-GB");

    /// <summary>
    /// Header layouts for UK banks. Banks do change their exports from time to time; if a file
    /// isn't recognised the generic detector or the manual column mapper takes over.
    /// </summary>
    public static readonly BankProfile[] Profiles =
    {
        new("Monzo", new[] { "transaction id", "date", "name", "amount" },
            Date: "date", Payee: new[] { "name", "description" }, Memo: "notes and #tags", Amount: "amount"),
        new("Starling", new[] { "counter party", "amount (gbp)" },
            Date: "date", Payee: new[] { "counter party" }, Memo: "reference", Amount: "amount (gbp)"),
        new("Barclays", new[] { "number", "date", "account", "amount", "memo" },
            Date: "date", Payee: new[] { "memo" }, Memo: "subcategory", Amount: "amount"),
        new("Lloyds / Halifax", new[] { "transaction date", "transaction description", "debit amount", "credit amount" },
            Date: "transaction date", Payee: new[] { "transaction description" }, Memo: "transaction type", Debit: "debit amount", Credit: "credit amount"),
        new("NatWest / RBS", new[] { "date", "type", "description", "value", "balance" },
            Date: "date", Payee: new[] { "description" }, Memo: "type", Amount: "value"),
        new("Santander", new[] { "date", "description", "money in", "money out" },
            Date: "date", Payee: new[] { "description" }, Credit: "money in", Debit: "money out"),
        new("HSBC", new[] { "date", "description", "amount" },
            Date: "date", Payee: new[] { "description" }, Amount: "amount"),
    };

    private static readonly string[] DateNames = { "date", "transaction date", "posted date", "posting date", "completed date", "value date" };
    private static readonly string[] PayeeNames = { "name", "counter party", "payee", "description", "transaction description", "merchant", "details", "narrative", "memo" };
    private static readonly string[] MemoNames = { "reference", "notes", "memo", "type", "transaction type" };
    private static readonly string[] AmountNames = { "amount", "amount (gbp)", "value", "amount gbp", "transaction amount" };
    private static readonly string[] DebitNames = { "debit amount", "money out", "paid out", "debit", "out", "withdrawals" };
    private static readonly string[] CreditNames = { "credit amount", "money in", "paid in", "credit", "in", "deposits" };

    // ------------------------------------------------------------------ CSV text parsing

    public static List<string[]> Parse(string text)
    {
        if (text.Length > 0 && text[0] == '﻿') text = text[1..];
        char delim = DetectDelimiter(text);
        var rows = new List<string[]>();
        var row = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else inQuotes = false;
                }
                else field.Append(ch);
            }
            else if (ch == '"') inQuotes = true;
            else if (ch == delim) { row.Add(field.ToString()); field.Clear(); }
            else if (ch == '\r' || ch == '\n')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(field.ToString()); field.Clear();
                if (row.Any(f => f.Trim().Length > 0)) rows.Add(row.ToArray());
                row.Clear();
            }
            else field.Append(ch);
        }
        row.Add(field.ToString());
        if (row.Any(f => f.Trim().Length > 0)) rows.Add(row.ToArray());
        return rows;
    }

    private static char DetectDelimiter(string text)
    {
        var firstLine = text.Split('\n', 2)[0];
        var candidates = new[] { ',', ';', '\t' };
        return candidates.OrderByDescending(c => firstLine.Count(x => x == c)).First();
    }

    public static string Normalise(string header) =>
        Regex.Replace(header.Trim().Trim('"', '\'', '﻿').ToLowerInvariant(), @"\s+", " ");

    public static string HeaderSignature(string[] header) => string.Join("|", header.Select(Normalise));

    // ------------------------------------------------------------------ format detection

    public static DetectionResult? Detect(List<string[]> rows, IEnumerable<CsvMapping>? saved = null)
    {
        if (rows.Count == 0) return null;
        var header = rows[0].Select(Normalise).ToArray();
        var signature = string.Join("|", header);

        // 1. A mapping the user saved for this exact header
        var savedMatch = saved?.FirstOrDefault(m => m.HeaderSignature == signature);
        if (savedMatch is not null) return new DetectionResult(savedMatch.Name, savedMatch);

        int Col(string? name) => name is null ? -1 : Array.IndexOf(header, name);

        // 2. Known UK bank layouts
        foreach (var p in Profiles)
        {
            if (!p.Signature.All(s => header.Contains(s))) continue;
            var m = new CsvMapping
            {
                Name = p.Name,
                HeaderSignature = signature,
                HasHeader = true,
                DateColumn = Col(p.Date),
                PayeeColumn = p.Payee.Select(Col).FirstOrDefault(i => i >= 0, -1),
                MemoColumn = Col(p.Memo),
                AmountColumn = Col(p.Amount),
                DebitColumn = Col(p.Debit),
                CreditColumn = Col(p.Credit)
            };
            if (IsUsable(m)) return new DetectionResult(p.Name, m);
        }

        // 3. Generic header names
        int Find(string[] names) => names.Select(n => Array.IndexOf(header, n)).FirstOrDefault(i => i >= 0, -1);
        var g = new CsvMapping
        {
            Name = "Detected columns",
            HeaderSignature = signature,
            HasHeader = true,
            DateColumn = Find(DateNames),
            PayeeColumn = Find(PayeeNames),
            AmountColumn = Find(AmountNames),
            DebitColumn = Find(DebitNames),
            CreditColumn = Find(CreditNames)
        };
        g.MemoColumn = MemoNames.Select(n => Array.IndexOf(header, n)).FirstOrDefault(i => i >= 0 && i != g.PayeeColumn, -1);
        if (g.AmountColumn >= 0) { g.DebitColumn = -1; g.CreditColumn = -1; }
        if (IsUsable(g)) return new DetectionResult("Generic (detected from headers)", g);

        // 4. No header row (e.g. some HSBC exports: date, description, amount)
        var first = rows[0];
        if (TryParseDate(first[0], out _))
        {
            int amountCol = -1, payeeCol = -1;
            for (int i = first.Length - 1; i >= 1; i--)
                if (amountCol < 0 && TryParseAmount(first[i], out _)) amountCol = i;
            for (int i = 1; i < first.Length; i++)
                if (i != amountCol && !TryParseAmount(first[i], out _) && first[i].Trim().Length > 0) { payeeCol = i; break; }
            var h = new CsvMapping { Name = "No header (date, description, amount)", HasHeader = false, HeaderSignature = "", DateColumn = 0, PayeeColumn = payeeCol, AmountColumn = amountCol };
            if (IsUsable(h)) return new DetectionResult(h.Name, h);
        }
        return null;
    }

    public static bool IsUsable(CsvMapping m) =>
        m.DateColumn >= 0 && m.PayeeColumn >= 0 && (m.AmountColumn >= 0 || m.DebitColumn >= 0 || m.CreditColumn >= 0);

    // ------------------------------------------------------------------ conversion

    /// <param name="culture">Used to decide whether ambiguous dates like 03/04 are day-first (UK, default) or month-first (US).</param>
    public static List<ImportRow> Convert(List<string[]> rows, CsvMapping m, out int skipped, CultureInfo? culture = null)
    {
        skipped = 0;
        var result = new List<ImportRow>();
        var seen = new Dictionary<string, int>();

        foreach (var r in rows.Skip(m.HasHeader ? 1 : 0))
        {
            string Cell(int i) => i >= 0 && i < r.Length ? r[i].Trim() : "";

            if (!TryParseDate(Cell(m.DateColumn), out var date, culture)) { skipped++; continue; }

            decimal amount;
            if (m.AmountColumn >= 0)
            {
                if (!TryParseAmount(Cell(m.AmountColumn), out amount)) { skipped++; continue; }
                if (m.InvertAmount) amount = -amount;
            }
            else
            {
                TryParseAmount(Cell(m.DebitColumn), out var debit);
                TryParseAmount(Cell(m.CreditColumn), out var credit);
                amount = Math.Abs(credit) - Math.Abs(debit);
            }
            if (amount == 0) { skipped++; continue; }

            var desc = CleanText(Cell(m.PayeeColumn));
            var memo = m.MemoColumn >= 0 ? CleanText(Cell(m.MemoColumn)) : "";

            var key = $"{date:yyyyMMdd}|{amount.ToString("0.00", CultureInfo.InvariantCulture)}|{desc.ToUpperInvariant()}";
            seen.TryGetValue(key, out int n);
            seen[key] = n + 1;

            result.Add(new ImportRow
            {
                Date = date,
                RawDescription = desc,
                Payee = desc,
                Memo = memo,
                Amount = amount,
                Fingerprint = $"{key}|{n}"
            });
        }
        return result;
    }

    /// <summary>
    /// Flags rows already in the account: exact re-imports by fingerprint, and transactions you
    /// entered by hand with the same date and amount.
    /// </summary>
    public static void MarkDuplicates(List<ImportRow> rows, IEnumerable<Transaction> accountTransactions)
    {
        var existing = accountTransactions.ToList();
        var fingerprints = existing.Where(t => t.ImportFingerprint is not null).Select(t => t.ImportFingerprint!).ToHashSet();
        var manual = existing.Where(t => t.ImportFingerprint is null && !t.IsStartingBalance).ToList();

        foreach (var row in rows)
        {
            if (fingerprints.Contains(row.Fingerprint)) { row.IsDuplicate = true; row.Include = false; continue; }
            var match = manual.FirstOrDefault(t => t.Date == row.Date && t.Amount == row.Amount);
            if (match is not null)
            {
                manual.Remove(match); // each manual entry can only match once
                row.IsDuplicate = true;
                row.Include = false;
            }
        }
    }

    private static string CleanText(string s) => Regex.Replace(s.Trim().TrimStart('\''), @"\s{2,}", " ");

    private static readonly string[] DateFormats =
    {
        "dd/MM/yyyy", "d/M/yyyy", "dd/MM/yy", "d/M/yy", "yyyy-MM-dd", "dd-MM-yyyy", "dd.MM.yyyy",
        "dd MMM yyyy", "d MMM yyyy", "dd-MMM-yyyy", "d-MMM-yyyy", "dd MMM yy", "yyyy/MM/dd",
        "dd/MM/yyyy HH:mm", "dd/MM/yyyy HH:mm:ss", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ssZ", "yyyy-MM-ddTHH:mm:ss.fffZ"
    };

    private static readonly string[] MonthFirstFormats =
    {
        "MM/dd/yyyy", "M/d/yyyy", "MM/dd/yy", "M/d/yy", "MM-dd-yyyy", "MM/dd/yyyy HH:mm", "MM/dd/yyyy HH:mm:ss"
    };

    /// <summary>True for cultures that write the month first (e.g. en-US).</summary>
    public static bool IsMonthFirst(CultureInfo? c) =>
        c is not null && c.DateTimeFormat.ShortDatePattern.TrimStart().StartsWith("M", StringComparison.Ordinal);

    public static bool TryParseDate(string s, out DateOnly date, CultureInfo? culture = null)
    {
        s = s.Trim().Trim('"', '\'');
        DateTime dt = default;
        bool ok = IsMonthFirst(culture) &&
                  DateTime.TryParseExact(s, MonthFirstFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out dt);
        if (ok ||
            DateTime.TryParseExact(s, DateFormats, GB, DateTimeStyles.AllowWhiteSpaces, out dt) ||
            DateTime.TryParse(s, IsMonthFirst(culture) ? culture : GB, DateTimeStyles.AllowWhiteSpaces, out dt))
        {
            date = DateOnly.FromDateTime(dt);
            return dt.Year > 1990 && dt.Year < 2200;
        }
        date = default;
        return false;
    }

    public static bool TryParseAmount(string s, out decimal amount)
    {
        amount = 0;
        s = s.Trim().Trim('"', '\'');
        if (s.Length == 0) return false;

        bool negative = false;
        if (s.StartsWith('(') && s.EndsWith(')')) { negative = true; s = s[1..^1]; }
        var upper = s.ToUpperInvariant();
        if (upper.EndsWith("DR")) { negative = true; s = s[..^2]; }
        else if (upper.EndsWith("CR")) { s = s[..^2]; }

        s = s.Replace("£", "").Replace("GBP", "", StringComparison.OrdinalIgnoreCase).Replace(",", "").Replace(" ", "");
        if (!decimal.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount))
            return false;
        if (negative) amount = -Math.Abs(amount);
        return true;
    }
}
