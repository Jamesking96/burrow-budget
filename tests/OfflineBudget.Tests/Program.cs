using OfflineBudget.Core.Models;
using OfflineBudget.Core.Services;

int passed = 0, failed = 0;

void Test(string name, Action body)
{
    try { body(); passed++; Console.WriteLine($"  PASS  {name}"); }
    catch (Exception ex) { failed++; Console.WriteLine($"  FAIL  {name}\n        {ex.Message}"); }
}

void Eq<T>(T expected, T actual, string what = "")
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new Exception($"{what} expected <{expected}> but got <{actual}>");
}

void True(bool cond, string what) { if (!cond) throw new Exception(what); }

var tmpDir = Path.Combine(Path.GetTempPath(), "obudget-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tmpDir);

Console.WriteLine("Encryption");

Test("round trip with correct password", () =>
{
    var path = Path.Combine(tmpDir, "a.obudget");
    var data = BudgetData.CreateStarter(25);
    data.Accounts.Add(new Account { Name = "Monzo" });
    using (EncryptedStore.Create(path, "correct horse battery", data, iterations: 20_000)) { }
    var (store, loaded) = EncryptedStore.Open(path, "correct horse battery");
    using (store)
    {
        Eq(25, loaded.Settings.PayStartDay, "pay day");
        Eq("Monzo", loaded.Accounts[0].Name, "account");
        Eq(data.Categories.Count, loaded.Categories.Count, "category count");
    }
});

Test("wrong password is rejected", () =>
{
    var path = Path.Combine(tmpDir, "b.obudget");
    using (EncryptedStore.Create(path, "password-one", new BudgetData(), iterations: 20_000)) { }
    bool threw = false;
    try { EncryptedStore.Open(path, "password-two"); } catch (WrongPasswordException) { threw = true; }
    True(threw, "expected WrongPasswordException");
});

Test("tampered file is rejected", () =>
{
    var path = Path.Combine(tmpDir, "c.obudget");
    using (EncryptedStore.Create(path, "password-one", BudgetData.CreateStarter(1), iterations: 20_000)) { }
    var bytes = File.ReadAllBytes(path);
    bytes[^5] ^= 0xFF;
    File.WriteAllBytes(path, bytes);
    bool threw = false;
    try { EncryptedStore.Open(path, "password-one"); } catch (WrongPasswordException) { threw = true; }
    True(threw, "expected tamper detection");
});

Test("file contains no plaintext", () =>
{
    var path = Path.Combine(tmpDir, "d.obudget");
    var data = new BudgetData();
    data.Accounts.Add(new Account { Name = "SECRETACCOUNTNAME" });
    using (EncryptedStore.Create(path, "password-one", data, iterations: 20_000)) { }
    var text = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(path));
    True(!text.Contains("SECRETACCOUNTNAME") && !text.Contains("Accounts"), "plaintext leaked");
});

Test("change password + backup file", () =>
{
    var path = Path.Combine(tmpDir, "e.obudget");
    var data = new BudgetData();
    using (var s = EncryptedStore.Create(path, "old-password", data, iterations: 20_000))
    {
        True(s.VerifyPassword("old-password"), "verify old");
        s.ChangePassword("new-password", data);
        True(s.VerifyPassword("new-password"), "verify new");
    }
    using (EncryptedStore.Open(path, "new-password").Store) { }
    True(File.Exists(path + ".bak"), ".bak exists");
});

Console.WriteLine("Budget periods");

Test("pay day 25: 10 Dec belongs to 25 Nov – 24 Dec", () =>
{
    var p = BudgetPeriod.ForDate(new DateOnly(2026, 12, 10), 25);
    Eq(new DateOnly(2026, 11, 25), p.Start, "start");
    Eq(new DateOnly(2026, 12, 24), p.End, "end");
    True(p.Next.Contains(new DateOnly(2026, 12, 25)), "next contains 25 Dec");
});

Test("pay day 1 crosses year end", () =>
{
    var p = BudgetPeriod.ForDate(new DateOnly(2026, 12, 31), 1);
    Eq(new DateOnly(2027, 1, 1), p.Next.Start, "next start");
    Eq(new DateOnly(2026, 11, 30), p.Previous.End, "prev end");
});

