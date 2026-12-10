using OfflineBudget.Mobile.Pages;
using Microsoft.Maui.Controls.Shapes;

namespace OfflineBudget.Mobile;

/// <summary>Colours and small view builders shared by every page (UI is built in C#, no XAML).</summary>
public static class Ui
{
    public static readonly Color Accent = Color.FromArgb("#0F766E");
    public static readonly Color AccentDark = Color.FromArgb("#115E59");
    public static readonly Color AccentSoft = Color.FromArgb("#CCFBF1");
    public static readonly Color PageBg = Color.FromArgb("#F5F6F8");
    public static readonly Color CardBg = Colors.White;
    public static readonly Color Line = Color.FromArgb("#E2E5EA");
    public static readonly Color Text = Color.FromArgb("#1F2937");
    public static readonly Color Muted = Color.FromArgb("#6B7280");
    public static readonly Color Positive = Color.FromArgb("#0E8A5F");
    public static readonly Color Negative = Color.FromArgb("#C62828");
    public static readonly Color PositiveBg = Color.FromArgb("#DCF5EA");
    public static readonly Color NegativeBg = Color.FromArgb("#FDE2E2");
    public static readonly Color NeutralBg = Color.FromArgb("#EEF0F3");
    public static readonly Color WarningBg = Color.FromArgb("#FFF4D6");
    public static readonly Color WarningLine = Color.FromArgb("#F2C94C");
    public static readonly Color GroupBg = Color.FromArgb("#EEF2F6");

    public static Color ForAmount(decimal v) => v < 0 ? Negative : v > 0 ? Positive : Muted;
    public static Color BgForAmount(decimal v) => v < 0 ? NegativeBg : v > 0 ? PositiveBg : NeutralBg;

    public static Label L(string text, double size = 15, Color? color = null, bool bold = false) => new()
    {
        Text = text,
        FontSize = size,
        TextColor = color ?? Text,
        FontAttributes = bold ? FontAttributes.Bold : FontAttributes.None,
        LineBreakMode = LineBreakMode.WordWrap
    };

    public static Label Title(string text) => L(text, 20, Text, bold: true);
    public static Label Section(string text) => new() { Text = text.ToUpperInvariant(), FontSize = 12, TextColor = Muted, FontAttributes = FontAttributes.Bold, Margin = new Thickness(4, 14, 0, 6) };

    public static Border Card(View content, Thickness? padding = null, Color? bg = null) => new()
    {
        Content = content,
        Padding = padding ?? new Thickness(16, 12),
        BackgroundColor = bg ?? CardBg,
        Stroke = Line,
        StrokeThickness = 1,
        StrokeShape = new RoundRectangle { CornerRadius = 12 }
    };

