namespace OfflineBudget.Mobile.Pages;

/// <summary>
/// Programmatic add/edit form used throughout the app.
/// var f = new FormPage("Add account").Text("name", "Name"); if (await f.ShowAsync(Navigation)) { ... f.GetText("name") ... }
/// </summary>
public sealed class FormPage : ContentPage
{
    private readonly VerticalStackLayout _fields = new() { Spacing = 2 };
    private readonly Label _error = Ui.L("", 14, Ui.Negative);
    private readonly Dictionary<string, View> _controls = new();
    private readonly TaskCompletionSource<bool> _result = new();
    private readonly VerticalStackLayout _extraButtons = new() { Spacing = 6 };
    private bool _accepted;

    public Func<FormPage, string?>? Validate { get; set; }

    public FormPage(string title, string okText = "Save")
    {
        this.Styled(title);
        _error.IsVisible = false;
        ToolbarItems.Add(Ui.Tool(okText, Accept));
        var save = Ui.Button(okText, Accept, primary: true);
        save.Margin = new Thickness(0, 18, 0, 0);
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(18, 10, 18, 30),
                Children = { _fields, _error, save, _extraButtons }
            }
        };
    }

    public async Task<bool> ShowAsync(INavigation nav)
    {
        await nav.PushAsync(this);
        return await _result.Task;
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        if (!_accepted) _result.TrySetResult(false);
    }

    private async void Accept()
    {
        var err = Validate?.Invoke(this);
        if (err is not null)
        {
            _error.Text = err;
            _error.IsVisible = true;
            return;
        }
        _accepted = true;
        _result.TrySetResult(true);
        await Navigation.PopAsync();
    }

    private void AddRow(string key, string label, View control, string? hint = null)
    {
        _fields.Add(Ui.L(label, 13, Ui.Muted).With(l => l.Margin = new Thickness(2, 12, 0, 2)));
        _fields.Add(control);
        if (hint is not null) _fields.Add(Ui.L(hint, 12, Ui.Muted).With(l => l.Margin = new Thickness(2, 2, 0, 0)));
        _controls[key] = control;
    }

    // ------------------------------------------------------------------ builders

    /// <summary>Any custom view (e.g. a receipt preview) placed in the form.</summary>
    public FormPage View(View view)
    {
        _fields.Add(view);
        return this;
    }

    public FormPage Info(string text)
    {
        _fields.Add(Ui.Card(Ui.L(text, 13, Ui.Text), bg: Ui.NeutralBg).With(c => c.Margin = new Thickness(0, 8, 0, 4)));
        return this;
    }

    public FormPage Text(string key, string label, string? initial = "", string? hint = null, Keyboard? keyboard = null)
    {
        AddRow(key, label, new Entry { Text = initial ?? "", Keyboard = keyboard ?? Keyboard.Text, BackgroundColor = Colors.White }, hint);
        return this;
    }

    public FormPage Money(string key, string label, decimal? initial = null, string? hint = null)
    {
        AddRow(key, label, new Entry
        {
            Text = initial is null ? "" : initial.Value.ToString("0.00"),
            Keyboard = Keyboard.Numeric,
            Placeholder = "0.00",
            BackgroundColor = Colors.White
        }, hint);
        return this;
    }

    /// <summary>Signed money entry (keyboard allows a minus sign).</summary>
    public FormPage SignedMoney(string key, string label, decimal? initial = null, string? hint = null)
    {
        AddRow(key, label, new Entry
        {
            Text = initial is null ? "" : initial.Value.ToString("0.00"),
            Keyboard = Keyboard.Telephone, // has "-" on most Android keyboards
            Placeholder = "0.00",
            BackgroundColor = Colors.White
        }, hint);
        return this;
    }

    public FormPage Password(string key, string label)
    {
        AddRow(key, label, new Entry { IsPassword = true, BackgroundColor = Colors.White });
        return this;
    }

    public FormPage Picker(string key, string label, IEnumerable<Combo> items, object? selected = null, string? hint = null)
    {
        var list = items.ToList();
        var p = new Picker { ItemsSource = list, ItemDisplayBinding = new Binding(nameof(Combo.Label)), BackgroundColor = Colors.White, Title = label };
        p.SelectedItem = list.FirstOrDefault(c => Equals(c.Value, selected)) ?? (list.Count > 0 ? list[0] : null);
        AddRow(key, label, p, hint);
        return this;
    }

    public FormPage Date(string key, string label, DateOnly? initial, string? hint = null)
    {
        var dp = new DatePicker { Format = "d MMM yyyy", BackgroundColor = Colors.White };
        dp.Date = (initial ?? DateOnly.FromDateTime(DateTime.Today)).ToDateTime(TimeOnly.MinValue);
        AddRow(key, label, dp, hint);
        return this;
    }

    public FormPage Switch(string key, string label, bool initial)
    {
        var sw = new Switch { IsToggled = initial, OnColor = Ui.AccentSoft, ThumbColor = Ui.Accent, VerticalOptions = LayoutOptions.Center };
        var row = Ui.Row(Ui.L(label, 15).With(l => l.VerticalOptions = LayoutOptions.Center), sw);
        row.Margin = new Thickness(0, 12, 0, 0);
        _fields.Add(row);
        _controls[key] = sw;
        return this;
    }

    /// <summary>Adds an extra button under Save (e.g. Delete). The action runs after the page closes.</summary>
    public FormPage ExtraButton(string text, Func<Task> action, bool destructive = false)
    {
        var b = Ui.Button(text, async () =>
        {
            _accepted = true;
            _result.TrySetResult(false);
            await Navigation.PopAsync();
            await action();
        });
        if (destructive) b.TextColor = Ui.Negative;
        _extraButtons.Add(b);
        return this;
    }

    // ------------------------------------------------------------------ getters

    public string GetText(string key) => (((Entry)_controls[key]).Text ?? "").Trim();
    public string GetPassword(string key) => ((Entry)_controls[key]).Text ?? "";
    public bool TryGetMoney(string key, out decimal v) => Session.TryParseMoney(((Entry)_controls[key]).Text, out v);
    public decimal GetMoney(string key) => TryGetMoney(key, out var v) ? v : 0m;
    public object? GetValue(string key) => (((Picker)_controls[key]).SelectedItem as Combo)?.Value;
    public T GetValue<T>(string key) => (T)GetValue(key)!;
    public bool GetBool(string key) => ((Switch)_controls[key]).IsToggled;

    public DateOnly GetDate(string key)
    {
        object? o = ((DatePicker)_controls[key]).Date; // DateTime or DateTime? depending on MAUI version
        return o is DateTime dt ? DateOnly.FromDateTime(dt) : DateOnly.FromDateTime(DateTime.Today);
    }
}

