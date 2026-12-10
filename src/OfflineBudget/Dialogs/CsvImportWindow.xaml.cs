using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using OfflineBudget.Core.Models;
using OfflineBudget.Core.Services;

namespace OfflineBudget.Dialogs;

public sealed class ImportVm : INotifyPropertyChanged
{
    private bool _include;

    public ImportVm(ImportRow row, IReadOnlyList<Combo> options)
    {
        Row = row;
        Options = options;
        _include = row.Include;
    }

    public ImportRow Row { get; }
    public IReadOnlyList<Combo> Options { get; }

    public bool Include
    {
        get => _include;
        set { _include = value; Row.Include = value; PropertyChanged?.Invoke(this, new(nameof(Include))); IncludeChanged?.Invoke(); }
    }

    public string DateText => Session.Date(Row.Date);
    public string Payee { get => Row.Payee; set => Row.Payee = value; }
    public string Raw => Row.RawDescription;
    public string AmountText => Session.Money(Row.Amount);
    public Brush AmountBrush => Row.Amount < 0 ? Palette.Text : Palette.Positive;
    public string Status => Row.IsDuplicate ? "Already imported" : "New";

    public Guid CategoryKey
    {
        get => Row.CategoryId ?? Guid.Empty;
        set { Row.CategoryId = value == Guid.Empty ? null : value; PropertyChanged?.Invoke(this, new(nameof(CategoryKey))); }
    }