Console.WriteLine("Zero-based engine");

Test("income, assigning, spending, carry-over, transfers", () =>
{
    var d = BudgetData.CreateStarter(25);
    var e = new BudgetEngine(d);
    var current = new Account { Name = "Current" };
    var savings = new Account { Name = "Savings", Type = AccountType.Savings };
    d.Accounts.AddRange(new[] { current, savings });
    var groceries = d.Categories.First(c => c.Name == "Groceries");
    var p = BudgetPeriod.ForDate(new DateOnly(2026, 11, 26), 25);

    e.AddStartingBalance(current, 100m, p.Start);
    d.Transactions.Add(new Transaction { AccountId = current.Id, Date = p.Start, Amount = 2000m, CategoryId = SystemIds.Income, Payee = "Salary" });
    Eq(2100m, e.Summarise(p).ReadyToAssign, "RTA after income");
    Eq(2000m, e.Summarise(p).IncomeThisPeriod, "income excludes starting balance");

    e.SetAssigned(groceries.Id, p, 300m);
    d.Transactions.Add(new Transaction { AccountId = current.Id, Date = p.Start.AddDays(3), Amount = -120m, CategoryId = groceries.Id, Payee = "Tesco" });
    e.CreateTransfer(current.Id, savings.Id, 500m, p.Start.AddDays(4));

    var s = e.Summarise(p);
    Eq(1800m, s.ReadyToAssign, "RTA");
    Eq(180m, s.Categories[groceries.Id].Available, "groceries available");
    Eq(120m, s.SpentThisPeriod, "spent");

    // Identity: on-budget balances = RTA + sum of Available
    var balances = e.NetWorth();
    Eq(balances, s.ReadyToAssign + s.Categories.Values.Sum(c => c.Available), "balance identity");

    var next = e.Summarise(p.Next);
    Eq(180m, next.Categories[groceries.Id].Available, "carry over");
    Eq(0m, next.Categories[groceries.Id].Assigned, "nothing assigned next");
});

Test("uncategorised spending reduces Ready to Assign", () =>
{
    var d = new BudgetData();
    var e = new BudgetEngine(d);
    var a = new Account { Name = "A" }; d.Accounts.Add(a);
    var p = e.PeriodFor(new DateOnly(2026, 6, 10));
    e.AddStartingBalance(a, 500m, p.Start);
    d.Transactions.Add(new Transaction { AccountId = a.Id, Date = p.Start, Amount = -50m });
    var s = e.Summarise(p);
    Eq(450m, s.ReadyToAssign, "RTA");
    Eq(1, s.UncategorisedCount, "uncategorised count");
});

Test("bills: fund + mark paid", () =>
{
    var d = BudgetData.CreateStarter(1);
    var e = new BudgetEngine(d);
    var a = new Account { Name = "A" }; d.Accounts.Add(a);
    var energy = d.Categories.First(c => c.Name == "Energy");
    var p = e.PeriodFor(new DateOnly(2026, 11, 1));
    var bill = new RecurringBill { Name = "Octopus", Amount = 85m, Frequency = Frequency.Monthly, NextDue = new DateOnly(2026, 11, 15), CategoryId = energy.Id, AccountId = a.Id };
    var weekly = new RecurringBill { Name = "Veg box", Amount = 10m, Frequency = Frequency.Weekly, NextDue = new DateOnly(2026, 11, 2), CategoryId = energy.Id };
    d.Bills.AddRange(new[] { bill, weekly });

    Eq(85m + 50m, e.FundBills(p), "funded (85 + 5 weekly x 10: 2,9,16,23,30 Nov)");
    Eq(0m, e.FundBills(p), "second call adds nothing");
    var t = e.MarkBillPaid(bill);
    True(t is not null && t.Amount == -85m, "payment transaction");
    Eq(new DateOnly(2026, 12, 15), bill.NextDue, "next due");
    Eq(50m, e.Summarise(p).Categories[energy.Id].Available, "left after paying");
});

