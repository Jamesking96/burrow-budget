using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OfflineBudget.Core.Models;
using OfflineBudget.Dialogs;

namespace OfflineBudget.Views;

public sealed class AccountRow
{
    public required Account A { get; init; }
    public string Name => A.Name;
    public string TypeText => Session.AccountTypeLabel(A.Type);
    public int Count { get; init; }
    public string LastText { get; init; } = "";
    public string StatusText => A.Closed ? "Closed" : "Open";
    public decimal Balance { get; init; }
    public string BalanceText => Session.Money(Balance);
    public Brush BalanceBrush => Palette.ForAmount(Balance);
}

public partial class AccountsView : UserControl, IPage
{
    public AccountsView() => InitializeComponent();

    private Window? Owner => Window.GetWindow(this);
    private AccountRow? Selected => Grid.SelectedItem as AccountRow;

    private static readonly Combo[] Types = Enum.GetValues<AccountType>().Select(t => new Combo(t, Session.AccountTypeLabel(t))).ToArray();

    public void Refresh()
    {
        var engine = Session.Engine;
        var rows = Session.Data.Accounts.OrderBy(a => a.Closed).ThenBy(a => a.Order).Select(a =>
        {
            var txns = Session.Data.Transactions.Where(t => t.AccountId == a.Id).ToList();
            return new AccountRow
            {
                A = a,
                Count = txns.Count,
                LastText = txns.Count == 0 ? "" : Session.Date(txns.Max(t => t.Date)),
                Balance = txns.Sum(t => t.Amount)
            };
        }).ToList();
        Grid.ItemsSource = rows;

        var open = rows.Where(r => !r.A.Closed).ToList();
        NetWorthValue.Text = Session.Money(open.Sum(r => r.Balance));
        CashValue.Text = Session.Money(open.Where(r => r.A.Type != AccountType.CreditCard).Sum(r => r.Balance));
        CreditValue.Text = Session.Money(open.Where(r => r.A.Type == AccountType.CreditCard).Sum(r => r.Balance));
        CreditValue.Foreground = open.Any(r => r.A.Type == AccountType.CreditCard && r.Balance < 0) ? Palette.Negative : Palette.Text;
    }

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        var f = new FormDialog("Add account", "Add")
            .Text("name", "Account name", "", "e.g. Monzo, Barclays Current, Amex")
            .Combo("type", "Type", Types, AccountType.Current)
            .Money("balance", "Current balance (£)", 0m, "For a credit card, enter what you owe as a negative number, e.g. -350.00")
            .Date("date", "Balance as of", DateOnly.FromDateTime(DateTime.Today));
        f.Validate = x => x.GetText("name").Length == 0 ? "Enter a name." : !x.TryGetMoney("balance", out _) ? "That balance isn't valid." : x.GetDate("date") is null ? "Pick a date." : null;
        if (!f.ShowFor(Owner)) return;

        var a = new Account
        {
            Name = f.GetText("name"),
            Type = f.GetValue<AccountType>("type"),
            Order = Session.Data.Accounts.Count == 0 ? 0 : Session.Data.Accounts.Max(x => x.Order) + 1
        };
        Session.Data.Accounts.Add(a);
        var bal = f.GetMoney("balance");
        if (bal != 0) Session.Engine.AddStartingBalance(a, bal, f.GetDate("date")!.Value);
        Session.Save();
        Refresh();
        if (bal > 0)
            FormDialog.Tell(Owner, $"{Session.Money(bal)} has been added to Ready to Assign. Head to the Budget page to give it a job.");
    }

    private void OnEdit(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        var f = new FormDialog("Edit account")
            .Text("name", "Account name", row.A.Name)
            .Combo("type", "Type", Types, row.A.Type);
        f.Validate = x => x.GetText("name").Length == 0 ? "Enter a name." : null;
        if (!f.ShowFor(Owner)) return;
        row.A.Name = f.GetText("name");
        row.A.Type = f.GetValue<AccountType>("type");
        Session.Save();
        Refresh();
    }

    private void OnAdjust(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        var f = new FormDialog($"Adjust balance: {row.A.Name}", "Adjust")
            .Info($"The app thinks this account holds {Session.Money(row.Balance)}. Enter the real balance from your bank and the difference is recorded as an adjustment.")
            .Money("real", "Real balance (£)", row.Balance)
            .Combo("cat", "Record the difference in", Session.CategoryChoices(includeIncome: true, includeNone: true), SystemIds.Income,
                   "Usually Income (Ready to Assign), or the category the missing spending belongs to.");
        f.Validate = x => !x.TryGetMoney("real", out _) ? "That amount isn't valid." : null;
        if (!f.ShowFor(Owner)) return;
        var diff = f.GetMoney("real") - row.Balance;
        if (diff == 0) return;
        Session.Data.Transactions.Add(new Transaction
        {
            AccountId = row.A.Id,
            Date = DateOnly.FromDateTime(DateTime.Today),
            Payee = "Balance adjustment",
            Amount = diff,
            CategoryId = f.GetValue("cat") as Guid?
        });
        Session.Save();
        Refresh();
    }

    private void OnViewTransactions(object sender, RoutedEventArgs e) => MainWindow.Current?.Navigate("transactions");

    private void OnToggleClosed(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        if (!row.A.Closed && row.Balance != 0 &&
            !FormDialog.Confirm(Owner, $"{row.A.Name} still has a balance of {row.BalanceText}. Close it anyway?\n\nClosed accounts keep their history but are hidden from pickers."))
            return;
        row.A.Closed = !row.A.Closed;
        Session.Save();
        Refresh();
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        var msg = row.Count == 0
            ? $"Delete {row.A.Name}?"
            : $"Delete {row.A.Name} AND its {row.Count} transactions?\n\nThis changes your budget history. Closing the account is usually better.";
        if (!FormDialog.Confirm(Owner, msg, "Delete account")) return;
        foreach (var t in Session.Data.Transactions.Where(t => t.AccountId == row.A.Id).ToList())
            Session.Engine.DeleteTransaction(t);
        foreach (var b in Session.Data.Bills.Where(b => b.AccountId == row.A.Id)) b.AccountId = null;
        Session.Data.Accounts.Remove(row.A);
        Session.Save();
        Refresh();
    }

    private void OnTransfer(object sender, RoutedEventArgs e)
    {
        if (TransactionEditor.Transfer(Owner, Selected?.A.Id)) Refresh();
    }
}
