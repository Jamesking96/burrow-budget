using System.Globalization;
using System.Text.RegularExpressions;

namespace OfflineBudget.Core.Services;

/// <summary>What the scanner could read off a receipt or invoice. Any field may be missing; the user always reviews it.</summary>
public sealed class ReceiptGuess
{
    public string? Merchant { get; set; }
    public DateOnly? Date { get; set; }
    public decimal? Total { get; set; }
    public decimal? Vat { get; set; }
    /// <summary>Every amount found, largest first, so the user can pick another if the total guess is wrong.</summary>
    public List<decimal> Amounts { get; set; } = new();
    public string RawText { get; set; } = "";
    public bool FoundAnything => Merchant is not null || Date is not null || Total is not null;
}

/// <summary>
/// Turns text recognised from a receipt or invoice (OCR or PDF) into a merchant, date and total.
/// Pure text heuristics: runs entirely on the device, no network, no AI service.
/// </summary>
public static class ReceiptParser
{
    // 12.50, 1,234.56, 12,50 (comma decimals), optional currency sign. Requires two decimals so
    // quantities, phone numbers and dates aren't taken for money.
    private static readonly Regex Money = new(
        @"(?<![\d.,])(?<neg>-)?\s?(?:£|€|\$|GBP|EUR|USD)?\s?(?<num>\d{1,3}(?:[,\s]\d{3})+[.,]\d{2}|\d+[.,]\d{2})(?![\d])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly string[] StrongTotal =
    {
        "grand total", "total to pay", "total due", "amount due", "balance due", "amount payable", "total payable",
        "total amount", "invoice total", "total (inc", "total inc", "total incl", "amount to pay", "to pay", "total gbp", "total £"
    };
    private static readonly string[] PaidWith = { "visa", "mastercard", "master card", "amex", "contactless", "debit card", "credit card", "card payment", "paid by", "card sale", "chip & pin", "apple pay", "google pay" };
    private static readonly string[] NotTotal =
    {
        "subtotal", "sub total", "sub-total", "vat", "tax", "saving", "discount", "change", "tendered", "cash back", "cashback",
        "points", "clubcard", "nectar", "balance b/f", "previous balance", "tip", "items", "qty", "net ", "excl", "ex vat", "rounding"
    };
    private static readonly string[] NotMerchant =
    {
        "receipt", "invoice", "tax invoice", "vat", "reg", "tel", "phone", "www", "http", ".com", ".co.uk", "@", "welcome", "thank",
        "date", "time", "till", "store", "page", "customer", "order", "copy", "statement", "account", "number", "no.", "ref"
    };

    public static ReceiptGuess Parse(string text, CultureInfo? culture = null, IEnumerable<string>? knownPayees = null)
    {
        var guess = new ReceiptGuess { RawText = text };
        var lines = text.Replace("\r", "").Split('\n')
            .Select(l => Regex.Replace(l, @"\s+", " ").Trim())
            .Where(l => l.Length > 0)
            .Select(FixOcrDigits)
            .ToList();

        // ---------------------------------------------------------------- amounts
        var found = new List<(int Line, decimal Amount)>();
        for (int i = 0; i < lines.Count; i++)
        {
            // Hide dates (29.11.26) and times (12.34) so they aren't read as money.
            var money = DateNumeric.Replace(lines[i], " ");
            money = Regex.Replace(money, @"\b\d{1,2}[:.]\d{2}(:\d{2})?\s?(am|pm)\b|\b\d{1,2}:\d{2}(:\d{2})?\b", " ", RegexOptions.IgnoreCase);
            foreach (Match m in Money.Matches(money))
                if (TryMoney(m, out var amt) && amt > 0 && amt < 1_000_000) found.Add((i, amt));
        }
        guess.Amounts = found.Select(f => f.Amount).Distinct().OrderByDescending(a => a).ToList();

        // Score every line for "this is the total"
        (int Score, decimal Amount)? best = null;
        for (int i = 0; i < lines.Count; i++)
        {
            var low = lines[i].ToLowerInvariant();
            int score = 0;
            if (StrongTotal.Any(low.Contains)) score = 100;
            else if (Regex.IsMatch(low, @"(^|[^a-z])total([^a-z]|$)")) score = 80;
            else if (PaidWith.Any(low.Contains)) score = 60;
            else if (Regex.IsMatch(low, @"(^|[^a-z])(amount|balance|paid)([^a-z]|$)")) score = 40;
            if (score == 0) continue;
            if (NotTotal.Any(low.Contains) && !StrongTotal.Any(low.Contains)) continue;

            // The amount is usually on the same line; OCR of two columns often puts it on the next line.
            var amounts = found.Where(f => f.Line == i).Select(f => f.Amount).ToList();
            if (amounts.Count == 0)
                amounts = found.Where(f => f.Line == i + 1 && !NotTotal.Any(lines[i + 1].ToLowerInvariant().Contains)).Select(f => f.Amount).ToList();
            if (amounts.Count == 0) continue;
            var amount = amounts.Max();
            score += i * 100 / Math.Max(1, lines.Count) / 10; // later lines slightly preferred (totals sit near the bottom)
            if (best is null || score > best.Value.Score || (score == best.Value.Score && amount > best.Value.Amount))
                best = (score, amount);
        }
        if (best is not null) guess.Total = best.Value.Amount;
        else
        {
            // Fallback: the largest amount that isn't cash handed over or change.
            var candidates = found.Where(f => !NotTotal.Any(lines[f.Line].ToLowerInvariant().Contains)).Select(f => f.Amount).ToList();
            if (candidates.Count > 0) guess.Total = candidates.Max();
        }

        // VAT (informational)
        for (int i = 0; i < lines.Count; i++)
        {
            var low = lines[i].ToLowerInvariant();
            if (!low.Contains("vat") || low.Contains("reg") || low.Contains("no.")) continue;
            var amts = found.Where(f => f.Line == i).Select(f => f.Amount).Where(a => guess.Total is null || a < guess.Total).ToList();
            if (amts.Count > 0) { guess.Vat = amts.Min(); break; }
        }

        FixPoundMisreads(guess, lines, found);

        guess.Date = FindDate(lines, culture);
        guess.Merchant = FindMerchant(lines, text, knownPayees);
        return guess;
    }

    /// <summary>OCR often reads 0 as O inside numbers ("4.OO") and the £ sign as E ("E32.50").</summary>
    private static string FixOcrDigits(string line)
    {
        line = Regex.Replace(line, @"(?<![A-Za-z])E(?=[0-9O]+[.,][0-9O]{2}\b)", "£");
        // Only touch things shaped like money: 4.OO, O.99, 1O.5O
        line = Regex.Replace(line, @"(?<![A-Za-z])([0-9O]{1,6})([.,])([0-9Oo]{2})(?![A-Za-z0-9])",
            m => m.Groups[1].Value.Any(char.IsDigit) || m.Groups[3].Value.Any(char.IsDigit) || m.Groups[1].Value == "O"
                ? m.Groups[1].Value.Replace('O', '0') + m.Groups[2].Value + m.Groups[3].Value.Replace('O', '0').Replace('o', '0')
                : m.Value);

        return line;
    }

    /// <summary>
    /// Windows OCR sometimes reads "£" as "2", turning £7.70 into 27.70. Use the receipt's own arithmetic to spot it:
    /// VAT can't be more than a fifth of the total, and the total should equal subtotal + VAT.
    /// </summary>
    private static void FixPoundMisreads(ReceiptGuess guess, List<string> lines, List<(int Line, decimal Amount)> found)
    {
        static decimal? Strip2(decimal a)
        {
            var s = a.ToString("0.00", CultureInfo.InvariantCulture);
            return s.Length >= 5 && s[0] == '2' ? decimal.Parse(s[1..], CultureInfo.InvariantCulture) : null;
        }

        // Subtotal, if there is one
        decimal? sub = null;
        for (int i = 0; i < lines.Count && sub is null; i++)
            if (Regex.IsMatch(lines[i], @"sub\s?-?total", RegexOptions.IgnoreCase))
            {
                var a = found.Where(f => f.Line == i || f.Line == i + 1).Select(f => f.Amount).FirstOrDefault();
                if (a > 0) sub = a;
            }

        if (guess.Total is decimal t)
        {
            if (sub is decimal s0 && s0 > t && Strip2(s0) is decimal s1 && s1 <= t) sub = s1;
            decimal? badVat = null;
            if (guess.Vat is decimal v && v > t / 5 && Strip2(v) is decimal v1 && v1 <= t / 5) { badVat = v; guess.Vat = v1; }
            // The total itself misread? Accept the fix only if the sums agree.
            if (Strip2(t) is decimal t1 && sub is decimal s && guess.Vat is decimal vv && s + vv == t1 && s + vv != t) guess.Total = t1;

            // Anything bigger than the total that becomes sensible without the leading 2 was a £ sign.
            guess.Amounts = guess.Amounts
                .Select(a => a == badVat ? guess.Vat!.Value
                           : a > guess.Total && Strip2(a) is decimal a1 && a1 <= guess.Total ? a1 : a)
                .Distinct().OrderByDescending(a => a).ToList();
        }
    }

    private static bool TryMoney(Match m, out decimal amount)
    {
        var num = m.Groups["num"].Value.Replace(" ", "");
        // Work out which separator is the decimal one: the last , or . followed by exactly two digits.
        int lastSep = Math.Max(num.LastIndexOf('.'), num.LastIndexOf(','));
        var whole = new string(num[..lastSep].Where(char.IsDigit).ToArray());
        var frac = num[(lastSep + 1)..];
        var ok = decimal.TryParse($"{whole}.{frac}", NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount);
        if (ok && m.Groups["neg"].Success) amount = -amount;
        return ok;
    }

    // ---------------------------------------------------------------- dates

    private static readonly Regex DateNumeric = new(@"(?<!\d)(\d{1,4})[/.\-](\d{1,2})[/.\-](\d{2,4})(?!\d)", RegexOptions.Compiled);
    private static readonly Regex DateWords = new(@"(?<!\d)(\d{1,2})(?:st|nd|rd|th)?[ \-]?(jan|feb|mar|apr|may|jun|jul|aug|sep|sept|oct|nov|dec)[a-z]*[ ,\-]*(\d{2,4})", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex DateWordsUs = new(@"(jan|feb|mar|apr|may|jun|jul|aug|sep|sept|oct|nov|dec)[a-z]*\.? (\d{1,2})(?:st|nd|rd|th)?,? (\d{4})", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static DateOnly? FindDate(List<string> lines, CultureInfo? culture)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        bool monthFirst = CsvImporter.IsMonthFirst(culture);
        var dated = new List<(int Score, DateOnly Date)>();

        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            int bonus = line.ToLowerInvariant().Contains("date") ? 10 : 0;
            if (line.ToLowerInvariant().Contains("due")) bonus -= 5; // an invoice's due date isn't when you paid
            foreach (Match m in DateNumeric.Matches(line))
            {
                int a = int.Parse(m.Groups[1].Value), b = int.Parse(m.Groups[2].Value), c = int.Parse(m.Groups[3].Value);
                DateOnly? d = m.Groups[1].Value.Length == 4 ? Make(a, b, c)
                    : monthFirst ? Make(Year(c), a, b) ?? Make(Year(c), b, a)
                    : Make(Year(c), b, a) ?? Make(Year(c), a, b);
                if (d is { } dd && Plausible(dd, today)) dated.Add((bonus, dd));
            }
            foreach (Match m in DateWords.Matches(line))
                if (Make(Year(int.Parse(m.Groups[3].Value)), MonthOf(m.Groups[2].Value), int.Parse(m.Groups[1].Value)) is { } dd && Plausible(dd, today))
                    dated.Add((bonus + 1, dd));
            foreach (Match m in DateWordsUs.Matches(line))
                if (Make(int.Parse(m.Groups[3].Value), MonthOf(m.Groups[1].Value), int.Parse(m.Groups[2].Value)) is { } dd && Plausible(dd, today))
                    dated.Add((bonus + 1, dd));
        }
        if (dated.Count == 0) return null;
        return dated.OrderByDescending(d => d.Score).First().Date;

        static int Year(int y) => y < 100 ? 2000 + y : y;
        static DateOnly? Make(int y, int m, int d) =>
            y is >= 2000 and <= 2100 && m is >= 1 and <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, m) ? new DateOnly(y, m, d) : null;
        static bool Plausible(DateOnly d, DateOnly today) => d <= today.AddDays(1) && d >= today.AddYears(-3);
        static int MonthOf(string s) => Array.IndexOf(new[] { "jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec" }, s[..3].ToLowerInvariant()) + 1;
    }