Test("goal needed per period", () =>
{
    var d = BudgetData.CreateStarter(1);
    var e = new BudgetEngine(d);
    var fund = d.Categories.First(c => c.Name == "Emergency Fund");
    var p = e.PeriodFor(new DateOnly(2026, 11, 5));
    var g = new SavingsGoal { Name = "Emergency", Target = 1200m, TargetDate = new DateOnly(2027, 10, 1), CategoryId = fund.Id };
    Eq(100m, e.GoalNeededThisPeriod(g, p), "12 periods to save 1200");
});

Test("import rules", () =>
{
    var d = BudgetData.CreateStarter(1);
    var e = new BudgetEngine(d);
    var groc = d.Categories.First(c => c.Name == "Groceries");
    d.Rules.Add(new ImportRule { Contains = "tesco", CategoryId = groc.Id, RenamePayee = "Tesco" });
    var (cat, payee) = e.ApplyRules("TESCO STORES 3021 LONDON");
    Eq(groc.Id, cat, "category");
    Eq("Tesco", payee, "payee");
});

Console.WriteLine("CSV import");

DetectionResult DetectText(string csv) => CsvImporter.Detect(CsvImporter.Parse(csv)) ?? throw new Exception("not detected");

(string Name, string Csv, string Format, decimal FirstAmount)[] samples =
{
    ("Monzo", "Transaction ID,Date,Time,Type,Name,Emoji,Category,Amount,Currency,Local amount,Local currency,Notes and #tags,Address,Receipt,Description,Category split,Money Out,Money In\ntx_1,01/11/2026,09:12:00,Card payment,Pret A Manger,,Eating out,-4.50,GBP,-4.50,GBP,,,,PRET A MANGER LONDON,,-4.50,\n", "Monzo", -4.50m),
    ("Starling", "Date,Counter Party,Reference,Type,Amount (GBP),Balance (GBP),Spending Category,Notes\n02/11/2026,Sainsbury's,SAINSBURYS S/MKT,CONTACTLESS,-23.10,976.90,GROCERIES,\n", "Starling", -23.10m),
    ("Barclays", "Number,Date,Account,Amount,Subcategory,Memo\n,03/11/2026,20-00-00 12345678,-9.99,Debit,NETFLIX.COM        ON 02 NOV BCC\n", "Barclays", -9.99m),
    ("Lloyds", "Transaction Date,Transaction Type,Sort Code,Account Number,Transaction Description,Debit Amount,Credit Amount,Balance\n04/11/2026,DEB,'30-00-00,12345678,AMAZON.CO.UK,15.00,,500.00\n", "Lloyds / Halifax", -15.00m),
    ("Halifax credit", "Transaction Date,Transaction Type,Sort Code,Account Number,Transaction Description,Debit Amount,Credit Amount,Balance\n04/11/2026,FPI,'11-00-00,12345678,ACME LTD SALARY,,2500.00,3000.00\n", "Lloyds / Halifax", 2500.00m),
    ("NatWest", "Date,Type,Description,Value,Balance,Account Name,Account Number\n05/11/2026,D/D,'OCTOPUS ENERGY,-85.00,415.00,'MR A SMITH,'600000-12345678\n", "NatWest / RBS", -85.00m),
    ("Santander", "Date,Description,Money In,Money Out,Balance\n06/11/2026,CARD PAYMENT TO TFL,,\"2.80\",412.20\n", "Santander", -2.80m),
    ("HSBC header", "Date,Description,Amount\n07/11/2026,GREGGS,\"-3.25\"\n", "HSBC", -3.25m),
    ("HSBC no header", "07/11/2026,\"COSTA COFFEE\",-3.40\n08/11/2026,\"BOOTS\",-6.00\n", "No header (date, description, amount)", -3.40m),
};

