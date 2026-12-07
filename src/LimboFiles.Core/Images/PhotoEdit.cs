namespace LimboFiles.Core.Images;

/// <summary>A rectangle in 0…1 coordinates of the (rotated/mirrored) picture, so it fits any decode size.</summary>
public readonly record struct NormRect(double X, double Y, double Width, double Height)
{
    public static NormRect Full => new(0, 0, 1, 1);
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public bool IsFull => X <= 1e-6 && Y <= 1e-6 && Right >= 1 - 1e-6 && Bottom >= 1 - 1e-6;

    /// <summary>Whole pixels inside a picture of the given size (at least 1 × 1).</summary>
    public (int X, int Y, int Width, int Height) ToPixels(int width, int height)
    {
        var left = (int)Math.Round(Math.Clamp(X, 0, 1) * width);
        var top = (int)Math.Round(Math.Clamp(Y, 0, 1) * height);
        var right = (int)Math.Round(Math.Clamp(Right, 0, 1) * width);
        var bottom = (int)Math.Round(Math.Clamp(Bottom, 0, 1) * height);
        left = Math.Min(left, width - 1);
        top = Math.Min(top, height - 1);
        return (left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
    }
}

public enum CropRatio { Free, Square, FourThree, SixteenNine, Original }

/// <summary>Which part of the crop frame is dragged.</summary>
[Flags]
public enum CropHandle { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8, Move = 16 }

/// <summary>
/// Rotate / mirror / crop, kept as numbers until saving. The picture is first mirrored left↔right (if
/// <see cref="Mirror"/>), then turned <see cref="Rotation"/> degrees clockwise, then cut to <see cref="Crop"/>.
/// Every button acts on the picture as it is shown, and the crop frame stays on the same part of the photo.
/// </summary>
public sealed record PhotoEdit(int Rotation, bool Mirror, NormRect Crop)
{
    public static PhotoEdit None { get; } = new(0, false, NormRect.Full);

    public bool IsEmpty => Rotation == 0 && !Mirror && Crop.IsFull;

    /// <summary>True when the picture is turned a quarter, so width and height swap.</summary>
    public bool SwapsSides => Rotation is 90 or 270;

    public (int Width, int Height) RotatedSize(int width, int height) => SwapsSides ? (height, width) : (width, height);

    /// <summary>The size of the saved picture.</summary>
    public (int Width, int Height) OutputSize(int width, int height)
    {
        var (w, h) = RotatedSize(width, height);
        var crop = Crop.ToPixels(w, h);
        return (crop.Width, crop.Height);
    }

    public PhotoEdit RotateRight() =>
        this with { Rotation = (Rotation + 90) % 360, Crop = new NormRect(1 - Crop.Bottom, Crop.X, Crop.Height, Crop.Width) };

    public PhotoEdit RotateLeft() =>
        this with { Rotation = (Rotation + 270) % 360, Crop = new NormRect(Crop.Y, 1 - Crop.Right, Crop.Height, Crop.Width) };

    /// <summary>Mirror left↔right as shown: mirroring after a turn equals mirroring first and turning the other way.</summary>
    public PhotoEdit FlipHorizontal() =>
        this with { Mirror = !Mirror, Rotation = (360 - Rotation) % 360, Crop = Crop with { X = 1 - Crop.Right } };

    /// <summary>Mirror top↔bottom as shown (= mirror left↔right, then half a turn).</summary>
    public PhotoEdit FlipVertical()
    {
        var mirrored = FlipHorizontal();
        return mirrored with { Rotation = (mirrored.Rotation + 180) % 360, Crop = Crop with { Y = 1 - Crop.Bottom } };
    }
}

/// <summary>Crop-frame arithmetic in 0…1 coordinates; ratios are width ÷ height in real pixels.</summary>
public static class CropMath
{
    /// <summary>Smallest crop side, as a part of the picture.</summary>
    public const double MinSize = 0.02;

    /// <summary>Width ÷ height in pixels for a ratio button; portrait pictures get the upright version (3:4, 9:16).</summary>
    public static double? PixelAspect(CropRatio ratio, int width, int height)
    {
        var portrait = height > width;
        double? aspect = ratio switch
        {
            CropRatio.Square => 1,
            CropRatio.FourThree => 4.0 / 3,
            CropRatio.SixteenNine => 16.0 / 9,
            CropRatio.Original => (double)width / height,
            _ => null,
        };
        return aspect is { } a && portrait && ratio is CropRatio.FourThree or CropRatio.SixteenNine ? 1 / a : aspect;
    }

    /// <summary>The same ratio in 0…1 units of a picture of this size.</summary>
    public static double NormAspect(double pixelAspect, int width, int height) => pixelAspect * height / width;

    /// <summary>The biggest frame with this ratio, centred on the old frame's centre and kept inside the picture.</summary>
    public static NormRect FitRatio(NormRect current, double normAspect)
    {
        double w = 1, h = 1 / normAspect;
        if (h > 1)
        {
            h = 1;
            w = normAspect;
        }
        var cx = current.X + current.Width / 2;
        var cy = current.Y + current.Height / 2;
        return new NormRect(Math.Clamp(cx - w / 2, 0, 1 - w), Math.Clamp(cy - h / 2, 0, 1 - h), w, h);
    }

    /// <summary>Moves or resizes the frame by (dx, dy) from where the drag started; keeps the ratio when one is set.</summary>
    public static NormRect Drag(NormRect start, CropHandle handle, double dx, double dy, double? normAspect)
    {
        if (handle == CropHandle.None) return start;
        if (handle.HasFlag(CropHandle.Move))
            return start with { X = Math.Clamp(start.X + dx, 0, 1 - start.Width), Y = Math.Clamp(start.Y + dy, 0, 1 - start.Height) };

        double left = start.X, top = start.Y, right = start.Right, bottom = start.Bottom;
        if (handle.HasFlag(CropHandle.Left)) left = Math.Clamp(left + dx, 0, right - MinSize);
        if (handle.HasFlag(CropHandle.Right)) right = Math.Clamp(right + dx, left + MinSize, 1);
        if (handle.HasFlag(CropHandle.Top)) top = Math.Clamp(top + dy, 0, bottom - MinSize);
        if (handle.HasFlag(CropHandle.Bottom)) bottom = Math.Clamp(bottom + dy, top + MinSize, 1);
        if (normAspect is not { } aspect || aspect <= 0) return new NormRect(left, top, right - left, bottom - top);

        var horizontal = handle.HasFlag(CropHandle.Left) || handle.HasFlag(CropHandle.Right);
        var vertical = handle.HasFlag(CropHandle.Top) || handle.HasFlag(CropHandle.Bottom);
        var width = right - left;
        var height = bottom - top;
        if (horizontal && !vertical) height = width / aspect;
        else if (vertical && !horizontal) width = height * aspect;
        else if (width / aspect > height) height = width / aspect;
        else width = height * aspect;

        // The side or corner opposite the handle stays put; a side handle grows evenly around the middle.
        var anchorX = handle.HasFlag(CropHandle.Left) ? start.Right : handle.HasFlag(CropHandle.Right) ? start.X : start.X + start.Width / 2;
        var anchorY = handle.HasFlag(CropHandle.Top) ? start.Bottom : handle.HasFlag(CropHandle.Bottom) ? start.Y : start.Y + start.Height / 2;
        var maxWidth = handle.HasFlag(CropHandle.Left) ? anchorX : handle.HasFlag(CropHandle.Right) ? 1 - anchorX : 2 * Math.Min(anchorX, 1 - anchorX);
        var maxHeight = handle.HasFlag(CropHandle.Top) ? anchorY : handle.HasFlag(CropHandle.Bottom) ? 1 - anchorY : 2 * Math.Min(anchorY, 1 - anchorY);
        var scale = Math.Min(1, Math.Min(maxWidth / width, maxHeight / height));
        width *= scale;
        height *= scale;
        if (width < MinSize || height < MinSize)
        {
            var grow = Math.Max(MinSize / width, MinSize / height);
            width = Math.Min(width * grow, 1);
            height = Math.Min(height * grow, 1);
        }

        var x = handle.HasFlag(CropHandle.Left) ? anchorX - width : handle.HasFlag(CropHandle.Right) ? anchorX : anchorX - width / 2;
        var y = handle.HasFlag(CropHandle.Top) ? anchorY - height : handle.HasFlag(CropHandle.Bottom) ? anchorY : anchorY - height / 2;
        return new NormRect(Math.Clamp(x, 0, 1 - width), Math.Clamp(y, 0, 1 - height), width, height);
    }
}

/// <summary>File names and formats for saving an edited photo.</summary>
public static class PhotoSaveRules
{
    private static readonly HashSet<string> Writable = new(StringComparer.OrdinalIgnoreCase) { "jpg", "jpeg", "png", "bmp", "tif", "tiff" };

    /// <summary>The extension the edited picture is saved with: the same where Windows can write it, otherwise PNG.</summary>
    public static string SaveExtension(string extension) => Writable.Contains(extension) ? extension.ToLowerInvariant() : "png";

    /// <summary>Replacing the original needs the same format, so the file keeps its name and type.</summary>
    public static bool CanReplace(string extension) => Writable.Contains(extension);

    /// <summary>"photo.jpg" → "photo (edited).jpg", then "photo (edited 2).jpg"…; editing an edited copy doesn't stack.</summary>
    public static string CopyName(string name, string extension, Func<string, bool> exists)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var match = System.Text.RegularExpressions.Regex.Match(stem, @"^(.*) \(edited(?: \d+)?\)$");
        if (match.Success && match.Groups[1].Length > 0) stem = match.Groups[1].Value;
        for (var n = 1; n < 10_000; n++)
        {
            var candidate = $"{stem} (edited{(n == 1 ? "" : $" {n}")}).{extension}";
            if (!exists(candidate)) return candidate;
        }
        return $"{stem} (edited {Guid.NewGuid():N}).{extension}";
    }
}
