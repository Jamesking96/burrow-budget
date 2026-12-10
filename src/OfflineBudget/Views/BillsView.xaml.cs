using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OfflineBudget.Core.Models;
using OfflineBudget.Dialogs;

namespace OfflineBudget.Views;

public sealed class BillRow
{
    public required RecurringBill B { get; init; }
    public required int Days { get; init; }
    public string Name => B.Name;
    public string Kind => !B.Active ? "Paused" : B.IsSubscription ? "Subscription" : "Bill";
    public string FrequencyText => Session.FrequencyLabel(B.Frequency);
    public DateOnly Due => B.NextDue;
    public string DueText => Session.Date(B.NextDue);
    public string WhenText => B.Active ? Session.DaysAway(Days) : "paused";
    public Brush WhenBg => !B.Active ? Palette.NeutralBg : Days < 0 ? Palette.NegativeBg : Days <= Session.Data.Settings.BillReminderDays ? Palette.WarningBg : Palette.NeutralBg;
    public string CategoryText => Session.Data.CategoryName(B.CategoryId);
    public string AccountText => Session.Data.FindAccount(B.AccountId)?.Name ?? "";
    public string MonthlyText => Session.Money(B.MonthlyEquivalent);
    public string AmountText => Session.Money(B.Amount);
}

public partial class BillsView : UserControl, IPage
{
    public BillsView() => InitializeComponent();

    private Window? Owner => Window.GetWindow(this);
    private BillRow? Selected => Grid.SelectedItem as BillRow;

    private static readonly Combo[] Frequencies = Enum.GetValues<Frequency>().Select(f => new Combo(f, Session.FrequencyLabel(f))).ToArray();
    private static readonly Combo[] Kinds = { new(false, "Bill (rent, council tax, energy…)"), new(true, "Subscription (Netflix, Spotify, gym…)") };

    public void Refresh()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var bills = Session.Data.Bills;
        Grid.ItemsSource = bills.OrderBy(b => !b.Active).ThenBy(b => b.NextDue)
            .Select(b => new BillRow { B = b, Days = b.NextDue.DayNumber - today.DayNumber }).ToList();

        var active = bills.Where(b => b.Active).ToList();
        BillsMonthly.Text = Session.Money(active.Where(b => !b.IsSubscription).Sum(b => b.MonthlyEquivalent));
        var subs = active.Where(b => b.IsSubscription).Sum(b => b.MonthlyEquivalent);
        SubsMonthly.Text = Session.Money(subs);
        SubsYearly.Text = Session.Money(subs * 12);
        int days = Session.Data.Settings.BillReminderDays;
        DueSoonLabel.Text = $"Due in the next {days} days";
        DueSoon.Text = Session.Money(Session.Engine.UpcomingBills(today, days).Sum(u => u.Bill.Amount));
    }

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        var b = new RecurringBill { NextDue = DateOnly.FromDateTime(DateTime.Today), AccountId = Session.Data.Accounts.FirstOrDefault(a => !a.Closed)?.Id };
        if (!ShowEditor(b, "Add bill or subscription")) return;
        Session.Data.Bills.Add(b);
        Session.Save();
        Refresh();
    }

    private void OnEdit(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        if (!ShowEditor(row.B, "Edit")) return;
        Session.Save();
        Refresh();
    }

    private bool ShowEditor(RecurringBill b, string title)
    {
        var accounts = Session.AccountChoices().ToList();
        accounts.Insert(0, new Combo(null, "— Don't record payments —"));
        var f = new FormDialog(title)
            .Text("name", "Name", b.Name, "e.g. Council Tax, Octopus Energy, Netflix")
            .Combo("kind", "Kind", Kinds, b.IsSubscription)
            .Money("amount", "Amount each time (£)", b.Amount == 0 ? null : b.Amount)
            .Combo("freq", "How often", Frequencies, b.Frequency)
            .Date("due", "Next due date", b.NextDue)
            .Combo("cat", "Budget category", Session.CategoryChoices(includeIncome: false, includeNone: true), b.CategoryId,
                   "\"Fund bills\" on the Budget page uses this to assign enough to cover it.")
            .Combo("acc", "Paid from", accounts, b.AccountId, "\"Mark paid\" records the payment in this account.");
        f.Validate = x =>
            x.GetText("name").Length == 0 ? "Enter a name." :
            !x.TryGetMoney("amount", out var a) || a <= 0 ? "Enter the amount (a positive number)." :
            x.GetDate("due") is null ? "Pick the next due date." : null;
        if (!f.ShowFor(Owner)) return false;

        b.Name = f.GetText("name");
        b.IsSubscription = f.GetValue<bool>("kind");
        b.Amount = Math.Abs(f.GetMoney("amount"));
        b.Frequency = f.GetValue<Frequency>("freq");
        b.NextDue = f.GetDate("due")!.Value;
        b.CategoryId = f.GetValue("cat") as Guid?;
        b.AccountId = f.GetValue("acc") as Guid?;
        return true;
    }

    private void OnPaid(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        var b = row.B;
        if (b.AccountId is null)
        {
            FormDialog.Tell(Owner, $"\"{b.Name}\" has no \"Paid from\" account, so no payment can be recorded. Edit it to add one, or use Skip.");
            return;
        }
        var f = new FormDialog($"Mark {b.Name} as paid", "Record payment")
            .Money("amount", "Amount paid (£)", b.Amount)
            .Date("date", "Paid on", b.NextDue <= DateOnly.FromDateTime(DateTime.Today) ? b.NextDue : DateOnly.FromDateTime(DateTime.Today));
        f.Validate = x => !x.TryGetMoney("amount", out var a) || a <= 0 ? "Enter the amount." : x.GetDate("date") is null ? "Pick a date." : null;
        if (!f.ShowFor(Owner)) return;

        var t = Session.Engine.MarkBillPaid(b, f.GetDate("date"));
        if (t is not null) t.Amount = -Math.Abs(f.GetMoney("amount"));
        Session.Save();
        Refresh();
    }

    private void OnSkip(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        row.B.NextDue = RecurringBill.Step(row.B.NextDue, row.B.Frequency);
        Session.Save();
        Refresh();
    }

    private void OnToggle(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        row.B.Active = !row.B.Active;
        Session.Save();
        Refresh();
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        if (!FormDialog.Confirm(Owner, $"Delete \"{row.Name}\"? Payments already recorded stay in your transactions.")) return;
        Session.Data.Bills.Remove(row.B);
        Session.Save();
        Refresh();
    }
}