    public Action? IncludeChanged { get; set; }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class CsvImportWindow : Window
{
    private List<string[]> _csv = new();
    private List<ImportVm> _rows = new();
    private readonly List<Combo> _options;
    private string _headerSignature = "";
    private bool _loading;

    public CsvImportWindow(Guid? defaultAccount)
    {
        InitializeComponent();
        _loading = true;
        foreach (var a in Session.AccountChoices()) AccountCombo.Items.Add(a);
        AccountCombo.SelectedItem = AccountCombo.Items.Cast<Combo>().FirstOrDefault(c => Equals(c.Value, defaultAccount)) ?? AccountCombo.Items[0];
        _loading = false;

        _options = Session.CategoryChoices(includeIncome: true, includeNone: false).ToList();
        _options.Insert(0, new Combo(Guid.Empty, "— Uncategorised —"));
        DetectedText.Text = "Supported out of the box: Monzo, Starling, Barclays, Lloyds, Halifax, NatWest/RBS, Santander, HSBC. Any other bank works with the column mapping.";
        DetectedText.FontWeight = FontWeights.Normal;
    }

    private Guid AccountId => (Guid)((Combo)AccountCombo.SelectedItem).Value!;

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Bank statements (*.csv;*.txt)|*.csv;*.txt|All files|*.*", Title = "Choose a bank CSV export" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            FileBox.Text = dlg.FileName;
            _csv = CsvImporter.Parse(ReadText(dlg.FileName));
            if (_csv.Count == 0) { ShowStatus("That file is empty.", error: true); return; }
            FillMappingCombos();

            var det = CsvImporter.Detect(_csv, Session.Data.CsvMappings);
            if (det is null)
            {
                MappingExpander.IsExpanded = true;
                ShowStatus("Couldn't recognise this layout. Match the columns below, then click Apply mapping.", error: true);
                _rows = new();
                Preview.ItemsSource = null;
                UpdateSummary();
                return;
            }
            SetMappingCombos(det.Mapping);
            ShowStatus($"Detected format: {det.FormatName}");
            Load(det.Mapping);
        }
        catch (Exception ex)
        {
            ShowStatus("Couldn't read the file: " + ex.Message, error: true);
        }
    }

    /// <summary>Bank exports are usually UTF-8, but some older ones are Windows-1252 (where "£" breaks UTF-8).</summary>
    private static string ReadText(string path)
    {
        var bytes = File.ReadAllBytes(path);
        try { return new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(1252).GetString(bytes);
        }
    }

    private void ShowStatus(string text, bool error = false)
    {
        DetectedText.Text = text;
        DetectedText.FontWeight = FontWeights.SemiBold;
        DetectedText.Foreground = error ? Palette.Negative : Palette.Positive;
    }

    private void FillMappingCombos()
    {
        var first = _csv[0];
        _headerSignature = CsvImporter.HeaderSignature(first);
        var cols = new List<Combo> { new(-1, "(none)") };
        for (int i = 0; i < first.Length; i++)
        {
            var name = first[i].Trim();
            cols.Add(new Combo(i, $"{i + 1}: {(name.Length > 28 ? name[..28] + "…" : name)}"));
        }
        foreach (var cb in new[] { MapDate, MapPayee, MapMemo, MapAmount, MapDebit, MapCredit })
        {
            cb.Items.Clear();
            foreach (var c in cols) cb.Items.Add(c);
            cb.SelectedIndex = 0;
        }
    }

    private static void Select(ComboBox cb, int col) =>
        cb.SelectedItem = cb.Items.Cast<Combo>().FirstOrDefault(c => (int)c.Value! == col) ?? cb.Items[0];

    private static int Selected(ComboBox cb) => cb.SelectedItem is Combo { Value: int i } ? i : -1;

    private void SetMappingCombos(CsvMapping m)
    {
        Select(MapDate, m.DateColumn);
        Select(MapPayee, m.PayeeColumn);
        Select(MapMemo, m.MemoColumn);
        Select(MapAmount, m.AmountColumn);
        Select(MapDebit, m.DebitColumn);
        Select(MapCredit, m.CreditColumn);
        MapHasHeader.IsChecked = m.HasHeader;
        MapInvert.IsChecked = m.InvertAmount;
        MappingName.Text = m.Name;
    }

    private CsvMapping MappingFromCombos() => new()
    {
        Name = MappingName.Text.Trim(),
        HeaderSignature = MapHasHeader.IsChecked == true ? _headerSignature : "",
        DateColumn = Selected(MapDate),
        PayeeColumn = Selected(MapPayee),
        MemoColumn = Selected(MapMemo),
        AmountColumn = Selected(MapAmount),
        DebitColumn = Selected(MapAmount) >= 0 ? -1 : Selected(MapDebit),
        CreditColumn = Selected(MapAmount) >= 0 ? -1 : Selected(MapCredit),
        HasHeader = MapHasHeader.IsChecked == true,
        InvertAmount = MapInvert.IsChecked == true
    };

    private void OnApplyMapping(object sender, RoutedEventArgs e)
    {
        if (_csv.Count == 0) { ShowStatus("Choose a file first.", error: true); return; }
        var m = MappingFromCombos();
        if (!CsvImporter.IsUsable(m)) { ShowStatus("Pick at least a Date, a Description and either Amount or Money out/in.", error: true); return; }
        ShowStatus("Using your column mapping.");
        Load(m);
    }

    private void OnSaveMapping(object sender, RoutedEventArgs e)
    {
        if (_csv.Count == 0) return;
        var m = MappingFromCombos();
        if (!CsvImporter.IsUsable(m)) { ShowStatus("That mapping isn't complete yet.", error: true); return; }
        if (!m.HasHeader) { ShowStatus("Layouts can only be remembered for files that have a row of column names.", error: true); return; }
        if (m.Name.Length == 0) m.Name = "My bank";
        Session.Data.CsvMappings.RemoveAll(x => x.HeaderSignature == m.HeaderSignature);
        Session.Data.CsvMappings.Add(m);
        Session.Save();
        ShowStatus($"Saved. Files with this layout will be recognised as \"{m.Name}\" next time.");
        Load(m);
    }

    private void Load(CsvMapping m)
    {
        var rows = CsvImporter.Convert(_csv, m, out int skipped, Session.Culture);
        foreach (var r in rows)
        {
            var (cat, payee) = Session.Engine.ApplyRules(r.RawDescription);
            r.CategoryId = cat;
            r.Payee = payee;
        }
        CsvImporter.MarkDuplicates(rows, Session.Data.Transactions.Where(t => t.AccountId == AccountId));
        _rows = rows.OrderByDescending(r => r.Date).Select(r => new ImportVm(r, _options) { IncludeChanged = UpdateSummary }).ToList();
        Preview.ItemsSource = _rows;
        _skipped = skipped;
        UpdateSummary();
    }

    private int _skipped;

    private void UpdateSummary()
    {
        int include = _rows.Count(r => r.Include);
        int dupes = _rows.Count(r => r.Row.IsDuplicate);
        int uncategorised = _rows.Count(r => r.Include && r.Row.CategoryId is null);
        SummaryText.Text = $"{_rows.Count} rows · {include} to import · {dupes} already imported" +
                           (uncategorised > 0 ? $" · {uncategorised} without a category (you can categorise later)" : "") +
                           (_skipped > 0 ? $" · {_skipped} unreadable rows skipped" : "");
        ImportButton.IsEnabled = include > 0;
        ImportButton.Content = include > 0 ? $"Import {include}" : "Import";
    }

    private void OnAccountChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _rows.Count == 0) return;
        var rows = _rows.Select(r => r.Row).ToList();
        foreach (var r in rows) { r.IsDuplicate = false; r.Include = true; }
        CsvImporter.MarkDuplicates(rows, Session.Data.Transactions.Where(t => t.AccountId == AccountId));
        _rows = rows.Select(r => new ImportVm(r, _options) { IncludeChanged = UpdateSummary }).ToList();
        Preview.ItemsSource = _rows;
        UpdateSummary();
    }

    private void OnSelectNew(object sender, RoutedEventArgs e) { foreach (var r in _rows) r.Include = !r.Row.IsDuplicate; UpdateSummary(); }
    private void OnSelectNone(object sender, RoutedEventArgs e) { foreach (var r in _rows) r.Include = false; UpdateSummary(); }

    private void OnImport(object sender, RoutedEventArgs e)
    {
        Preview.CommitEdit(DataGridEditingUnit.Row, true);
        var acc = AccountId;
        int n = 0;
        foreach (var r in _rows.Where(r => r.Include).Select(r => r.Row))
        {
            Session.Data.Transactions.Add(new Transaction
            {
                AccountId = acc,
                Date = r.Date,
                Payee = string.IsNullOrWhiteSpace(r.Payee) ? r.RawDescription : r.Payee.Trim(),
                Memo = r.Memo,
                Amount = r.Amount,
                CategoryId = r.CategoryId,
                ImportFingerprint = r.Fingerprint
            });
            n++;
        }
        Session.Save();
        int uncategorised = _rows.Count(r => r.Include && r.Row.CategoryId is null);
        FormDialog.Tell(this, $"Imported {n} transaction(s)." +
            (uncategorised > 0 ? $"\n\n{uncategorised} still need a category. Tick \"Needs a category\" on the Transactions page to find them. Using \"Set category…\" there can create a rule so future imports are categorised automatically." : ""));
        DialogResult = true;
    }
}
