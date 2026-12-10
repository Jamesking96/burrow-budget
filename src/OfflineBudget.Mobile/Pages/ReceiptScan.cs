using OfflineBudget.Core.Models;
using OfflineBudget.Core.Services;
using OfflineBudget.Mobile.Platforms.Android;

namespace OfflineBudget.Mobile.Pages;

/// <summary>
/// Receipt / invoice scanner: take a photo, pick a photo, or pick a PDF; the text is read on the phone
/// and turned into a ready-to-check payment. Nothing is uploaded anywhere.
/// </summary>
public static class ReceiptScan
{
    private const string TakePhoto = "Take a photo";
    private const string PickPhoto = "Choose a photo";
    private const string PickPdf = "Choose a PDF invoice";

    public static async Task<bool> Start(INavigation nav, Guid? defaultAccount)
    {
        if (!Session.Data.Accounts.Any(a => !a.Closed)) { await Ui.Alert("No accounts", "Add an account first (More → Accounts)."); return false; }

        var how = await Ui.Choose("Scan a receipt", TakePhoto, PickPhoto, PickPdf);
        if (how is null) return false;

        ReceiptReader.ClearPreviews();
        string? path;
        try { path = await GetFile(how); }
        catch (FeatureNotSupportedException) { await Ui.Alert("No camera", "This phone has no camera app available. Choose a photo instead."); return false; }
        catch (PermissionException) { await Ui.Alert("Camera not allowed", "Allow Burrow to use the camera in your phone's settings, or choose a photo instead."); return false; }
        if (path is null) return false;

        var busy = new ContentPage
        {
            BackgroundColor = Ui.PageBg,
            Content = new VerticalStackLayout
            {
                VerticalOptions = LayoutOptions.Center, Spacing = 14,
                Children =
                {
                    new ActivityIndicator { IsRunning = true, Color = Ui.Accent, HorizontalOptions = LayoutOptions.Center },
                    Ui.L("Reading the receipt on your phone…", 15, Ui.Muted).With(l => l.HorizontalOptions = LayoutOptions.Center)
                }
            }
        };
        List<ReceiptPage> pages;
        await nav.PushModalAsync(busy, false);
        try { pages = await Task.Run(() => ReceiptReader.ReadAsync(path)); }
        catch (Exception ex)
        {
            try { File.Delete(path); } catch { }
            await nav.PopModalAsync(false);
            await Ui.Alert("Couldn't read that file", ex.Message);
            return false;
        }
        await nav.PopModalAsync(false);
        try { File.Delete(path); } catch { }

        var text = string.Join("\n", pages.Select(p => p.Text));
        var guess = ReceiptParser.Parse(text, Session.Culture, Session.Engine.KnownPayees());
        var added = await Review(nav, guess, pages, defaultAccount);
        ReceiptReader.ClearPreviews();
        return added;
    }

    private static async Task<string?> GetFile(string how)
    {
        FileResult? file = how switch
        {
            TakePhoto => await MediaPicker.Default.CapturePhotoAsync(new MediaPickerOptions { Title = "Photo of receipt" }),
            PickPhoto => await MediaPicker.Default.PickPhotoAsync(new MediaPickerOptions { Title = "Receipt photo" }),
            _ => await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "PDF invoice",
                FileTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>> { [DevicePlatform.Android] = new[] { "application/pdf" } })
            })
        };
        if (file is null) return null;

        // Copy into the app's private cache so PdfRenderer/BitmapFactory get a real file path.
        var ext = Path.GetExtension(file.FileName);
        if (string.IsNullOrEmpty(ext)) ext = how == PickPdf ? ".pdf" : ".jpg";
        var local = Path.Combine(FileSystem.CacheDirectory, "receipt-source" + ext.ToLowerInvariant());
        await using (var src = await file.OpenReadAsync())
        await using (var dst = File.Create(local))
            await src.CopyToAsync(dst);
        return local;
    }

    private static async Task<bool> Review(INavigation nav, ReceiptGuess g, List<ReceiptPage> pages, Guid? defaultAccount)
    {
        var account = defaultAccount is { } d && Session.Data.Accounts.Any(a => a.Id == d && !a.Closed)
            ? d : Session.Data.Accounts.Where(a => !a.Closed).OrderBy(a => a.Order).First().Id;
        var date = g.Date ?? DateOnly.FromDateTime(DateTime.Today);
        var payee = g.Merchant ?? "";
        var suggested = payee.Length > 0 ? Session.Engine.SuggestCategory(payee) : null;

        var f = new FormPage("Check scanned payment", "Add payment");

        if (pages.FirstOrDefault(p => File.Exists(p.PreviewPath)) is { } first)
            f.View(Ui.Card(new Image { Source = ImageSource.FromFile(first.PreviewPath), HeightRequest = 260, Aspect = Aspect.AspectFit }, new Thickness(6)));

        f.Info(g.FoundAnything
            ? "Check these details — they were read from the picture and may need correcting."
            : "No text could be read. Try a sharper, flatter, well-lit photo, or fill this in yourself.");

        f.Money("amount", $"Total paid ({Session.CurrencySymbol})", g.Total,
                g.Amounts.Count > 1 ? "Other amounts on it: " + string.Join(", ", g.Amounts.Where(a => a != g.Total).Take(6).Select(Session.Money)) : null)
         .Text("payee", "Payee", payee)
         .Picker("cat", "Category", Session.CategoryChoices(), suggested ?? Guid.Empty,
                 suggested is not null ? "Suggested from the last time you paid this shop." : null)
         .Switch("remember", "Always use this category for this shop", false)
         .Picker("account", "Paid from", Session.AccountChoices(), account)
         .Date("date", "Date", date)
         .Text("memo", "Memo (optional)", g.Vat is { } vat ? $"Scanned receipt (VAT {Session.Money(vat)})" : "Scanned receipt");

        if (g.Total is { } t && Session.Engine.FindLikelyDuplicate(account, -Math.Abs(t), date) is { } dup)
            f.Info($"⚠ This might already be recorded: {dup.Payee} {Session.Money(dup.Amount)} on {dup.Date:d MMM}.");

        if (g.RawText.Trim().Length > 0)
            f.ExtraButton("Show the text that was read", () => Ui.Alert("Text read from the receipt", g.RawText.Trim()));

        f.Validate = x =>
            x.GetText("payee").Length == 0 ? "Enter a payee." :
            !x.TryGetMoney("amount", out var a) || a == 0 ? "Enter the total." : null;
        if (!await f.ShowAsync(nav)) return false;

        var cat = f.GetValue<Guid>("cat");
        var name = f.GetText("payee");
        Session.Data.Transactions.Add(new Transaction
        {
            AccountId = f.GetValue<Guid>("account"),
            Date = f.GetDate("date"),
            Payee = name,
            Amount = -Math.Abs(f.GetMoney("amount")),
            CategoryId = cat == Guid.Empty ? null : cat,
            Memo = f.GetText("memo")
        });
        if (f.GetBool("remember") && cat != Guid.Empty && Session.Engine.ApplyRules(name).CategoryId is null)
            Session.Data.Rules.Add(new ImportRule { Contains = name, CategoryId = cat });
        return true;
    }
}