public static class ViewExtensions
{
    /// <summary>Tiny helper for configuring a view inline.</summary>
    public static T With<T>(this T view, Action<T> configure)
    {
        configure(view);
        return view;
    }
}

/// <summary>Full-screen searchable list for picking from many options (e.g. categories).</summary>
public sealed class PickerPage : ContentPage
{
    private readonly TaskCompletionSource<Combo?> _tcs = new();
    private bool _done;

    private PickerPage(string title, List<Combo> options)
    {
        this.Styled(title);
        var list = new CollectionView
        {
            ItemsSource = options,
            SelectionMode = SelectionMode.Single,
            ItemTemplate = new DataTemplate(() =>
            {
                var l = new Label { FontSize = 16, TextColor = Ui.Text, Padding = new Thickness(18, 14) };
                l.SetBinding(Label.TextProperty, static (Combo c) => c.Label);
                return new VerticalStackLayout { Children = { l, new BoxView { HeightRequest = 1, Color = Ui.Line } } };
            })
        };
        list.SelectionChanged += async (_, e) =>
        {
            if (e.CurrentSelection.FirstOrDefault() is not Combo c) return;
            _done = true;
            _tcs.TrySetResult(c);
            await Navigation.PopAsync();
        };
        var search = new SearchBar { Placeholder = "Search", BackgroundColor = Colors.White };
        search.TextChanged += (_, e) =>
        {
            var q = e.NewTextValue ?? "";
            list.ItemsSource = q.Length == 0 ? options : options.Where(o => o.Label.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        };
        var grid = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) } };
        grid.Add(search);
        grid.Add(list, 0, 1);
        Content = grid;
    }

    public static async Task<Combo?> ShowAsync(INavigation nav, string title, List<Combo> options)
    {
        var p = new PickerPage(title, options);
        await nav.PushAsync(p);
        return await p._tcs.Task;
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        if (!_done) _tcs.TrySetResult(null);
    }
}
