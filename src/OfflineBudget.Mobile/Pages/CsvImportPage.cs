using System.Text;
using OfflineBudget.Core.Models;
using OfflineBudget.Core.Services;

namespace OfflineBudget.Mobile.Pages;

public sealed class ImportVm
{
    public required ImportRow Row { get; init; }
    public bool Include { get => Row.Include; set => Row.Include = value; }
    public string Payee => Row.Payee;
    public string Detail { get; set; } = "";
    public Color DetailColor { get; set; } = Ui.Muted;
    public string AmountText => Session.Money(Row.Amount);
    public Color AmountColor => Row.Amount < 0 ? Ui.Text : Ui.Positive;
}

public sealed class CsvImportPage : ContentPage
{
    private readonly Picker _account = new() { Title = "Account", BackgroundColor = Colors.White, ItemDisplayBinding = new Binding(nameof(Combo.Label)) };
    private readonly Label _status = Ui.L("Download a CSV statement from your bank's website or app, then choose it here. The file is read on this phone. Nothing connects to your bank.", 13, Ui.Muted);
    private readonly VerticalStackLayout _mapping = new() { Spacing = 4 };
    private readonly Border _mappingCard;
    private readonly Button _adjust;
    private readonly Picker _mDate = MapPicker("Date"), _mPayee = MapPicker("Description"), _mMemo = MapPicker("Memo (optional)"),
        _mAmount = MapPicker("Amount (signed)"), _mOut = MapPicker("Money out"), _mIn = MapPicker("Money in");
    private readonly Switch _mHeader = new() { IsToggled = true, OnColor = Ui.AccentSoft, ThumbColor = Ui.Accent };
    private readonly Switch _mInvert = new() { OnColor = Ui.AccentSoft, ThumbColor = Ui.Accent };
    private readonly Entry _mName = new() { Placeholder = "Name this layout, e.g. My bank", BackgroundColor = Colors.White };
    private readonly CollectionView _preview;
    private readonly Button _import;
    private List<string[]> _csv = new();
    private List<ImportVm> _rows = new();
    private int _skipped;
    private string _signature = "";