foreach (var (name, csv, format, first) in samples)
{
    Test($"{name} export", () =>
    {
        var det = DetectText(csv);
        Eq(format, det.FormatName, "format");
        var rows = CsvImporter.Convert(CsvImporter.Parse(csv), det.Mapping, out _);
        True(rows.Count >= 1, "rows");
        Eq(first, rows[0].Amount, "amount");
        True(rows[0].Payee.Length > 0 && !rows[0].Payee.StartsWith("'"), "payee");
    });
}

Test("generic headers (unknown bank)", () =>
{
    var det = DetectText("Posted Date;Payee;Paid out;Paid in\n2026-11-09;Corner Shop;4.20;\n");
    Eq("Generic (detected from headers)", det.FormatName, "format");
    var rows = CsvImporter.Convert(CsvImporter.Parse("Posted Date;Payee;Paid out;Paid in\n2026-11-09;Corner Shop;4.20;\n"), det.Mapping, out _);
    Eq(-4.20m, rows[0].Amount, "amount");
});

Test("amount formats", () =>
{
    CsvImporter.TryParseAmount("£1,234.50", out var a); Eq(1234.50m, a, "£ and comma");
    CsvImporter.TryParseAmount("(12.00)", out a); Eq(-12m, a, "parentheses");
    CsvImporter.TryParseAmount("45.00 DR", out a); Eq(-45m, a, "DR");
    CsvImporter.TryParseAmount("45.00CR", out a); Eq(45m, a, "CR");
});

Test("duplicates: re-import and manual entries", () =>
{
    var csv = "Date,Description,Amount\n07/11/2026,GREGGS,-3.25\n07/11/2026,GREGGS,-3.25\n08/11/2026,TESCO,-10.00\n";
    var det = DetectText(csv);
    var first = CsvImporter.Convert(CsvImporter.Parse(csv), det.Mapping, out _);
    var acc = Guid.NewGuid();
    // first import: both identical Greggs rows kept (different fingerprints)
    Eq(2, first.Select(r => r.Fingerprint).Where(f => f.Contains("GREGGS")).Distinct().Count(), "distinct fingerprints");
    var existing = first.Take(2).Select(r => new Transaction { AccountId = acc, Date = r.Date, Amount = r.Amount, ImportFingerprint = r.Fingerprint }).ToList();
    existing.Add(new Transaction { AccountId = acc, Date = new DateOnly(2026, 11, 8), Amount = -10m, Payee = "Tesco (manual)" });
    var again = CsvImporter.Convert(CsvImporter.Parse(csv), det.Mapping, out _);
    CsvImporter.MarkDuplicates(again, existing);
    True(again.All(r => r.IsDuplicate), "all flagged as duplicates");
});

Test("US month-first dates when culture is en-US", () =>
{
    var us = System.Globalization.CultureInfo.GetCultureInfo("en-US");
    CsvImporter.TryParseDate("03/04/2026", out var d, us); Eq(new DateOnly(2026, 3, 4), d, "US");
    CsvImporter.TryParseDate("03/04/2026", out d); Eq(new DateOnly(2026, 4, 3), d, "UK default");
    CsvImporter.TryParseDate("2026-11-09", out d, us); Eq(new DateOnly(2026, 11, 9), d, "ISO");
});

Test("starter sets", () =>
{
    True(BudgetData.CreateStarter(1).Categories.Any(c => c.Name == "Council Tax"), "UK has council tax");
    True(!BudgetData.CreateStarter(1, BudgetData.StarterSet.General).Categories.Any(c => c.Name == "Council Tax"), "General has none");
    Eq(0, BudgetData.CreateStarter(1, BudgetData.StarterSet.Empty).Categories.Count, "empty");
});

Console.WriteLine("Sync (merge two copies)");

(BudgetData pc, BudgetData phone, BudgetEngine pcE, BudgetEngine phoneE) SyncPair()
{
    var pc = BudgetData.CreateStarter(1);
    var acc = new Account { Name = "Current" };
    pc.Accounts.Add(acc);
    new BudgetEngine(pc).AddStartingBalance(acc, 1000m, new DateOnly(2026, 11, 1));
    SyncMerge.StampChanges(pc, new DateTime(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc));
    // "copy the file to the phone"
    var json = System.Text.Json.JsonSerializer.Serialize(pc);
    var phone = System.Text.Json.JsonSerializer.Deserialize<BudgetData>(json)!;
    return (pc, phone, new BudgetEngine(pc), new BudgetEngine(phone));
}

