using Roomwright.Core.Rendering;
using SkiaSharp;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace Roomwright.Services;

/// <summary>Where an export ended up: a picked file, a fallback folder, or nowhere (cancelled).</summary>
public sealed record ExportOutcome(bool Saved, string Where);

/// <summary>
/// Saves a render as PNG. The system save dialog is used where it is available (desktop, and the
/// browser's save or download flow); when a desktop has no dialog to offer, the image goes to
/// Pictures/Roomwright instead, and the outcome says so.
/// </summary>
public static class ImageExport
{
    public static byte[] Png(RenderFrame frame)
    {
        var info = new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var image = SKImage.FromPixelCopy(info, frame.Pixels);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public static async Task<ExportOutcome> SaveAsync(RenderFrame frame, string suggestedName)
    {
        var bytes = Png(frame);
        var name = Sanitize(suggestedName);
        if (!HasSaveDialog())
        {
            return await SaveToPicturesAsync(bytes, name);
        }
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.PicturesLibrary,
                SuggestedFileName = name,
            };
            picker.FileTypeChoices.Add("PNG image", [".png"]);
            var file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return new ExportOutcome(false, "");
            }
            await FileIO.WriteBytesAsync(file, bytes);
            return new ExportOutcome(true, file.Name);
        }
        catch (Exception ex) when (!OperatingSystem.IsBrowser())
        {
            Console.Error.WriteLine($"Save dialog unavailable, using the Pictures folder: {ex.Message}");
            return await SaveToPicturesAsync(bytes, name);
        }
    }

    // On Linux the save dialog goes through the desktop portal on the session bus. Without a bus the
    // picker returns null as if the user had cancelled, so skip it and save to Pictures directly.
    private static bool HasSaveDialog() =>
        !OperatingSystem.IsLinux() || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS"));

    private static async Task<ExportOutcome> SaveToPicturesAsync(byte[] bytes, string name)
    {
        var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (string.IsNullOrEmpty(pictures))
        {
            pictures = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures");
        }
        var folder = Path.Combine(pictures, "Roomwright");
        Directory.CreateDirectory(folder);
        var path = Unique(Path.Combine(folder, name + ".png"));
        await File.WriteAllBytesAsync(path, bytes);
        return new ExportOutcome(true, path);
    }

    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string([.. name.Select(c => invalid.Contains(c) ? '-' : c)]).Trim();
        return string.IsNullOrEmpty(clean) ? "Roomwright render" : clean;
    }

    private static string Unique(string path)
    {
        if (!File.Exists(path))
        {
            return path;
        }
        var dir = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        for (var i = 2; ; i++)
        {
            var candidate = Path.Combine(dir, $"{stem} ({i}).png");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }
    }
}