    public CsvImportPage(Guid? account)
    {
        this.Styled("Import bank CSV");
        var accounts = Session.AccountChoices().ToList();
        _account.ItemsSource = accounts;
        _account.SelectedItem = accounts.FirstOrDefault(a => Equals(a.Value, account)) ?? accounts.FirstOrDefault();
        _account.SelectedIndexChanged += (_, _) => { if (_rows.Count > 0) Remark(); };

        _import = Ui.Button("Import", () => _ = Import(), primary: true);
        _import.IsEnabled = false;

        _mapping.Children.Add(Ui.L("Match your bank's columns. Use either one signed Amount column, or separate Money out / Money in.", 13, Ui.Muted));
        foreach (var p in new[] { _mDate, _mPayee, _mMemo, _mAmount, _mOut, _mIn })
            _mapping.Children.Add(new VerticalStackLayout { Children = { Ui.L(p.Title, 12, Ui.Muted), p } });
        _mapping.Children.Add(Ui.Row(Ui.L("First row is column names", 14), _mHeader));
        _mapping.Children.Add(Ui.Row(Ui.L("Flip signs (positive = spending)", 14), _mInvert));
        _mapping.Children.Add(Ui.Button("Apply columns", ApplyMapping));
        _mapping.Children.Add(_mName);
        _mapping.Children.Add(Ui.Button("Remember this layout", SaveMapping));
        _mapping.IsVisible = true;
        _mappingCard = Ui.Card(_mapping);
        _mappingCard.IsVisible = false;
        _adjust = Ui.Button("Adjust columns", () => _mappingCard.IsVisible = !_mappingCard.IsVisible);
        _adjust.IsVisible = false;

        var header = new VerticalStackLayout
        {
            Padding = new Thickness(14, 10),
            Spacing = 8,
            Children =
            {
                new VerticalStackLayout { Children = { Ui.L("Import into", 12, Ui.Muted), _account } },
                Ui.Button("Choose CSV file…", () => _ = Choose(), primary: true),
                _status,
                _mappingCard,
                _adjust
            }
        };

        _preview = new CollectionView
        {
            SelectionMode = SelectionMode.None,
            Header = header,
            ItemTemplate = new DataTemplate(() =>
            {
                var check = new CheckBox { Color = Ui.Accent, VerticalOptions = LayoutOptions.Center };
                check.SetBinding(CheckBox.IsCheckedProperty, static (ImportVm v) => v.Include);
                check.CheckedChanged += (s, e) =>
                {
                    if ((s as BindableObject)?.BindingContext is ImportVm v && v.Include != e.Value) { v.Include = e.Value; UpdateSummary(); }
                };
                var payee = new Label { FontSize = 15, TextColor = Ui.Text, LineBreakMode = LineBreakMode.TailTruncation };
                payee.SetBinding(Label.TextProperty, static (ImportVm v) => v.Payee);
                var detail = new Label { FontSize = 12, LineBreakMode = LineBreakMode.TailTruncation };
                detail.SetBinding(Label.TextProperty, static (ImportVm v) => v.Detail);
                detail.SetBinding(Label.TextColorProperty, static (ImportVm v) => v.DetailColor);
                var amount = new Label { FontSize = 15, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center };
                amount.SetBinding(Label.TextProperty, static (ImportVm v) => v.AmountText);
                amount.SetBinding(Label.TextColorProperty, static (ImportVm v) => v.AmountColor);
                var grid = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) }, ColumnSpacing = 6, Padding = new Thickness(8, 6, 16, 6), BackgroundColor = Colors.White };
                var text = new VerticalStackLayout { Spacing = 1, Children = { payee, detail }, VerticalOptions = LayoutOptions.Center };
                grid.Add(check); grid.Add(text, 1); grid.Add(amount, 2);
                var tap = new TapGestureRecognizer();
                tap.Tapped += (s, e) => { if ((s as BindableObject)?.BindingContext is ImportVm v) _ = PickCategory(v); };
                text.GestureRecognizers.Add(tap);
                return new VerticalStackLayout { Children = { grid, new BoxView { HeightRequest = 1, Color = Ui.Line } } };
            }),
            Footer = new VerticalStackLayout { Padding = new Thickness(14, 10, 14, 30), Children = { _import } }
        };
        Content = _preview;
    }

    private static Picker MapPicker(string title) => new() { Title = title, BackgroundColor = Colors.White, ItemDisplayBinding = new Binding(nameof(Combo.Label)) };

    private Guid? AccountId => (_account.SelectedItem as Combo)?.Value as Guid?;

    private void Status(string text, bool error = false)
    {
        _status.Text = text;
        _status.TextColor = error ? Ui.Negative : Ui.Positive;
        _status.FontAttributes = FontAttributes.Bold;
    }

    private async Task Choose()
    {
        if (AccountId is null) { await Ui.Alert("No account", "Add an account first (More → Accounts)."); return; }
        var file = await Files.PickAsync("Choose a bank CSV export");
        if (file is null) return;
        try
        {
            var bytes = await Files.ReadAllBytesAsync(file);
            string text;
            try { text = new UTF8Encoding(false, true).GetString(bytes); }
            catch (DecoderFallbackException)
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                text = Encoding.GetEncoding(1252).GetString(bytes);
            }
            _csv = CsvImporter.Parse(text);
            _adjust.IsVisible = true;
            if (_csv.Count == 0) { Status("That file is empty.", true); return; }
            FillMappingPickers();
            var det = CsvImporter.Detect(_csv, Session.Data.CsvMappings);
            if (det is null)
            {
                _mappingCard.IsVisible = true;
                _rows = new();
                _preview.ItemsSource = null;
                Status("Couldn't recognise this layout. Match the columns below, then tap Apply columns.", true);
                UpdateSummary();
                return;
            }
            SetMappingPickers(det.Mapping);
            Status($"{file.FileName}: detected format {det.FormatName}");
            Load(det.Mapping);
        }
        catch (Exception ex) { Status("Couldn't read the file: " + ex.Message, true); }
    }

    private void FillMappingPickers()
    {
        var first = _csv[0];
        _signature = CsvImporter.HeaderSignature(first);
        var cols = new List<Combo> { new(-1, "(none)") };
        for (int i = 0; i < first.Length; i++)
        {
            var n = first[i].Trim();
            cols.Add(new Combo(i, $"{i + 1}: {(n.Length > 24 ? n[..24] + "…" : n)}"));
        }
        foreach (var p in new[] { _mDate, _mPayee, _mMemo, _mAmount, _mOut, _mIn })
        {
            p.ItemsSource = cols.ToList();
            p.SelectedIndex = 0;
        }
    }

    private static void Set(Picker p, int col) => p.SelectedItem = ((List<Combo>)p.ItemsSource).FirstOrDefault(c => (int)c.Value! == col) ?? ((List<Combo>)p.ItemsSource)[0];
    private static int Get(Picker p) => p.SelectedItem is Combo { Value: int i } ? i : -1;

    private void SetMappingPickers(CsvMapping m)
    {
        Set(_mDate, m.DateColumn); Set(_mPayee, m.PayeeColumn); Set(_mMemo, m.MemoColumn);
        Set(_mAmount, m.AmountColumn); Set(_mOut, m.DebitColumn); Set(_mIn, m.CreditColumn);
        _mHeader.IsToggled = m.HasHeader;
        _mInvert.IsToggled = m.InvertAmount;
        _mName.Text = m.Name;
    }

    private CsvMapping FromPickers() => new()
    {
        Name = (_mName.Text ?? "").Trim(),
        HeaderSignature = _mHeader.IsToggled ? _signature : "",
        DateColumn = Get(_mDate), PayeeColumn = Get(_mPayee), MemoColumn = Get(_mMemo),
        AmountColumn = Get(_mAmount),
        DebitColumn = Get(_mAmount) >= 0 ? -1 : Get(_mOut),
        CreditColumn = Get(_mAmount) >= 0 ? -1 : Get(_mIn),
        HasHeader = _mHeader.IsToggled,
        InvertAmount = _mInvert.IsToggled
    };

    private void ApplyMapping()
    {
        if (_csv.Count == 0) { Status("Choose a file first.", true); return; }
        var m = FromPickers();
        if (!CsvImporter.IsUsable(m)) { Status("Pick at least a Date, a Description and an Amount (or Money out/in).", true); return; }
        Status("Using your column choices.");
        Load(m);
    }

    private void SaveMapping()
    {
        var m = FromPickers();
        if (!CsvImporter.IsUsable(m)) { Status("That layout isn't complete yet.", true); return; }
        if (!m.HasHeader) { Status("Layouts can only be remembered for files with a row of column names.", true); return; }
        if (m.Name.Length == 0) m.Name = "My bank";
        Session.Data.CsvMappings.RemoveAll(x => x.HeaderSignature == m.HeaderSignature);
        Session.Data.CsvMappings.Add(m);
        Session.Save();
        Status($"Saved. Files like this will be recognised as “{m.Name}” next time.");
        _mappingCard.IsVisible = false;
        Load(m);
    }

    private void Load(CsvMapping m)
    {
        var rows = CsvImporter.Convert(_csv, m, out _skipped, Session.Culture);
        foreach (var r in rows)
        {
            var (cat, payee) = Session.Engine.ApplyRules(r.RawDescription);
            r.CategoryId = cat;
            r.Payee = payee;
        }
        _rows = rows.OrderByDescending(r => r.Date).Select(r => new ImportVm { Row = r }).ToList();
        Remark();
    }

    private void Remark()
    {
        var rows = _rows.Select(r => r.Row).ToList();
        foreach (var r in rows) { r.IsDuplicate = false; r.Include = true; }
        if (AccountId is { } acc) CsvImporter.MarkDuplicates(rows, Session.Data.Transactions.Where(t => t.AccountId == acc));
        foreach (var v in _rows) Describe(v);
        _preview.ItemsSource = null;
        _preview.ItemsSource = _rows;
        UpdateSummary();
    }

    private static void Describe(ImportVm v)
    {
        var r = v.Row;
        var cat = r.CategoryId is null ? "Tap to set category" : Session.Data.CategoryName(r.CategoryId);
        v.Detail = $"{Session.Date(r.Date)} · {(r.IsDuplicate ? "Already imported · " : "")}{cat}";
        v.DetailColor = r.IsDuplicate ? Ui.Muted : r.CategoryId is null ? Color.FromArgb("#B45309") : Ui.Muted;
    }

    private async Task PickCategory(ImportVm v)
    {
        var pick = await Ui.Pick(Navigation, v.Row.RawDescription, Session.CategoryChoices());
        if (pick is null) return;
        var id = (Guid)pick.Value!;
        v.Row.CategoryId = id == Guid.Empty ? null : id;
        // Apply the same category to other rows with the same payee that don't have one yet.
        foreach (var o in _rows.Where(o => o != v && o.Row.CategoryId is null && o.Row.RawDescription.Equals(v.Row.RawDescription, StringComparison.OrdinalIgnoreCase)))
            o.Row.CategoryId = v.Row.CategoryId;
        foreach (var o in _rows) Describe(o);
        _preview.ItemsSource = null;
        _preview.ItemsSource = _rows;
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        int include = _rows.Count(r => r.Include);
        int dupes = _rows.Count(r => r.Row.IsDuplicate);
        _import.IsEnabled = include > 0;
        _import.Text = include > 0 ? $"Import {include} transaction{(include == 1 ? "" : "s")}" : "Import";
        if (_rows.Count > 0)
            _import.Text += dupes > 0 ? $"  ({dupes} already imported, skipped)" : "";
    }

    private async Task Import()
    {
        if (AccountId is not { } acc) return;
        int n = 0;
        foreach (var r in _rows.Where(r => r.Include).Select(r => r.Row))
        {
            Session.Data.Transactions.Add(new Transaction
            {
                AccountId = acc, Date = r.Date,
                Payee = string.IsNullOrWhiteSpace(r.Payee) ? r.RawDescription : r.Payee.Trim(),
                Memo = r.Memo, Amount = r.Amount, CategoryId = r.CategoryId, ImportFingerprint = r.Fingerprint
            });
            n++;
        }
        Session.Commit();
        int uncategorised = _rows.Count(r => r.Include && r.Row.CategoryId is null);
        await Ui.Alert("Imported", $"Imported {n} transaction(s)." + (_skipped > 0 ? $" {_skipped} unreadable row(s) were skipped." : "") +
            (uncategorised > 0 ? $"\n\n{uncategorised} still need a category. On the Transactions tab, turn on “Needs category” to find them." : ""));
        await Navigation.PopAsync();
    }
}
