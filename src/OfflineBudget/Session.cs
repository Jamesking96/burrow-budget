using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using OfflineBudget.Core.Models;
using OfflineBudget.Core.Services;

namespace OfflineBudget;

/// <summary>The unlocked budget for the running app. Cleared when the app locks.</summary>
public static class Session
{
    public static EncryptedStore? Store { get; private set; }
    public static BudgetData Data { get; private set; } = new();
    public static BudgetEngine Engine { get; private set; } = new(new BudgetData());

    public static CultureInfo Culture
    {
        get
        {
            try { return CultureInfo.GetCultureInfo(Data.Settings.Culture); }
            catch { return CultureInfo.GetCultureInfo("en-GB"); }
        }
    }

    public static void Start(EncryptedStore store, BudgetData data)
    {
        Store = store;
        Data = data;
        Engine = new BudgetEngine(data);
    }

    public static void End()
    {
        Store?.Dispose();
        Store = null;
        Data = new BudgetData();
        Engine = new BudgetEngine(Data);
    }

    /// <summary>Encrypts and writes everything to disk. Called after every change.</summary>
    public static void Save()
    {
        if (Store is null) return;
        try { Store.Save(Data); }
        catch (Exception ex)
        {
            MessageBox.Show("Couldn't save your budget:\n\n" + ex.Message, "Burrow", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    public static void ShowUnlock()
    {
        var w = new UnlockWindow();
        w.Show();
    }

    // ------------------------------------------------------------------ formatting helpers

    public static string Money(decimal v) => v.ToString("C2", Culture);

    public static string Date(DateOnly d) => d.ToString("dd/MM/yyyy", Culture);

    public static bool TryParseMoney(string? text, out decimal value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return true; // blank = 0
        return CsvImporter.TryParseAmount(text, out value);
    }

    public static string DaysAway(int days) => days switch
    {
        < -1 => $"{-days} days overdue",
        -1 => "1 day overdue",
        0 => "today",
        1 => "tomorrow",
        _ => $"in {days} days"
    };

    public static IEnumerable<Combo> CategoryChoices(bool includeIncome = true, bool includeNone = true)
    {
        if (includeNone) yield return new Combo(null, "— Uncategorised —");
        if (includeIncome) yield return new Combo(SystemIds.Income, "Income (Ready to Assign)");
        foreach (var g in Data.Groups.OrderBy(g => g.Order))
            foreach (var c in Data.Categories.Where(c => c.GroupId == g.Id && !c.Hidden).OrderBy(c => c.Order))
                yield return new Combo(c.Id, $"{g.Name}: {c.Name}");
    }

    public static IEnumerable<Combo> AccountChoices(bool includeClosed = false) =>
        Data.Accounts.Where(a => includeClosed || !a.Closed).OrderBy(a => a.Order).Select(a => new Combo(a.Id, a.Name));

    public static string AccountTypeLabel(AccountType t) => t switch
    {
        AccountType.Current => "Current account",
        AccountType.Savings => "Savings",
        AccountType.CreditCard => "Credit card",
        AccountType.Cash => "Cash",
        _ => t.ToString()
    };

    public static string FrequencyLabel(Frequency f) => f switch
    {
        Frequency.FourWeekly => "Every 4 weeks",
        _ => f.ToString()
    };
}

/// <summary>A value + label pair for combo boxes.</summary>
public sealed record Combo(object? Value, string Label)
{
    public override string ToString() => Label;
}

public static class Palette
{
    public static readonly Brush Positive = Freeze(Color.FromRgb(0x0E, 0x8A, 0x5F));
    public static readonly Brush Negative = Freeze(Color.FromRgb(0xC6, 0x28, 0x28));
    public static readonly Brush Neutral = Freeze(Color.FromRgb(0x6B, 0x72, 0x80));
    public static readonly Brush Text = Freeze(Color.FromRgb(0x1F, 0x29, 0x37));
    public static readonly Brush PositiveBg = Freeze(Color.FromRgb(0xDC, 0xF5, 0xEA));
    public static readonly Brush NegativeBg = Freeze(Color.FromRgb(0xFD, 0xE2, 0xE2));
    public static readonly Brush NeutralBg = Freeze(Color.FromRgb(0xEE, 0xF0, 0xF3));
    public static readonly Brush WarningBg = Freeze(Color.FromRgb(0xFF, 0xF4, 0xD6));

    public static Brush ForAmount(decimal v) => v < 0 ? Negative : v > 0 ? Positive : Neutral;
    public static Brush BgForAmount(decimal v) => v < 0 ? NegativeBg : v > 0 ? PositiveBg : NeutralBg;

    private static Brush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
}

/// <summary>Remembers which budget file was used last (only the path, never any budget data).</summary>
public static class AppPaths
{
    private static string ConfigDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OfflineBudget");
    private static string LastFile => Path.Combine(ConfigDir, "last-file.txt");

    /// <summary>LocalAppData is not synced by OneDrive, unlike Documents/Desktop.</summary>
    public static string DefaultBudgetPath => Path.Combine(ConfigDir, "budget.obudget");

    public static string LastUsedPath
    {
        get
        {
            try { if (File.Exists(LastFile)) { var p = File.ReadAllText(LastFile).Trim(); if (p.Length > 0) return p; } }
            catch { }
            return DefaultBudgetPath;
        }
        set
        {
            try { Directory.CreateDirectory(ConfigDir); File.WriteAllText(LastFile, value); } catch { }
        }
    }

    /// <summary>Returns a warning if the path looks like it is inside a cloud-synced folder.</summary>
    public static string? CloudSyncWarning(string path)
    {
        var p = path.Replace('/', '\\').ToLowerInvariant();
        string[] markers = { "\\onedrive", "\\dropbox", "\\google drive", "\\googledrive", "\\icloud", "\\box\\", "\\mega\\", "\\pcloud" };
        if (markers.Any(m => p.Contains(m)))
            return "This folder looks like it is synced to a cloud service. The file is encrypted, but if you want nothing to leave this PC, pick a local folder instead.";
        foreach (var env in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
        {
            var od = Environment.GetEnvironmentVariable(env);
            if (!string.IsNullOrEmpty(od) && p.StartsWith(od.ToLowerInvariant()))
                return "This folder is inside OneDrive. The file is encrypted, but if you want nothing to leave this PC, pick a local folder instead.";
        }
        return null;
    }
}

/// <summary>Implemented by every page so the main window can refresh it when shown.</summary>
public interface IPage
{
    void Refresh();
}