    public static Border Banner(string text, string? action = null, Action? onAction = null)
    {
        var grid = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, ColumnSpacing = 10 };
        grid.Add(L(text, 13));
        if (action is not null && onAction is not null)
        {
            var b = SmallButton(action, onAction);
            b.VerticalOptions = LayoutOptions.Center;
            grid.Add(b, 1);
        }
        return new Border
        {
            Content = grid,
            Padding = new Thickness(12, 10),
            BackgroundColor = WarningBg,
            Stroke = WarningLine,
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 10 }
        };
    }

    public static Border Pill(string text, Color fg, Color bg) => new()
    {
        Content = new Label { Text = text, TextColor = fg, FontAttributes = FontAttributes.Bold, FontSize = 14 },
        BackgroundColor = bg,
        Padding = new Thickness(10, 3),
        StrokeThickness = 0,
        StrokeShape = new RoundRectangle { CornerRadius = 12 },
        HorizontalOptions = LayoutOptions.End,
        VerticalOptions = LayoutOptions.Center
    };

    public static Button Button(string text, Action onClick, bool primary = false)
    {
        var b = new Button
        {
            Text = text,
            BackgroundColor = primary ? Accent : Colors.White,
            TextColor = primary ? Colors.White : Text,
            BorderColor = primary ? Accent : Line,
            BorderWidth = 1,
            CornerRadius = 10,
            FontAttributes = primary ? FontAttributes.Bold : FontAttributes.None,
            Padding = new Thickness(16, 10),
            Margin = new Thickness(0, 4)
        };
        b.Clicked += (_, _) => onClick();
        return b;
    }

    public static Button SmallButton(string text, Action onClick)
    {
        var b = Button(text, onClick);
        b.Padding = new Thickness(12, 4);
        b.FontSize = 13;
        b.MinimumHeightRequest = 36;
        b.Margin = 0;
        return b;
    }

    /// <summary>Card with a muted label above a big number.</summary>
    public static (Border Card, Label Value, Label Hint) StatCard(string label)
    {
        var value = L("", 22, Text, bold: true);
        var hint = L("", 12, Muted);
        var card = Card(new VerticalStackLayout { Spacing = 2, Children = { L(label, 12, Muted), value, hint } });
        return (card, value, hint);
    }

    /// <summary>A labelled stack row used in lists and forms.</summary>
    public static Grid Row(View left, View right)
    {
        var g = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, ColumnSpacing = 10 };
        g.Add(left);
        g.Add(right, 1);
        return g;
    }

    public static Page? CurrentPage
    {
        get
        {
            var root = Application.Current?.Windows.FirstOrDefault()?.Page;
            while (true)
            {
                switch (root)
                {
                    case TabbedPage tp: root = tp.CurrentPage; continue;
                    case NavigationPage np when np.CurrentPage is not null:
                        if (np.Navigation.ModalStack.Count > 0) return np.Navigation.ModalStack[^1];
                        return np.CurrentPage;
                    default: return root;
                }
            }
        }
    }

    public static Task Alert(string title, string message) =>
        CurrentPage?.DisplayAlertAsync(title, message, "OK") ?? Task.CompletedTask;

    public static Task<bool> Confirm(string title, string message, string yes = "Yes", string no = "Cancel") =>
        CurrentPage?.DisplayAlertAsync(title, message, yes, no) ?? Task.FromResult(false);

    /// <summary>Shows an action sheet and returns the chosen option's text (or null).</summary>
    public static async Task<string?> Choose(string title, params string[] options)
    {
        var page = CurrentPage;
        if (page is null) return null;
        var r = await page.DisplayActionSheetAsync(title, "Cancel", null, options);
        return r == "Cancel" ? null : r;
    }

    /// <summary>Lets the user pick one of many options (searchable list page).</summary>
    public static Task<Combo?> Pick(INavigation nav, string title, IEnumerable<Combo> options) =>
        PickerPage.ShowAsync(nav, title, options.ToList());

    /// <summary>Prompts for a money amount.</summary>
    public static async Task<decimal?> AskMoney(string title, string message, decimal? initial = null)
    {
        var page = CurrentPage;
        if (page is null) return null;
        var text = await page.DisplayPromptAsync(title, message, "OK", "Cancel", "0.00", 12, Keyboard.Numeric,
            initial is null ? "" : initial.Value.ToString("0.00"));
        if (text is null) return null;
        if (!Session.TryParseMoney(text, out var v)) { await Alert("Not a valid amount", text); return null; }
        return v;
    }

    public static async Task<string?> AskText(string title, string message, string initial = "")
    {
        var page = CurrentPage;
        if (page is null) return null;
        var t = await page.DisplayPromptAsync(title, message, "OK", "Cancel", null, 60, Keyboard.Text, initial);
        return string.IsNullOrWhiteSpace(t) ? null : t.Trim();
    }

    public static ToolbarItem Tool(string text, Action onClick, ToolbarItemOrder order = ToolbarItemOrder.Primary)
    {
        var t = new ToolbarItem { Text = text, Order = order };
        t.Clicked += (_, _) => onClick();
        return t;
    }

    public static ContentPage Styled(this ContentPage page, string title)
    {
        page.Title = title;
        page.BackgroundColor = PageBg;
        return page;
    }
}
