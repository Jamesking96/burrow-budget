using System.Windows;
using OfflineBudget.Core.Models;

namespace OfflineBudget.Dialogs;

/// <summary>Add / edit / transfer dialogs for transactions.</summary>
public static class TransactionEditor
{
    private static readonly Combo[] Directions = { new("out", "Money out (spending)"), new("in", "Money in (income / refund)") };

    private static List<Combo> CategoryOptions()
    {
        var list = Session.CategoryChoices(includeIncome: true, includeNone: false).ToList();
        list.Insert(0, new Combo(Guid.Empty, "— Uncategorised —"));
        return list;
    }

    public static bool Add(Window? owner, Guid? defaultAccount)
    {
        if (!Session.Data.Accounts.Any(a => !a.Closed)) { FormDialog.Tell(owner, "Add an account first (Accounts page)."); return false; }
        var t = new Transaction { Date = DateOnly.FromDateTime(DateTime.Today), AccountId = defaultAccount ?? Session.Data.Accounts.First(a => !a.Closed).Id };
        if (!ShowEditor(owner, t, "Add transaction")) return false;
        Session.Data.Transactions.Add(t);
        Session.Save();
        return true;
    }

    public static bool Edit(Window? owner, Transaction t)
    {
        if (t.IsTransfer) return EditTransfer(owner, t);
        if (!ShowEditor(owner, t, "Edit transaction")) return false;
        Session.Save();
        return true;
    }

    private static bool ShowEditor(Window? owner, Transaction t, string title)
    {
        var f = new FormDialog(title)
            .Combo("account", "Account", Session.AccountChoices(includeClosed: true), t.AccountId)
            .Date("date", "Date", t.Date)
            .Text("payee", "Payee", t.Payee)
            .Combo("dir", "Type", Directions, t.Amount > 0 ? "in" : "out")
            .Money("amount", "Amount (£)", t.Amount == 0 ? null : Math.Abs(t.Amount))
            .Combo("cat", "Category", CategoryOptions(), t.CategoryId ?? Guid.Empty,
                   "Income goes to Ready to Assign. Refunds can go back into the category you spent from.")
            .Text("memo", "Memo (optional)", t.Memo);

        f.Validate = x =>
        {
            if (x.GetDate("date") is null) return "Pick a date.";
            if (x.GetText("payee").Length == 0) return "Enter a payee.";
            if (!x.TryGetMoney("amount", out var a) || a == 0) return "Enter an amount.";
            return null;
        };
        if (!f.ShowFor(owner)) return false;

        t.AccountId = f.GetValue<Guid>("account");
        t.Date = f.GetDate("date")!.Value;
        t.Payee = f.GetText("payee");
        var amount = Math.Abs(f.GetMoney("amount"));
        t.Amount = (string)f.GetValue("dir")! == "in" ? amount : -amount;
        var cat = f.GetValue<Guid>("cat");
        t.CategoryId = cat == Guid.Empty ? null : cat;
        t.Memo = f.GetText("memo");
        return true;
    }

    public static bool Transfer(Window? owner, Guid? fromAccount)
    {
        var accounts = Session.AccountChoices().ToList();
        if (accounts.Count < 2) { FormDialog.Tell(owner, "You need at least two accounts to make a transfer."); return false; }
        var from = fromAccount ?? (Guid)accounts[0].Value!;
        var to = (Guid)accounts.First(a => !Equals(a.Value, from)).Value!;

        var f = new FormDialog("Transfer between accounts", "Transfer")
            .Info("Transfers move money between your own accounts. They don't change your budget. Paying off a credit card is a transfer.")
            .Combo("from", "From", accounts, from)
            .Combo("to", "To", accounts, to)
            .Money("amount", "Amount (£)", null)
            .Date("date", "Date", DateOnly.FromDateTime(DateTime.Today))
            .Text("memo", "Memo (optional)", "");
        f.Validate = x =>
        {
            if (Equals(x.GetValue("from"), x.GetValue("to"))) return "Choose two different accounts.";
            if (!x.TryGetMoney("amount", out var a) || a == 0) return "Enter an amount.";
            if (x.GetDate("date") is null) return "Pick a date.";
            return null;
        };
        if (!f.ShowFor(owner)) return false;

        Session.Engine.CreateTransfer(f.GetValue<Guid>("from"), f.GetValue<Guid>("to"), f.GetMoney("amount"), f.GetDate("date")!.Value, f.GetText("memo"));
        Session.Save();
        return true;
    }

    private static bool EditTransfer(Window? owner, Transaction t)
    {
        var pair = Session.Data.Transactions.FirstOrDefault(x => x.Id == t.TransferPairId);
        var f = new FormDialog("Edit transfer")
            .Info(t.Payee)
            .Money("amount", "Amount (£)", Math.Abs(t.Amount))
            .Date("date", "Date", t.Date)
            .Text("memo", "Memo", t.Memo);
        f.Validate = x => !x.TryGetMoney("amount", out var a) || a == 0 ? "Enter an amount." : x.GetDate("date") is null ? "Pick a date." : null;
        if (!f.ShowFor(owner)) return false;

        var amount = Math.Abs(f.GetMoney("amount"));
        var date = f.GetDate("date")!.Value;
        foreach (var x in new[] { t, pair })
        {
            if (x is null) continue;
            x.Amount = x.Amount < 0 ? -amount : amount;
            x.Date = date;
            x.Memo = f.GetText("memo");
        }
        Session.Save();
        return true;
    }
}
