using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LimboFiles.Core.Model;

namespace LimboFiles.App.Services;

/// <summary>
/// Decodes images with Windows' built-in image decoders (WIC) at a reduced size, so even huge
/// images never load at full resolution. Returned bitmaps are frozen (safe to use from any thread).
/// Only well-known image formats are ever decoded; nothing else is opened for previews.
/// </summary>
public static class ImageService
{
    private static readonly HashSet<string> Decodable = new(StringComparer.OrdinalIgnoreCase)
    {
        "png", "jpg", "jpeg", "gif", "webp", "bmp", "tif", "tiff", "ico", "heic", "heif", "avif", "jxr", "wdp", "dds",
    };

    /// <summary>Files above this size are not decoded for previews.</summary>
    public const long MaxDecodeBytes = 512L * 1024 * 1024;

    /// <summary>Refuse "decompression bombs": tiny files that claim gigantic pixel dimensions.</summary>
    private const long MaxPixels = 250_000_000;

    public static bool CanDecode(VaultItem item) =>
        Decodable.Contains(item.Extension) && item.SizeBytes <= MaxDecodeBytes;

    public static bool CanDecode(string extension) => Decodable.Contains(extension);

    public readonly record struct ImageInfo(int Width, int Height, int Orientation);

    /// <summary>Reads only the header: displayed width/height (after EXIF rotation). Null if unreadable.</summary>
    public static ImageInfo? ReadInfo(string path) => ReadInfo(() => OpenRead(path));

    /// <summary>Same as <see cref="ReadInfo(string)"/> for image bytes held in memory (e.g. read from an archive).</summary>
    public static ImageInfo? ReadInfo(byte[] data) => ReadInfo(() => new MemoryStream(data, writable: false));

    private static ImageInfo? ReadInfo(Func<Stream> open)
    {
        try
        {
            using var stream = open();
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.None);
            var frame = decoder.Frames[0];
            var orientation = ReadOrientation(frame);
            var swap = orientation is 5 or 6 or 7 or 8;
            return new ImageInfo(swap ? frame.PixelHeight : frame.PixelWidth, swap ? frame.PixelWidth : frame.PixelHeight, orientation);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Decodes the image so its longest displayed side is at most <paramref name="maxSide"/>. Null if it can't be decoded.</summary>
    public static BitmapSource? Load(string path, int maxSide) => Load(() => OpenRead(path), maxSide);

    /// <summary>Decodes image bytes held in memory (e.g. a preview read straight from an archive).</summary>
    public static BitmapSource? Load(byte[] data, int maxSide) => Load(() => new MemoryStream(data, writable: false), maxSide);

    private static BitmapSource? Load(Func<Stream> open, int maxSide)
    {
        try
        {
            if (ReadInfo(open) is not { } info) return null;
            if ((long)info.Width * info.Height > MaxPixels || info.Width <= 0 || info.Height <= 0) return null;

            // Decode size is set on the stored (unrotated) orientation.
            var swap = info.Orientation is 5 or 6 or 7 or 8;
            var storedWidth = swap ? info.Height : info.Width;
            var storedHeight = swap ? info.Width : info.Height;

            var image = new BitmapImage();
            using (var stream = open())
            {
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                image.StreamSource = stream;
                if (Math.Max(storedWidth, storedHeight) > maxSide)
                {
                    if (storedWidth >= storedHeight) image.DecodePixelWidth = maxSide;
                    else image.DecodePixelHeight = maxSide;
                }
                image.EndInit();
            }
            image.Freeze();

            var oriented = ApplyOrientation(image, info.Orientation);
            if (!oriented.IsFrozen) oriented.Freeze();
            return oriented;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Blends transparent pixels onto <paramref name="background"/> (JPEG has no transparency).</summary>
    public static BitmapSource Flatten(BitmapSource source, Color background)
    {
        if (!HasAlpha(source.Format)) return source;

        var converted = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
        var width = converted.PixelWidth;
        var height = converted.PixelHeight;
        var stride = width * 4;
        var pixels = new byte[stride * height];
        converted.CopyPixels(pixels, stride, 0);

        for (var i = 0; i < pixels.Length; i += 4)
        {
            var inverse = 255 - pixels[i + 3];
            pixels[i] = (byte)(pixels[i] + background.B * inverse / 255);
            pixels[i + 1] = (byte)(pixels[i + 1] + background.G * inverse / 255);
            pixels[i + 2] = (byte)(pixels[i + 2] + background.R * inverse / 255);
            pixels[i + 3] = 255;
        }

        var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
        result.Freeze();
        return result;
    }

    public static void SaveJpeg(BitmapSource source, string path, int quality = 85)
    {
        var encoder = new JpegBitmapEncoder { QualityLevel = quality };
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        encoder.Save(stream);
    }

    private static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan);

    private static int ReadOrientation(BitmapFrame frame)
    {
        try
        {
            if (frame.Metadata is BitmapMetadata metadata && metadata.ContainsQuery("System.Photo.Orientation")
                && metadata.GetQuery("System.Photo.Orientation") is ushort value && value is >= 1 and <= 8)
                return value;
        }
        catch
        {
            // Formats without EXIF (or odd metadata) are displayed as stored.
        }
        return 1;
    }

    /// <summary>EXIF orientation 1–8 → the transform that displays the photo upright.</summary>
    private static BitmapSource ApplyOrientation(BitmapSource source, int orientation)
    {
        Transform? transform = orientation switch
        {
            2 => new ScaleTransform(-1, 1),
            3 => new RotateTransform(180),
            4 => new ScaleTransform(1, -1),
            5 => new TransformGroup { Children = { new ScaleTransform(-1, 1), new RotateTransform(270) } },
            6 => new RotateTransform(90),
            7 => new TransformGroup { Children = { new ScaleTransform(-1, 1), new RotateTransform(90) } },
            8 => new RotateTransform(270),
            _ => null,
        };
        return transform is null ? source : new TransformedBitmap(source, transform);
    }

    private static bool HasAlpha(PixelFormat format) =>
        format == PixelFormats.Bgra32 || format == PixelFormats.Pbgra32 || format == PixelFormats.Prgba64
        || format == PixelFormats.Rgba64 || format == PixelFormats.Rgba128Float || format == PixelFormats.Prgba128Float
        || format == PixelFormats.Indexed1 || format == PixelFormats.Indexed2 || format == PixelFormats.Indexed4
        || format == PixelFormats.Indexed8;
}
