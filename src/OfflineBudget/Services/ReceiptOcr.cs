using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows.Media.Imaging;
using Windows.Data.Pdf;
using WinImg = Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;

namespace OfflineBudget.Services;

public sealed record OcrPage(string Text, BitmapSource Preview);

/// <summary>
/// Reads text from a receipt photo or a PDF using Windows' own built-in OCR engine
/// (Windows.Media.Ocr), which runs entirely on this PC. Nothing is uploaded anywhere.
/// </summary>
public static class ReceiptOcr
{
    public static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".heic", ".webp" };
    public const string FileFilter = "Receipts and invoices|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff;*.heic;*.webp;*.pdf|Images|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff;*.heic;*.webp|PDF|*.pdf";
    private const int MaxPdfPages = 3;

    public static async Task<List<OcrPage>> ReadAsync(string path)
    {
        var engine = OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-GB"))
                     ?? OcrEngine.TryCreateFromUserProfileLanguages()
                     ?? throw new InvalidOperationException("Windows has no text-recognition language installed. Add English in Settings → Time & language → Language.");

        var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path));
        var pages = new List<OcrPage>();

        if (Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            PdfDocument doc;
            try { doc = await PdfDocument.LoadFromFileAsync(file); }
            catch (Exception ex) { throw new InvalidOperationException("Couldn't open that PDF (it may be password-protected or damaged): " + ex.Message); }
            for (uint i = 0; i < Math.Min(doc.PageCount, MaxPdfPages); i++)
            {
                using var page = doc.GetPage(i);
                using var stream = new InMemoryRandomAccessStream();
                // Render at roughly 200 dpi (PDF units are 1/96 inch) for good recognition.
                var width = (uint)Math.Min(2600, Math.Max(1200, page.Size.Width * 2.1));
                await page.RenderToStreamAsync(stream, new PdfPageRenderOptions { DestinationWidth = width });
                pages.Add(await RecogniseAsync(engine, stream));
            }
        }
        else
        {
            using var stream = await file.OpenAsync(FileAccessMode.Read);
            pages.Add(await RecogniseAsync(engine, stream));
        }
        return pages;
    }

    private static async Task<OcrPage> RecogniseAsync(OcrEngine engine, IRandomAccessStream stream)
    {
        var decoder = await WinImg.BitmapDecoder.CreateAsync(stream);
        uint w = decoder.PixelWidth, h = decoder.PixelHeight;
        double scale = Math.Min(1.0, (double)OcrEngine.MaxImageDimension / Math.Max(w, h));
        var transform = new WinImg.BitmapTransform
        {
            ScaledWidth = (uint)(w * scale),
            ScaledHeight = (uint)(h * scale),
            InterpolationMode = WinImg.BitmapInterpolationMode.Fant
        };
        var bitmap = await decoder.GetSoftwareBitmapAsync(WinImg.BitmapPixelFormat.Bgra8, WinImg.BitmapAlphaMode.Premultiplied, transform,
            WinImg.ExifOrientationMode.RespectExifOrientation, WinImg.ColorManagementMode.DoNotColorManage);

        var result = await engine.RecognizeAsync(bitmap);
        var text = RowsFrom(result);
        var preview = await ToWpfAsync(bitmap);
        return new OcrPage(text, preview);
    }

    /// <summary>
    /// Rebuilds the receipt's rows from word positions, so "TOTAL ........ 7.65" stays on one line
    /// even when OCR reads the label and price columns separately.
    /// </summary>
    private static string RowsFrom(OcrResult result)
    {
        // Straighten a tilted photo: rotate word centres by the skew Windows detected, so a price on the
        // right lines up with its label on the left.
        double a = -(result.TextAngle ?? 0) * Math.PI / 180, sin = Math.Sin(a), cos = Math.Cos(a);
        var words = result.Lines.SelectMany(l => l.Words).Select(w =>
        {
            double cx = w.BoundingRect.X + w.BoundingRect.Width / 2, cy = w.BoundingRect.Y + w.BoundingRect.Height / 2;
            return (w.Text, X: cx * cos - cy * sin, Y: cx * sin + cy * cos, H: w.BoundingRect.Height);
        }).ToList();
        if (words.Count == 0) return "";
        double height = words.Select(w => w.H).OrderBy(x => x).ElementAt(words.Count / 2);
        var rows = new List<List<(string Text, double X, double Y, double H)>>();
        foreach (var w in words.OrderBy(w => w.Y))
        {
            var row = rows.LastOrDefault();
            if (row is not null && Math.Abs(row.Average(x => x.Y) - w.Y) < height * 0.6) row.Add(w);
            else rows.Add(new() { w });
        }
        return string.Join("\n", rows.Select(r => string.Join(" ", r.OrderBy(x => x.X).Select(x => x.Text))));
    }

    private static async Task<BitmapSource> ToWpfAsync(WinImg.SoftwareBitmap bitmap)
    {
        using var ms = new InMemoryRandomAccessStream();
        var encoder = await WinImg.BitmapEncoder.CreateAsync(WinImg.BitmapEncoder.PngEncoderId, ms);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync();
        var bytes = new byte[ms.Size];
        ms.Seek(0);
        await ms.ReadAsync(bytes.AsBuffer(), (uint)ms.Size, InputStreamOptions.None);
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = new MemoryStream(bytes);
        img.EndInit();
        img.Freeze();
        return img;
    }
}
