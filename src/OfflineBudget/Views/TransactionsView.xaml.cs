using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OfflineBudget.Core.Models;
using OfflineBudget.Core.Services;
using OfflineBudget.Dialogs;

namespace OfflineBudget.Views;

public sealed class TxRow : INotifyPropertyChanged
{
    public TxRow(Transaction t, IReadOnlyList<Combo> options)
    {
        T = t;
        Options = options;
    }

    public Transaction T { get; }
    public IReadOnlyList<Combo> Options { get; }

    public DateOnly Date => T.Date;
    public string DateText => Session.Date(T.Date);
    public string AccountName => Session.Data.FindAccount(T.AccountId)?.Name ?? "?";
    public string Payee => T.Payee;
    public string Memo => T.Memo;
    public decimal Amount => T.Amount;
    public string AmountText => Session.Money(T.Amount);
    public Brush AmountBrush => T.Amount < 0 ? Palette.Text : Palette.Positive;
    public string CategoryName => T.IsTransfer ? TransferText : Session.Data.CategoryName(T.CategoryId);

    public string TransferText => T.IsTransfer ? $"Transfer ({Session.Data.FindAccount(T.TransferAccountId)?.Name})" : "";
    public Visibility ComboVisibility => T.IsTransfer ? Visibility.Collapsed : Visibility.Visible;
    public Visibility TransferVisibility => T.IsTransfer ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Category id, with Guid.Empty standing for "uncategorised" so the combo can show it.</summary>
    public Guid CategoryKey
    {
        get => T.CategoryId ?? Guid.Empty;
        set
        {
            var newId = value == Guid.Empty ? (Guid?)null : value;
            if (newId == T.CategoryId) return;
            T.CategoryId = newId;
            Session.Save();
            Changed();
        }
    }

    public void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class TransactionsView : UserControl, IPage
{
    private bool _loading;
    private List<Combo> _options = new();

    private static readonly string[] Ranges = { "All time", "This period", "Last period", "Last 90 days", "This year" };

    public TransactionsView()
    {
        InitializeComponent();
        foreach (var r in Ranges) RangeFilter.Items.Add(r);
        RangeFilter.SelectedIndex = 0;
    }

    private Window? Owner => Window.GetWindow(this);

    public void ShowUncategorisedOnly()
    {
        _loading = true;
        AccountFilter.SelectedIndex = 0;
        RangeFilter.SelectedIndex = 0;
        SearchBox.Text = "";
        UncategorisedOnly.IsChecked = true;
        _loading = false;
        Reload();
    }

    public void Refresh()
    {
        _loading = true;
        var selected = (AccountFilter.SelectedItem as Combo)?.Value;
        AccountFilter.Items.Clear();
        AccountFilter.Items.Add(new Combo(null, "All accounts"));
        foreach (var a in Session.AccountChoices(includeClosed: true)) AccountFilter.Items.Add(a);
        AccountFilter.SelectedItem = AccountFilter.Items.Cast<Combo>().FirstOrDefault(c => Equals(c.Value, selected)) ?? AccountFilter.Items[0];
        _loading = false;

        _options = Session.CategoryChoices(includeIncome: true, includeNone: false).ToList();
        _options.Insert(0, new Combo(Guid.Empty, "— Uncategorised —"));
        Reload();
    }

    private void OnFilterChanged(object sender, RoutedEventArgs e)
    {
        if (!_loading && IsLoaded) Reload();
    }

    private void Reload()
    {
        IEnumerable<Transaction> q = Session.Data.Transactions;

        if ((AccountFilter.SelectedItem as Combo)?.Value is Guid acc) q = q.Where(t => t.AccountId == acc);

        var engine = Session.Engine;
        var today = DateOnly.FromDateTime(DateTime.Today);
        var current = engine.CurrentPeriod();
        q = (RangeFilter.SelectedItem as string) switch
        {
            "This period" => q.Where(t => current.Contains(t.Date)),
            "Last period" => q.Where(t => current.Previous.Contains(t.Date)),
            "Last 90 days" => q.Where(t => t.Date >= today.AddDays(-90)),
            "This year" => q.Where(t => t.Date.Year == today.Year),
            _ => q
        };

        if (UncategorisedOnly.IsChecked == true) q = q.Where(t => !t.IsTransfer && t.CategoryId is null);

        var search = SearchBox.Text.Trim();
        if (search.Length > 0)
            q = q.Where(t => t.Payee.Contains(search, StringComparison.OrdinalIgnoreCase)
                             || t.Memo.Contains(search, StringComparison.OrdinalIgnoreCase)
                             || Session.Data.CategoryName(t.CategoryId).Contains(search, StringComparison.OrdinalIgnoreCase)
                             || t.Amount.ToString("0.00").Contains(search));

        var rows = q.OrderByDescending(t => t.Date).ThenByDescending(t => t.Amount).Select(t => new TxRow(t, _options)).ToList();
        Grid.ItemsSource = rows;

        decimal inflow = rows.Where(r => r.Amount > 0).Sum(r => r.Amount);
        decimal outflow = rows.Where(r => r.Amount < 0).Sum(r => r.Amount);
        Footer.Text = $"{rows.Count} transactions   ·   In {Session.Money(inflow)}   ·   Out {Session.Money(-outflow)}   ·   Net {Session.Money(inflow + outflow)}";
    }

    private List<TxRow> SelectedRows => Grid.SelectedItems.OfType<TxRow>().ToList();
    private Guid? CurrentAccountFilter => (AccountFilter.SelectedItem as Combo)?.Value as Guid?;

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        if (TransactionEditor.Add(Owner, CurrentAccountFilter)) Reload();
    }

