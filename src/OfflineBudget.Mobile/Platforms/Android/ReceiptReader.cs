using Android.Graphics;
using Android.Graphics.Pdf;
using Android.OS;
using Xamarin.Google.MLKit.Vision.Common;
using Xamarin.Google.MLKit.Vision.Text;
using Xamarin.Google.MLKit.Vision.Text.Latin;
using AMedia = Android.Media;
using GmsTask = Android.Gms.Tasks.Task;

namespace OfflineBudget.Mobile.Platforms.Android;

/// <summary>A page that was read: the text found and a preview image saved in the app's private cache.</summary>
public sealed record ReceiptPage(string Text, string PreviewPath);

/// <summary>
/// Reads text from a receipt photo or PDF invoice ON THE PHONE.
/// Uses Google ML Kit's *bundled* Latin text model, which ships inside the app: no download, no Google
/// Play Services model, no network (the offline edition has no INTERNET permission, so it couldn't anyway).
/// PDFs are drawn with Android's own PdfRenderer and then read the same way.
/// </summary>
public static class ReceiptReader
{
    private const int MaxPdfPages = 3;
    private const int MaxImageSide = 2400;

    public static async Task<List<ReceiptPage>> ReadAsync(string path)
    {
        var bitmaps = path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? RenderPdf(path) : new List<Bitmap> { LoadImage(path) };
        var pages = new List<ReceiptPage>();
        using var recognizer = TextRecognition.GetClient(TextRecognizerOptions.DefaultOptions);
        foreach (var bmp in bitmaps)
        {
            try
            {
                var result = (Text?)await AwaitGms(recognizer.Process(InputImage.FromBitmap(bmp, 0)));
                pages.Add(new ReceiptPage(result is null ? "" : RowsFrom(result), SavePreview(bmp)));
            }
            finally { bmp.Recycle(); bmp.Dispose(); }
        }
        return pages;
    }

    /// <summary>Remove previews and copies from earlier scans (they live in the app's private cache only).</summary>
    public static void ClearPreviews()
    {
        try
        {
            foreach (var f in Directory.GetFiles(FileSystem.CacheDirectory, "receipt-*")) File.Delete(f);
        }
        catch { }
    }

    // ------------------------------------------------------------------ text layout

    /// <summary>
    /// ML Kit returns blocks of lines; receipts put the price far to the right of the item, so it often
    /// splits them. Rebuild visual rows by vertical position so "Milk ... 1.65" reads as one line.
    /// </summary>
    private static string RowsFrom(Text result)
    {
        var lines = result.TextBlocks
            .SelectMany(b => b.Lines)
            .Where(l => l.BoundingBox is not null && !string.IsNullOrWhiteSpace(l.Text))
            .Select(l => (Text: l.Text, Box: l.BoundingBox!))
            .ToList();
        if (lines.Count == 0) return result.GetText();

        var heights = lines.Select(l => (double)l.Box.Height()).OrderBy(h => h).ToList();
        var tolerance = Math.Max(4, heights[heights.Count / 2] * 0.6);

        var rows = new List<List<(string Text, global::Android.Graphics.Rect Box)>>();
        foreach (var l in lines.OrderBy(l => l.Box.CenterY()))
        {
            var row = rows.LastOrDefault();
            if (row is not null && Math.Abs(row.Average(r => (double)r.Box.CenterY()) - l.Box.CenterY()) <= tolerance) row.Add(l);
            else rows.Add(new() { l });
        }
        return string.Join("\n", rows.Select(r => string.Join(" ", r.OrderBy(x => x.Box.Left).Select(x => x.Text))));
    }

    // ------------------------------------------------------------------ images

    private static Bitmap LoadImage(string path)
    {
        var bounds = new BitmapFactory.Options { InJustDecodeBounds = true };
        BitmapFactory.DecodeFile(path, bounds);
        int sample = 1;
        while (Math.Max(bounds.OutWidth, bounds.OutHeight) / (sample * 2) >= MaxImageSide) sample *= 2;
        var bmp = BitmapFactory.DecodeFile(path, new BitmapFactory.Options { InSampleSize = sample })
                  ?? throw new InvalidOperationException("That file isn't an image this phone can open.");

        // Phone cameras store rotation as a tag rather than turning the pixels.
        int degrees = 0;
        try
        {
            var exif = new AMedia.ExifInterface(path);
            degrees = exif.GetAttributeInt(AMedia.ExifInterface.TagOrientation, 1) switch
            {
                6 => 90, 3 => 180, 8 => 270, _ => 0
            };
        }
        catch { }
        if (degrees == 0) return bmp;
        using var m = new Matrix();
        m.PostRotate(degrees);
        var rotated = Bitmap.CreateBitmap(bmp, 0, 0, bmp.Width, bmp.Height, m, true)!;
        bmp.Recycle();
        return rotated;
    }

    private static List<Bitmap> RenderPdf(string path)
    {
        var list = new List<Bitmap>();
        using var fd = ParcelFileDescriptor.Open(new Java.IO.File(path), ParcelFileMode.ReadOnly)!;
        using var pdf = new PdfRenderer(fd);
        for (int i = 0; i < Math.Min(pdf.PageCount, MaxPdfPages); i++)
        {
            using var page = pdf.OpenPage(i)!;
            // PDF points are 1/72"; draw at roughly 200 dpi so small print is readable.
            double scale = Math.Clamp(1800.0 / page.Width, 1.5, 4.0);
            var bmp = Bitmap.CreateBitmap((int)(page.Width * scale), (int)(page.Height * scale), Bitmap.Config.Argb8888!)!;
            bmp.EraseColor(global::Android.Graphics.Color.White);
            page.Render(bmp, null, null, PdfRenderMode.ForDisplay);
            list.Add(bmp);
        }
        if (list.Count == 0) throw new InvalidOperationException("That PDF has no pages.");
        return list;
    }

    private static string SavePreview(Bitmap bmp)
    {
        var file = System.IO.Path.Combine(FileSystem.CacheDirectory, $"receipt-preview-{Guid.NewGuid():N}.jpg");
        using var fs = File.Create(file);
        bmp.Compress(Bitmap.CompressFormat.Jpeg!, 80, fs);
        return file;
    }

    // ------------------------------------------------------------------ Google Tasks -> .NET Task

    private static Task<Java.Lang.Object?> AwaitGms(GmsTask task)
    {
        var tcs = new TaskCompletionSource<Java.Lang.Object?>();
        var l = new Listener(tcs);
        task.AddOnSuccessListener(l);
        task.AddOnFailureListener(l);
        return tcs.Task;
    }

    private sealed class Listener : Java.Lang.Object, global::Android.Gms.Tasks.IOnSuccessListener, global::Android.Gms.Tasks.IOnFailureListener
    {
        private readonly TaskCompletionSource<Java.Lang.Object?> _tcs;
        public Listener(TaskCompletionSource<Java.Lang.Object?> tcs) => _tcs = tcs;
        public void OnSuccess(Java.Lang.Object? result) => _tcs.TrySetResult(result);
        public void OnFailure(Java.Lang.Exception e) => _tcs.TrySetException(new InvalidOperationException(e.Message ?? "Text recognition failed."));
    }
}