Test("both devices add transactions -> both kept, both identical after round trip", () =>
{
    var (pc, phone, _, _) = SyncPair();
    var acc = pc.Accounts[0].Id;
    pc.Transactions.Add(new Transaction { AccountId = acc, Date = new DateOnly(2026, 11, 2), Amount = -10m, Payee = "PC coffee" });
    phone.Transactions.Add(new Transaction { AccountId = acc, Date = new DateOnly(2026, 11, 2), Amount = -20m, Payee = "Phone lunch" });
    SyncMerge.StampChanges(pc, new DateTime(2026, 11, 2, 10, 0, 0, DateTimeKind.Utc));
    SyncMerge.StampChanges(phone, new DateTime(2026, 11, 2, 11, 0, 0, DateTimeKind.Utc));

    var r1 = SyncMerge.Merge(pc, phone);        // PC takes the phone's file
    Eq(1, r1.Added, "added on pc");
    var r2 = SyncMerge.Merge(phone, pc);        // phone takes the PC's merged file
    Eq(1, r2.Added, "added on phone");
    Eq(3, pc.Transactions.Count, "pc count");
    Eq(3, phone.Transactions.Count, "phone count");
    Eq(new BudgetEngine(pc).NetWorth(), new BudgetEngine(phone).NetWorth(), "same totals");
    True(SyncMerge.Merge(pc, phone).NothingChanged, "third sync is a no-op");
});

Test("deletion on one device wins over an older copy", () =>
{
    var (pc, phone, pcE, _) = SyncPair();
    var t = new Transaction { AccountId = pc.Accounts[0].Id, Date = new DateOnly(2026, 11, 3), Amount = -5m, Payee = "Mistake" };
    pc.Transactions.Add(t);
    SyncMerge.StampChanges(pc, new DateTime(2026, 11, 3, 9, 0, 0, DateTimeKind.Utc));
    SyncMerge.Merge(phone, pc);                 // phone now has "Mistake"
    True(phone.Transactions.Any(x => x.Payee == "Mistake"), "phone got it");
    pcE.DeleteTransaction(t);                   // deleted on PC later
    SyncMerge.StampChanges(pc, new DateTime(2026, 11, 4, 9, 0, 0, DateTimeKind.Utc));
    var r = SyncMerge.Merge(phone, pc);
    Eq(1, r.Removed, "removed on phone");
    True(!phone.Transactions.Any(x => x.Payee == "Mistake"), "gone on phone");
    SyncMerge.Merge(pc, phone);
    True(!pc.Transactions.Any(x => x.Payee == "Mistake"), "not resurrected on pc");
});

Test("same item edited on both -> newest edit wins", () =>
{
    var (pc, phone, pcE, phoneE) = SyncPair();
    var cat = pc.Categories.First(c => c.Name == "Groceries").Id;
    var p = BudgetPeriod.ForDate(new DateOnly(2026, 11, 10), 1);
    pcE.SetAssigned(cat, p, 300m);
    SyncMerge.StampChanges(pc, new DateTime(2026, 11, 10, 9, 0, 0, DateTimeKind.Utc));
    phoneE.SetAssigned(cat, p, 350m);
    SyncMerge.StampChanges(phone, new DateTime(2026, 11, 10, 18, 0, 0, DateTimeKind.Utc));
    pc.Categories.First(c => c.Id == cat).Name = "Food shopping";
    SyncMerge.StampChanges(pc, new DateTime(2026, 11, 11, 9, 0, 0, DateTimeKind.Utc));

    SyncMerge.Merge(pc, phone);
    SyncMerge.Merge(phone, pc);
    Eq(350m, pcE.GetAssigned(cat, p), "later assignment wins");
    Eq(350m, phoneE.GetAssigned(cat, p), "phone same");
    Eq("Food shopping", phone.Categories.First(c => c.Id == cat).Name, "later rename wins");
});

