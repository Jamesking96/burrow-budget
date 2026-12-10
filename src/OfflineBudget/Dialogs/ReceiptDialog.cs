using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using OfflineBudget.Core.Models;
using OfflineBudget.Core.Services;
using OfflineBudget.Services;

namespace OfflineBudget.Dialogs;

/// <summary>
/// "Scan receipt": pick a photo or PDF, read it with Windows' on-device OCR, and review a pre-filled
/// transaction before saving. Nothing is saved until you click Add.
/// </summary>
public sealed class ReceiptDialog : Window
{
    private readonly string _path;
    private readonly Image _preview = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8), FontWeight = FontWeights.SemiBold };
    private readonly ComboBox _account = new();
    private readonly DatePicker _date = new() { Width = 160, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _payee = new();
    private readonly TextBox _amount = new() { Width = 160, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly WrapPanel _otherAmounts = new() { Margin = new Thickness(0, 4, 0, 0) };
    private readonly ComboBox _category = new();
    private readonly TextBox _memo = new();
    private readonly CheckBox _remember = new() { Content = "Always use this category for this shop", Margin = new Thickness(0, 8, 0, 0), IsChecked = true };
    private readonly TextBlock _duplicate = new() { TextWrapping = TextWrapping.Wrap, Foreground = Palette.Negative, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBox _rawText = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 140, FontFamily = new FontFamily("Consolas"), FontSize = 11.5 };
    private readonly Button _add;
    private readonly StackPanel _pageButtons = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
    private List<OcrPage> _pages = new();
    private Guid? _suggestedCategory;

    /// <summary>Asks for a file, then shows the review window. Returns true if a transaction was added.</summary>
    public static bool Scan(Window? owner, Guid? defaultAccount)
    {
        if (!Session.Data.Accounts.Any(a => !a.Closed)) { FormDialog.Tell(owner, "Add an account first (Accounts page)."); return false; }
        var dlg = new OpenFileDialog { Filter = ReceiptOcr.FileFilter, Title = "Choose a receipt photo or invoice PDF" };
        if (dlg.ShowDialog(owner) != true) return false;
        var w = new ReceiptDialog(dlg.FileName, defaultAccount) { Owner = owner };
        return w.ShowDialog() == true;
    }

    private ReceiptDialog(string path, Guid? defaultAccount)
    {
        _path = path;
        Title = "Scan receipt: " + Path.GetFileName(path);
        Width = 980;
        Height = 700;
        MinWidth = 760;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = (Brush)Application.Current.Resources["PageBg"];

        foreach (var a in Session.AccountChoices()) _account.Items.Add(a);
        _account.SelectedItem = _account.Items.Cast<Combo>().FirstOrDefault(c => Equals(c.Value, defaultAccount)) ?? _account.Items[0];
        foreach (var c in CategoryOptions()) _category.Items.Add(c);
        _category.SelectedIndex = 0;
        _date.SelectedDate = DateTime.Today;
        _memo.Text = "Scanned receipt";

        _amount.TextChanged += (_, _) => CheckDuplicate();
        _date.SelectedDateChanged += (_, _) => CheckDuplicate();
        _account.SelectionChanged += (_, _) => CheckDuplicate();
        _payee.LostFocus += (_, _) => SuggestCategoryForPayee();

        _add = new Button { Content = "Add transaction", Style = (Style)Application.Current.Resources["Primary"], IsDefault = true, Padding = new Thickness(18, 7, 18, 7), IsEnabled = false };
        _add.Click += (_, _) => Add();
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(0) };

        // Left: the receipt
        var left = new DockPanel { Margin = new Thickness(0, 0, 16, 0) };
        DockPanel.SetDock(_pageButtons, Dock.Bottom);
        left.Children.Add(_pageButtons);
        left.Children.Add(new Border
        {
            Style = (Style)Application.Current.Resources["Card"],
            Padding = new Thickness(8),
            Child = new ScrollViewer { Content = _preview, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
        });

        // Right: the form
        var form = new StackPanel();
        form.Children.Add(_status);
        void Field(string label, UIElement control)
        {
            form.Children.Add(new TextBlock { Text = label, Style = (Style)Application.Current.Resources["FieldLabel"] });
            form.Children.Add(control);
        }
        Field("Shop / payee", _payee);
        Field($"Total paid ({Session.Culture.NumberFormat.CurrencySymbol})", _amount);
        form.Children.Add(_otherAmounts);
        Field("Date", _date);
        Field("Category", _category);
        form.Children.Add(_remember);
        Field("Paid from", _account);
        Field("Memo", _memo);
        form.Children.Add(_duplicate);
        form.Children.Add(new Expander { Header = "Text the scanner read", Margin = new Thickness(0, 12, 0, 0), Content = _rawText });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(_add);
        buttons.Children.Add(cancel);

        var right = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        right.Children.Add(buttons);
        right.Children.Add(new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        var grid = new Grid { Margin = new Thickness(20, 16, 20, 16) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 330 });
        grid.Children.Add(left);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        Content = grid;

        Loaded += async (_, _) => await ReadReceipt();
    }

    private static IEnumerable<Combo> CategoryOptions()
    {
        yield return new Combo(Guid.Empty, "— Uncategorised —");
        foreach (var c in Session.CategoryChoices(includeIncome: false, includeNone: false)) yield return c;
    }

    private async Task ReadReceipt()
    {
        _status.Foreground = Palette.Neutral;
        _status.Text = "Reading the receipt on this PC…";
        try
        {
            _pages = await ReceiptOcr.ReadAsync(_path);
            ShowPage(0);
            if (_pages.Count > 1)
                for (int i = 0; i < _pages.Count; i++)
                {
                    int n = i;
                    var b = new Button { Content = $"Page {i + 1}", Padding = new Thickness(10, 3, 10, 3) };
                    b.Click += (_, _) => ShowPage(n);
                    _pageButtons.Children.Add(b);
                }

            var text = string.Join("\n", _pages.Select(p => p.Text));
            _rawText.Text = text;
            var guess = ReceiptParser.Parse(text, Session.Culture, Session.Engine.KnownPayees());

            if (guess.Merchant is { } m) _payee.Text = m;
            if (guess.Total is { } t) _amount.Text = t.ToString("0.00");
            if (guess.Date is { } d) _date.SelectedDate = d.ToDateTime(TimeOnly.MinValue);
            if (guess.Vat is { } v) _memo.Text = $"Scanned receipt (VAT {Session.Money(v)})";
            foreach (var a in guess.Amounts.Where(a => a != guess.Total).Take(6))
            {
                var b = new Button { Content = Session.Money(a), Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 6, 4), FontSize = 12, ToolTip = "Use this amount instead" };
                b.Click += (_, _) => _amount.Text = a.ToString("0.00");
                _otherAmounts.Children.Add(b);
            }
            if (_otherAmounts.Children.Count > 0)
                _otherAmounts.Children.Insert(0, new TextBlock { Text = "Other amounts on it:", Foreground = Palette.Neutral, FontSize = 12, Margin = new Thickness(0, 3, 8, 0) });
            SuggestCategoryForPayee();

            if (!guess.FoundAnything)
            {
                _status.Foreground = Palette.Negative;
                _status.Text = "Couldn't read much from this one. Fill in the details yourself, or try a sharper, flatter photo.";
            }
            else
            {
                _status.Foreground = Palette.Positive;
                var missing = new List<string>();
                if (guess.Merchant is null) missing.Add("shop");
                if (guess.Total is null) missing.Add("total");
                if (guess.Date is null) missing.Add("date");
                _status.Text = missing.Count == 0
                    ? "Read it. Check the details below, then click Add transaction."
                    : $"Read most of it. Please fill in the {string.Join(" and ", missing)}.";
            }
        }
        catch (Exception ex)
        {
            _status.Foreground = Palette.Negative;
            _status.Text = "Couldn't read that file: " + ex.Message + "\nYou can still type the details in.";
        }
        finally
        {
            _add.IsEnabled = true;
            CheckDuplicate();
            _payee.Focus();
        }
    }

    private void ShowPage(int i)
    {
        if (i >= 0 && i < _pages.Count) _preview.Source = _pages[i].Preview;
    }

    private void SuggestCategoryForPayee()
    {
        var suggestion = Session.Engine.SuggestCategory(_payee.Text.Trim());
        if (suggestion is { } id && (Equals((_category.SelectedItem as Combo)?.Value, Guid.Empty) || Equals((_category.SelectedItem as Combo)?.Value, _suggestedCategory)))
        {
            _category.SelectedItem = _category.Items.Cast<Combo>().FirstOrDefault(c => Equals(c.Value, id)) ?? _category.SelectedItem;
            _suggestedCategory = id;
            _remember.IsChecked = false; // already known
        }
    }

    private void CheckDuplicate()
    {
        _duplicate.Visibility = Visibility.Collapsed;
        if (!Session.TryParseMoney(_amount.Text, out var amt) || amt == 0 || _date.SelectedDate is not { } dt || _account.SelectedItem is not Combo { Value: Guid acc }) return;
        var dup = Session.Engine.FindLikelyDuplicate(acc, -Math.Abs(amt), DateOnly.FromDateTime(dt));
        if (dup is null) return;
        _duplicate.Text = $"⚠ This looks like it's already recorded: {dup.Payee}, {Session.Money(dup.Amount)} on {Session.Date(dup.Date)}. Adding it again would count it twice.";
        _duplicate.Visibility = Visibility.Visible;
    }

    private void Add()
    {
        if (_payee.Text.Trim().Length == 0) { FormDialog.Warn(this, "Enter the shop or payee."); return; }
        if (!Session.TryParseMoney(_amount.Text, out var amt) || amt == 0) { FormDialog.Warn(this, "Enter the total paid."); return; }
        if (_date.SelectedDate is not { } dt) { FormDialog.Warn(this, "Pick the date."); return; }
        if (_duplicate.Visibility == Visibility.Visible &&
            !FormDialog.Confirm(this, "This looks like a payment that's already recorded. Add it anyway?", "Possible duplicate"))
            return;

        var catKey = (Guid)((Combo)_category.SelectedItem).Value!;
        Guid? cat = catKey == Guid.Empty ? null : catKey;
        var payee = _payee.Text.Trim();
        Session.Data.Transactions.Add(new Transaction
        {
            AccountId = (Guid)((Combo)_account.SelectedItem).Value!,
            Date = DateOnly.FromDateTime(dt),
            Payee = payee,
            Amount = -Math.Abs(amt),
            CategoryId = cat,
            Memo = _memo.Text.Trim()
        });
        if (_remember.IsChecked == true && cat is { } cid && Session.Engine.ApplyRules(payee).CategoryId is null)
            Session.Data.Rules.Add(new ImportRule { Contains = payee, CategoryId = cid });
        Session.Save();
        DialogResult = true;
    }
}
