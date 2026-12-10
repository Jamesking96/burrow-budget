using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OfflineBudget.Dialogs;

/// <summary>
/// Small programmatic form window used for every add/edit dialog.
/// Usage: var f = new FormDialog("Add account"); f.Text("name", "Name"); if (f.ShowFor(owner)) { var n = f.GetText("name"); }
/// </summary>
public sealed class FormDialog : Window
{
    private readonly StackPanel _fields = new();
    private readonly TextBlock _error = new() { Foreground = (System.Windows.Media.Brush)Application.Current.Resources["Danger"], TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
    private readonly Dictionary<string, FrameworkElement> _controls = new();
    private FrameworkElement? _first;

    /// <summary>Return an error message to keep the dialog open, or null to accept.</summary>
    public Func<FormDialog, string?>? Validate { get; set; }

    public FormDialog(string title, string okText = "Save")
    {
        Title = title;
        Width = 420;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = (System.Windows.Media.Brush)Application.Current.Resources["PageBg"];

        var ok = new Button { Content = okText, IsDefault = true, Style = (Style)Application.Current.Resources["Primary"], Padding = new Thickness(18, 6, 18, 6) };
        ok.Click += (_, _) => Accept();
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var root = new StackPanel { Margin = new Thickness(22, 14, 22, 18) };
        root.Children.Add(_fields);
        root.Children.Add(_error);
        root.Children.Add(buttons);
        Content = root;

        Loaded += (_, _) => { _first?.Focus(); if (_first is TextBox tb) tb.SelectAll(); };
    }

    public bool ShowFor(Window? owner)
    {
        Owner = owner ?? global::OfflineBudget.MainWindow.Current;
        return ShowDialog() == true;
    }

    private void Accept()
    {
        var err = Validate?.Invoke(this);
        if (err is not null)
        {
            _error.Text = err;
            _error.Visibility = Visibility.Visible;
            return;
        }
        DialogResult = true;
    }

    private void AddRow(string key, string label, FrameworkElement control, string? hint = null)
    {
        _fields.Children.Add(new TextBlock { Text = label, Style = (Style)Application.Current.Resources["FieldLabel"] });
        _fields.Children.Add(control);
        if (hint is not null)
            _fields.Children.Add(new TextBlock { Text = hint, Style = (Style)Application.Current.Resources["Muted"], FontSize = 11, Margin = new Thickness(0, 3, 0, 0) });
        _controls[key] = control;
        _first ??= control;
    }

    // ------------------------------------------------------------------ builders

    public FormDialog Info(string text)
    {
        _fields.Children.Add(new TextBlock { Text = text, Style = (Style)Application.Current.Resources["Muted"], Margin = new Thickness(0, 4, 0, 4) });
        return this;
    }

    public FormDialog Text(string key, string label, string? initial = "", string? hint = null)
    {
        AddRow(key, label, new TextBox { Text = initial ?? "" }, hint);
        return this;
    }

    public FormDialog Money(string key, string label, decimal? initial = null, string? hint = null)
    {
        var tb = new TextBox { Text = initial is null ? "" : initial.Value.ToString("0.00"), Width = 160, HorizontalAlignment = HorizontalAlignment.Left };
        AddRow(key, label, tb, hint);
        return this;
    }

    public FormDialog Combo(string key, string label, IEnumerable<Combo> items, object? selectedValue = null, string? hint = null)
    {
        var cb = new ComboBox { IsEditable = false };
        foreach (var i in items) cb.Items.Add(i);
        cb.SelectedItem = cb.Items.Cast<Combo>().FirstOrDefault(i => Equals(i.Value, selectedValue)) ?? (cb.Items.Count > 0 ? cb.Items[0] : null);
        AddRow(key, label, cb, hint);
        return this;
    }

    public FormDialog Date(string key, string label, DateOnly? initial, string? hint = null)
    {
        var dp = new DatePicker { SelectedDate = initial?.ToDateTime(TimeOnly.MinValue), Width = 160, HorizontalAlignment = HorizontalAlignment.Left };
        AddRow(key, label, dp, hint);
        return this;
    }

    public FormDialog Check(string key, string label, bool initial)
    {
        var cb = new CheckBox { Content = label, IsChecked = initial, Margin = new Thickness(0, 10, 0, 0) };
        _fields.Children.Add(cb);
        _controls[key] = cb;
        return this;
    }

    public FormDialog Password(string key, string label)
    {
        AddRow(key, label, new PasswordBox());
        return this;
    }

    // ------------------------------------------------------------------ getters

    public string GetText(string key) => ((TextBox)_controls[key]).Text.Trim();

    public string GetPassword(string key) => ((PasswordBox)_controls[key]).Password;

    public bool TryGetMoney(string key, out decimal value) => Session.TryParseMoney(((TextBox)_controls[key]).Text, out value);

    public decimal GetMoney(string key) => TryGetMoney(key, out var v) ? v : 0m;

    public object? GetValue(string key) => (((ComboBox)_controls[key]).SelectedItem as Combo)?.Value;

    public T GetValue<T>(string key) => (T)GetValue(key)!;

    public DateOnly? GetDate(string key) =>
        ((DatePicker)_controls[key]).SelectedDate is { } dt ? DateOnly.FromDateTime(dt) : null;

    public bool GetBool(string key) => ((CheckBox)_controls[key]).IsChecked == true;

    public static bool Confirm(Window? owner, string message, string title = "Are you sure?") =>
        Show(owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    public static void Tell(Window? owner, string message, string title = "Burrow") =>
        Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Information);

    /// <summary>Shows a long, scrollable block of text (e.g. help).</summary>
    public static void ShowText(Window? owner, string title, string text)
    {
        var w = new Window
        {
            Title = title,
            Width = 680,
            Height = 640,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner ?? global::OfflineBudget.MainWindow.Current,
            ShowInTaskbar = false,
            Background = (System.Windows.Media.Brush)Application.Current.Resources["PageBg"]
        };
        var ok = new Button { Content = "Close", IsCancel = true, IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(18, 6, 18, 6) };
        ok.Click += (_, _) => w.Close();
        var dock = new DockPanel { Margin = new Thickness(22, 16, 22, 16) };
        DockPanel.SetDock(ok, Dock.Bottom);
        dock.Children.Add(ok);
        dock.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBox
            {
                Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0),
                Background = System.Windows.Media.Brushes.Transparent, FontSize = 13.5, FontFamily = new System.Windows.Media.FontFamily("Segoe UI")
            }
        });
        w.Content = dock;
        w.ShowDialog();
    }

    public static void Warn(Window? owner, string message, string title = "Burrow") =>
        Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);

    private static MessageBoxResult Show(Window? owner, string message, string title, MessageBoxButton buttons, MessageBoxImage image)
    {
        owner ??= global::OfflineBudget.MainWindow.Current;
        return owner is null
            ? MessageBox.Show(message, title, buttons, image)
            : MessageBox.Show(owner, message, title, buttons, image);
    }
}
