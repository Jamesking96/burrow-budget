namespace OfflineBudget.Mobile;

/// <summary>
/// Opening and saving files the user picks. Uses Android's system file picker (Storage Access Framework):
/// the app only ever sees the single file the user chooses, and needs no storage permission.
/// </summary>
public static class Files
{
    public static async Task<FileResult?> PickAsync(string title)
    {
        try { return await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = title }); }
        catch (Exception ex) { await Ui.Alert("Couldn't open the file picker", ex.Message); return null; }
    }

    public static async Task<byte[]> ReadAllBytesAsync(FileResult file)
    {
        await using var s = await file.OpenReadAsync();
        using var ms = new MemoryStream();
        await s.CopyToAsync(ms);
        return ms.ToArray();
    }

    /// <summary>Asks the user where to save a new file (e.g. Downloads or a USB stick) and writes it there.</summary>
    public static async Task<bool> SaveAsync(string suggestedName, string mimeType, byte[] content)
    {
#if ANDROID
        var activity = MainActivity.Instance;
        if (activity is null) return false;
        var uri = await activity.CreateDocumentAsync(suggestedName, mimeType);
        if (uri is null) return false;
        using var stream = activity.ContentResolver?.OpenOutputStream(uri, "wt");
        if (stream is null) return false;
        await stream.WriteAsync(content);
        return true;
#else
        await Task.CompletedTask;
        return false;
#endif
    }
}