    // ---------------------------------------------------------------- merchant

    private static string? FindMerchant(List<string> lines, string text, IEnumerable<string>? knownPayees)
    {
        // 1. A payee you've used before that appears on the receipt (longest match wins: "Tesco Express" over "Tesco").
        if (knownPayees is not null)
        {
            var hit = knownPayees
                .Where(p => p.Length >= 3 && Regex.IsMatch(text, $@"(?<![A-Za-z]){Regex.Escape(p)}(?![A-Za-z])", RegexOptions.IgnoreCase))
                .OrderByDescending(p => p.Length)
                .FirstOrDefault();
            if (hit is not null) return hit;
        }

        // 2. A company name (Ltd / Limited / plc) near the top.
        var company = lines.Take(12).FirstOrDefault(l => Regex.IsMatch(l, @"\b(ltd|limited|plc|llp|inc)\b\.?", RegexOptions.IgnoreCase) && Letters(l) >= 4);
        if (company is not null)
        {
            company = Regex.Replace(company, @"^(from|bill from|supplier)\s*:?\s*", "", RegexOptions.IgnoreCase);
            // Two-column headers get joined by OCR ("Acme Ltd   Invoice number: 123") - stop after the Ltd/plc.
            var end = Regex.Match(company, @"\b(ltd|limited|plc|llp|inc)\b\.?", RegexOptions.IgnoreCase);
            return Tidy(company[..(end.Index + end.Length)]);
        }

        // 3. The first line near the top that looks like a name.
        foreach (var l in lines.Take(6))
        {
            var low = l.ToLowerInvariant();
            if (Letters(l) < 3 || Letters(l) < l.Length / 2) continue;
            if (NotMerchant.Any(low.Contains) || Money.IsMatch(l) || DateNumeric.IsMatch(l)) continue;
            return Tidy(l);
        }
        return null;

        static int Letters(string s) => s.Count(char.IsLetter);
        static string Tidy(string s)
        {
            s = s.Trim(' ', '*', '-', '=', '#', ':');
            if (s.Length > 40) s = s[..40].Trim();
            // SHOUTY RECEIPT HEADERS -> Title Case
            return s.Any(char.IsLower) ? s : CultureInfo.GetCultureInfo("en-GB").TextInfo.ToTitleCase(s.ToLowerInvariant());
        }
    }
}