    private void OnTransfer(object sender, RoutedEventArgs e)
    {
        if (TransactionEditor.Transfer(Owner, CurrentAccountFilter)) Reload();
    }

    private void OnScan(object sender, RoutedEventArgs e)
    {
        if (ReceiptDialog.Scan(Owner, CurrentAccountFilter)) Refresh();
    }

    private void OnImport(object sender, RoutedEventArgs e)
    {
        if (Session.Data.Accounts.Count(a => !a.Closed) == 0) { FormDialog.Tell(Owner, "Add an account first (Accounts page)."); return; }
        var w = new CsvImportWindow(CurrentAccountFilter) { Owner = Owner };
        if (w.ShowDialog() == true) Refresh();
    }

    private void OnEdit(object sender, RoutedEventArgs e)
    {
        if (SelectedRows.FirstOrDefault() is { } row && TransactionEditor.Edit(Owner, row.T)) Reload();
    }

    private void OnGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Ignore double-clicks on the category combo.
        if (e.OriginalSource is DependencyObject d && FindParent<ComboBox>(d) is not null) return;
        OnEdit(sender, e);
    }

    private void OnGridKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete) { OnDelete(sender, e); e.Handled = true; }
        else if (e.Key == Key.Enter) { OnEdit(sender, e); e.Handled = true; }
    }

    private void OnBulkCategory(object sender, RoutedEventArgs e)
    {
        var rows = SelectedRows.Where(r => !r.T.IsTransfer).ToList();
        if (rows.Count == 0) { FormDialog.Tell(Owner, "Select one or more transactions (not transfers) first."); return; }

        var payees = rows.Select(r => r.T.Payee).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var f = new FormDialog($"Set category for {rows.Count} transaction(s)", "Apply")
            .Combo("cat", "Category", _options, rows[0].CategoryKey);
        if (payees.Count == 1)
        {
            f.Check("rule", $"Always use this category when importing \"{payees[0]}\"", true);
            f.Text("contains", "Rule matches descriptions containing", payees[0], "Shorten this to match more variations, e.g. \"TESCO\".");
        }
        if (!f.ShowFor(Owner)) return;

        var key = f.GetValue<Guid>("cat");
        Guid? catId = key == Guid.Empty ? null : key;
        foreach (var r in rows) r.T.CategoryId = catId;

        if (payees.Count == 1 && f.GetBool("rule") && catId is { } cid && f.GetText("contains").Length > 0)
        {
            var contains = f.GetText("contains");
            Session.Data.Rules.RemoveAll(x => x.Contains.Equals(contains, StringComparison.OrdinalIgnoreCase));
            Session.Data.Rules.Insert(0, new ImportRule { Contains = contains, CategoryId = cid });
        }
        Session.Save();
        Reload();
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        var rows = SelectedRows;
        if (rows.Count == 0) return;
        bool transfers = rows.Any(r => r.T.IsTransfer);
        var msg = rows.Count == 1 ? $"Delete \"{rows[0].Payee}\" ({rows[0].AmountText}) on {rows[0].DateText}?" : $"Delete {rows.Count} transactions?";
        if (transfers) msg += "\n\nThe matching side of any transfer is deleted too.";
        if (!FormDialog.Confirm(Owner, msg, "Delete")) return;
        foreach (var r in rows) Session.Engine.DeleteTransaction(r.T);
        Session.Save();
        Reload();
    }

    private static T? FindParent<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d is not null)
        {
            if (d is T t) return t;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }
}