Test("unrelated budgets are refused", () =>
{
    bool threw = false;
    try { SyncMerge.Merge(BudgetData.CreateStarter(1), BudgetData.CreateStarter(1)); } catch (DifferentBudgetException) { threw = true; }
    True(threw, "expected DifferentBudgetException");
});

Test("encrypted copies: same key detection + open with key", () =>
{
    var path = Path.Combine(tmpDir, "sync.obudget");
    var data = BudgetData.CreateStarter(1);
    using var store = EncryptedStore.Create(path, "password-one", data, iterations: 20_000);
    var bytes = store.ExportBytes(data);
    True(store.TryDecryptSameKey(bytes, out var copy) && copy!.Categories.Count == data.Categories.Count, "same key");
    var other = Path.Combine(tmpDir, "other.obudget");
    using (EncryptedStore.Create(other, "password-two", data, iterations: 20_000)) { }
    True(!store.TryDecryptSameKey(File.ReadAllBytes(other), out _), "different password detected");
    Eq(data.Categories.Count, EncryptedStore.DecryptWithPassword(File.ReadAllBytes(other), "password-two").Categories.Count, "decrypt with password");
    var key = store.CopyKey();
    using (EncryptedStore.OpenWithKey(path, key).Store) { }
    bool threw = false;
    try { EncryptedStore.OpenWithKey(other, key); } catch (WrongPasswordException) { threw = true; }
    True(threw, "key for another file rejected");
});

Console.WriteLine("Wi-Fi sync channel (loopback)");

Test("correct code: file goes over, merged reply comes back", () =>
{
    var code = OfflineBudget.LanSync.LanSyncChannel.NewCode();
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    byte[]? received = null;
    var host = OfflineBudget.LanSync.LanSyncChannel.HostOnceAsync(code, b => { received = b; return Task.FromResult(new byte[] { 9, 8, 7 }); }, cts.Token);
    Thread.Sleep(300);
    var reply = OfflineBudget.LanSync.LanSyncChannel.JoinAsync(System.Net.IPAddress.Loopback, code, new byte[] { 1, 2, 3, 4 }, cts.Token).GetAwaiter().GetResult();
    host.GetAwaiter().GetResult();
    Eq(4, received!.Length, "host received");
    Eq(3, reply.Length, "joiner got reply");
});

Test("wrong code is rejected and host keeps waiting", () =>
{
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    var host = OfflineBudget.LanSync.LanSyncChannel.HostOnceAsync("123456", b => Task.FromResult(b), cts.Token);
    Thread.Sleep(300);
    bool rejected = false;
    try { OfflineBudget.LanSync.LanSyncChannel.JoinAsync(System.Net.IPAddress.Loopback, "654321", new byte[] { 1 }, cts.Token).GetAwaiter().GetResult(); }
    catch (OfflineBudget.LanSync.LanSyncException) { rejected = true; }
    True(rejected, "wrong code rejected");
    True(!host.IsCompleted, "host still waiting");
    var ok = OfflineBudget.LanSync.LanSyncChannel.JoinAsync(System.Net.IPAddress.Loopback, "123456", new byte[] { 5 }, cts.Token).GetAwaiter().GetResult();
    host.GetAwaiter().GetResult();
    Eq(5, (int)ok[0], "then the right code works");
});

Test("refuses non-home-network addresses", () =>
{
    True(!OfflineBudget.LanSync.LanSyncChannel.IsPrivate(System.Net.IPAddress.Parse("8.8.8.8")), "public rejected");
    True(OfflineBudget.LanSync.LanSyncChannel.IsPrivate(System.Net.IPAddress.Parse("192.168.1.20")), "home allowed");
    bool threw = false;
    try { OfflineBudget.LanSync.LanSyncChannel.JoinAsync(System.Net.IPAddress.Parse("8.8.8.8"), "000000", new byte[1], CancellationToken.None).GetAwaiter().GetResult(); }
    catch (OfflineBudget.LanSync.LanSyncException) { threw = true; }
    True(threw, "join to public IP refused before connecting");
});

