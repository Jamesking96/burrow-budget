using Microsoft.Maui.Controls.PlatformConfiguration.AndroidSpecific;
using AndroidPlatform = Microsoft.Maui.Controls.PlatformConfiguration.Android;
using ControlsApp = Microsoft.Maui.Controls.Application;

namespace OfflineBudget.Mobile.Pages;

/// <summary>Bottom tab bar: Budget · Transactions · Bills · Goals · More.</summary>
public sealed class MainTabs : Microsoft.Maui.Controls.TabbedPage
{
    public MainTabs()
    {
        On<AndroidPlatform>().SetToolbarPlacement(ToolbarPlacement.Bottom);
        On<AndroidPlatform>().SetIsSwipePagingEnabled(false);
        BarBackgroundColor = Colors.White;
        SelectedTabColor = Ui.Accent;
        UnselectedTabColor = Ui.Muted;

        Children.Add(Tab(new BudgetPage(), "Budget", "💷"));
        Children.Add(Tab(new TransactionsPage(), "Transactions", "🧾"));
        Children.Add(Tab(new BillsPage(), "Bills", "📅"));
        Children.Add(Tab(new GoalsPage(), "Goals", "🎯"));
        Children.Add(Tab(new MorePage(), "More", "☰"));
    }

    private static NavigationPage Tab(Page root, string title, string glyph) => new(root)
    {
        Title = title,
        IconImageSource = new FontImageSource { Glyph = glyph, Size = 20, Color = Ui.Text },
        BarBackgroundColor = Ui.Accent,
        BarTextColor = Colors.White
    };

    public void ShowTransactions(bool uncategorisedOnly = false, Guid? account = null)
    {
        var nav = (NavigationPage)Children[1];
        CurrentPage = nav;
        if (nav.RootPage is TransactionsPage tp) tp.ApplyFilter(uncategorisedOnly, account);
    }

    public void ShowTab(int index) => CurrentPage = Children[index];

    public static MainTabs? Current => ControlsApp.Current?.Windows.FirstOrDefault()?.Page as MainTabs;
}

/// <summary>Base for tab pages that refresh when shown or when data changes elsewhere.</summary>
public abstract class RefreshingPage : ContentPage
{
    private bool _dirty = true;

    protected RefreshingPage(string title)
    {
        this.Styled(title);
        Session.Changed += () => { _dirty = true; if (IsVisibleNow) RefreshNow(); };
    }

    private bool IsVisibleNow { get; set; }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        IsVisibleNow = true;
        if (_dirty) RefreshNow();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        IsVisibleNow = false;
    }

    protected void RefreshNow()
    {
        _dirty = false;
        if (!Session.IsOpen) return;
        try { Refresh(); }
        catch (Exception ex) { _ = Ui.Alert("Something went wrong", ex.Message); }
    }

    protected abstract void Refresh();
}
