using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LimboFiles.Core.Images;

namespace LimboFiles.App.Services;

/// <summary>Where an edited photo came from, so LIMBOFILES knows where a copy goes and what "Replace original" means.</summary>
/// <param name="StoredItemId">A file stored in LIMBOFILES (its vault copy can be replaced).</param>
/// <param name="DiskPath">A real file on the PC (e.g. Downloads): the copy goes next to it, replacing sends the old one to the Recycle Bin.</param>
/// <remarks>Both null = a file inside a zip or stored folder: the copy is added to LIMBOFILES, replacing isn't possible.</remarks>
public sealed record PhotoOrigin(string? StoredItemId, string? DiskPath)
{
    public bool CanReplace => StoredItemId is not null || DiskPath is not null;
}

public sealed record PhotoSaveRequest(PhotoOrigin Origin, string SourceName, string EditedFile, string Extension, bool Replace);

public sealed record PhotoSaveResult(bool Saved, string Message);

/// <summary>Applies a <see cref="PhotoEdit"/> to a decoded picture and writes it in the right format.</summary>
public static class PhotoEditor
{
    /// <summary>Mirror, then turn, then cut. Works on any decode size because the crop is in 0…1 units.</summary>
    public static BitmapSource Render(BitmapSource source, PhotoEdit edit, bool crop = true)
    {
        BitmapSource result = source;
        if (edit.Mirror) result = new TransformedBitmap(result, new ScaleTransform(-1, 1));
        if (edit.Rotation != 0) result = new TransformedBitmap(result, new RotateTransform(edit.Rotation));
        if (crop && !edit.Crop.IsFull)
        {
            var (x, y, w, h) = edit.Crop.ToPixels(result.PixelWidth, result.PixelHeight);
            result = new CroppedBitmap(result, new Int32Rect(x, y, w, h));
        }
        if (result.CanFreeze && !result.IsFrozen) result.Freeze();
        return result;
    }

    /// <summary>Writes the picture as <paramref name="extension"/> (jpg/png/bmp/tif); JPEG at high quality.</summary>
    public static void Save(BitmapSource image, string extension, string path)
    {
        BitmapEncoder encoder = extension.ToLowerInvariant() switch
        {
            "jpg" or "jpeg" => new JpegBitmapEncoder { QualityLevel = 95 },
            "bmp" => new BmpBitmapEncoder(),
            "tif" or "tiff" => new TiffBitmapEncoder { Compression = TiffCompressOption.Lzw },
            _ => new PngBitmapEncoder(),
        };
        if (encoder is JpegBitmapEncoder or BmpBitmapEncoder) image = ImageService.Flatten(image, Colors.White);
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        encoder.Save(stream);
    }

    /// <summary>A private folder in Windows' temp folder for one edited picture; removed again after saving.</summary>
    public static string NewTempFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "LIMBOFILES", "edit");
        foreach (var old in SafeDirectories(root))
        {
            try
            {
                if (Directory.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddDays(-1)) Directory.Delete(old, recursive: true);
            }
            catch
            {
                // In use or already gone.
            }
        }
        var folder = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    public static void RemoveTempFolder(string? folder)
    {
        if (folder is null) return;
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "LIMBOFILES", "edit")) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(folder);
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            Directory.Delete(full, recursive: true);
        }
        catch
        {
            // Removed next time (older than a day).
        }
    }

    private static string[] SafeDirectories(string root)
    {
        try
        {
            return Directory.Exists(root) ? Directory.GetDirectories(root) : [];
        }
        catch
        {
            return [];
        }
    }
}