Console.WriteLine("Receipt scanner parsing");

string D(int daysAgo, string fmt) => DateTime.Today.AddDays(-daysAgo).ToString(fmt, System.Globalization.CultureInfo.GetCultureInfo("en-GB"));

Test("supermarket receipt: total not subtotal/VAT/change", () =>
{
    var text = $@"TESCO
Express
Kings Road London
VAT Reg No. GB 220 4302 31
MILK 2 PINTS          1.45
BREAD                 1.20
CHICKEN BREAST        5.50
SUBTOTAL              8.15
CLUBCARD SAVING      -0.50
TOTAL                 7.65
CASH                 10.00
CHANGE                2.35
VAT 20%               0.21
{D(3, "dd/MM/yy")} 14:32  Till 4";
    var g = ReceiptParser.Parse(text, null, new[] { "Tesco", "Sainsbury's" });
    Eq(7.65m, g.Total, "total");
    Eq("Tesco", g.Merchant, "known payee");
    Eq(DateOnly.FromDateTime(DateTime.Today.AddDays(-3)), g.Date, "date");
});

Test("card receipt where the amount is on the next line", () =>
{
    var text = $@"PRET A MANGER
Unit 4, Victoria Station
{D(1, "dd.MM.yyyy")} 08:12
Flat White
3.40
Croissant
2.10
Total
5.50
Contactless VISA
5.50";
    var g = ReceiptParser.Parse(text);
    Eq(5.50m, g.Total, "total");
    Eq("Pret A Manger", g.Merchant, "merchant title-cased");
    Eq(DateOnly.FromDateTime(DateTime.Today.AddDays(-1)), g.Date, "date");
});

Test("PDF invoice: amount due, invoice date not due date, company name", () =>
{
    var text = $@"INVOICE
Octopus Energy Ltd
UK House, 164-182 Oxford Street
Invoice number: 104-22931
Invoice date: {D(10, "d MMMM yyyy")}
Due date: {D(-5, "d MMMM yyyy")}
Electricity 01 Oct - 31 Oct       £72.40
Gas                               £24.15
Subtotal                          £96.55
VAT @ 5%                           £4.83
Total amount due                 £101.38";
    var g = ReceiptParser.Parse(text);
    Eq(101.38m, g.Total, "total");
    Eq(4.83m, g.Vat, "vat");
    Eq("Octopus Energy Ltd", g.Merchant, "company");
    Eq(DateOnly.FromDateTime(DateTime.Today.AddDays(-10)), g.Date, "invoice date");
});

Test("thousands separators and comma decimals", () =>
{
    Eq(1234.56m, ReceiptParser.Parse("Total £1,234.56").Total, "uk");
    Eq(12.50m, ReceiptParser.Parse("TOTAL EUR 12,50").Total, "comma decimal");
});

Test("real Windows OCR output: £ read as E or 2, joined columns", () =>
{
    var ocr = "INVOICE\nNorthfield Broadband Ltd Invoice number: NB-77812\n12 Station Road, Leeds LSI 4AB Invoice date: 19 November 2026\n" +
              "VAT Reg No: GB 123 4567 89 Due date: 3 December 2026\nDescription Amount\nFibre 500 broadband - December 2026 E32.50\n" +
              "Static IP address E4.OO\nRouter rental 22.00\nSubtotal 238.50\nVAT @ 27.70\nTotal amount due E46.20\n";
    var g = ReceiptParser.Parse(ocr, new System.Globalization.CultureInfo("en-GB"));
    Eq(46.20m, g.Total, "total");
    Eq(7.70m, g.Vat, "vat");
    Eq("Northfield Broadband Ltd", g.Merchant, "merchant");
    True(g.Amounts.Contains(4.00m) && g.Amounts.Contains(38.50m) && !g.Amounts.Contains(238.50m), "amount list repaired");
});

Test("nothing readable", () =>
{
    var g = ReceiptParser.Parse("~~ blurry ~~");
    True(g.Total is null && g.Date is null, "nothing invented");
});

try { Directory.Delete(tmpDir, true); } catch { }
Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
