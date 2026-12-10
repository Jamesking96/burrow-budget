#if OB_SCREENSHOTS
using OfflineBudget.Core.Models;
using OfflineBudget.Core.Services;

namespace OfflineBudget.Mobile;

/// <summary>
/// ONLY compiled into screenshot/test builds (-p:ObScreenshots=true). Creates a separate demo budget
/// with sample data and opens it without a password prompt, so the UI can be checked in an emulator.
/// </summary>
public static class DemoData
{
    public static bool TryOpen()
    {
        try
        {
            var path = Path.Combine(FileSystem.AppDataDirectory, "demo.obudget");
            const string pw = "demo-password";
            if (File.Exists(path)) File.Delete(path);

            var data = BudgetData.CreateStarter(25);
            var e = new BudgetEngine(data);
            var cur = new Account { Name = "Monzo" };
            var sav = new Account { Name = "Savings", Type = AccountType.Savings, Order = 1 };
            var cc = new Account { Name = "Amex", Type = AccountType.CreditCard, Order = 2 };
            data.Accounts.AddRange(new[] { cur, sav, cc });
            var p = e.CurrentPeriod();
            e.AddStartingBalance(cur, 1200m, p.Start.AddMonths(-3));
            e.AddStartingBalance(cc, -300m, p.Start.AddMonths(-3));
            Guid Cat(string n) => data.Categories.First(c => c.Name == n).Id;

            for (int i = 3; i >= 0; i--)
            {
                var pp = p with { Index = p.Index - i };
                data.Transactions.Add(new Transaction { AccountId = cur.Id, Date = pp.Start, Amount = 2400m, CategoryId = SystemIds.Income, Payee = "Salary" });
                e.SetAssigned(Cat("Rent / Mortgage"), pp, 950m);
                e.SetAssigned(Cat("Groceries"), pp, 320m);
                e.SetAssigned(Cat("Energy"), pp, 85m);
                e.SetAssigned(Cat("Eating Out"), pp, 80m);
                e.SetAssigned(Cat("Emergency Fund"), pp, 200m);
                data.Transactions.Add(new Transaction { AccountId = cur.Id, Date = pp.Start.AddDays(1), Amount = -950m, CategoryId = Cat("Rent / Mortgage"), Payee = "Landlord" });
                data.Transactions.Add(new Transaction { AccountId = cur.Id, Date = pp.Start.AddDays(3), Amount = -(120m + i * 7), CategoryId = Cat("Groceries"), Payee = "Tesco" });
                data.Transactions.Add(new Transaction { AccountId = cc.Id, Date = pp.Start.AddDays(5), Amount = -(64m + i * 9), CategoryId = Cat("Groceries"), Payee = "Sainsbury's" });
                data.Transactions.Add(new Transaction { AccountId = cc.Id, Date = pp.Start.AddDays(6), Amount = -(38m + i * 4), CategoryId = Cat("Eating Out"), Payee = "Nando's" });
                data.Transactions.Add(new Transaction { AccountId = cur.Id, Date = pp.Start.AddDays(8), Amount = -85m, CategoryId = Cat("Energy"), Payee = "Octopus Energy" });
            }
            data.Transactions.Add(new Transaction { AccountId = cc.Id, Date = p.Start.AddDays(2), Amount = -22.40m, Payee = "AMZN Mktp UK" });
            data.Transactions.Add(new Transaction { AccountId = cur.Id, Date = p.Start.AddDays(4), Amount = -61.5m, CategoryId = Cat("Eating Out"), Payee = "Dishoom" });
            e.CreateTransfer(cur.Id, sav.Id, 200m, p.Start.AddDays(2), "Monthly saving");

            var today = DateOnly.FromDateTime(DateTime.Today);
            data.Bills.Add(new RecurringBill { Name = "Council Tax", Amount = 142m, NextDue = today.AddDays(3), CategoryId = Cat("Council Tax"), AccountId = cur.Id });
            data.Bills.Add(new RecurringBill { Name = "Octopus Energy", Amount = 85m, NextDue = today.AddDays(9), CategoryId = Cat("Energy"), AccountId = cur.Id });
            data.Bills.Add(new RecurringBill { Name = "Netflix", Amount = 10.99m, IsSubscription = true, NextDue = today.AddDays(12), CategoryId = Cat("Streaming"), AccountId = cc.Id });
            data.Bills.Add(new RecurringBill { Name = "Spotify", Amount = 11.99m, IsSubscription = true, NextDue = today.AddDays(-1), CategoryId = Cat("Streaming"), AccountId = cc.Id });
            data.Goals.Add(new SavingsGoal { Name = "Emergency fund", Target = 3000m, TargetDate = today.AddMonths(10), CategoryId = Cat("Emergency Fund") });
            var hol = data.Categories.First(c => c.Name == "Holidays");
            e.SetAssigned(hol.Id, p, 150m);
            data.Goals.Add(new SavingsGoal { Name = "Japan trip", Target = 2500m, TargetDate = today.AddMonths(14), CategoryId = hol.Id });
            data.Rules.Add(new ImportRule { Contains = "TESCO", CategoryId = Cat("Groceries") });

            var store = EncryptedStore.Create(path, pw, data, 20_000);
            Session.Start(store, data);
            return true;
        }
        catch { return false; }
    }
}
#endif
