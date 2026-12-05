using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace LimboFiles.App;

/// <summary>null → Visible (or Collapsed when <see cref="Invert"/> is true).</summary>
public sealed class NullToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        (value is null) ^ Invert ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class InvertBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
}

/// <summary>
/// A folder's name → a stable colour for its folder icon in the sidebar (like the coloured folders in the
/// reference design). The same name always gets the same colour.
/// </summary>
public sealed class FolderColorConverter : IValueConverter
{
    private static readonly System.Windows.Media.SolidColorBrush[] Palette =
        new[] { "#E9A23B", "#E5534B", "#3FB27F", "#38B6C9", "#9B7BE0", "#E07BB0", "#D9C24A" }
            .Select(hex =>
            {
                var brush = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
                brush.Freeze();
                return brush;
            })
            .ToArray();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var name = value?.ToString() ?? "";
        var hash = 0;
        foreach (var c in name.ToLowerInvariant()) hash = unchecked(hash * 31 + c);
        return Palette[(int)((uint)hash % Palette.Length)];
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>A preview image → its main colours (the strip under the preview). Empty for anything else.</summary>
public sealed class ImageToPaletteConverter : IValueConverter
{
    public sealed record Swatch(System.Windows.Media.SolidColorBrush Brush, string Hex);

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not System.Windows.Media.Imaging.BitmapSource source || source.PixelWidth == 0 || source.PixelHeight == 0)
            return Array.Empty<Swatch>();
        try
        {
            // Shrink first: a 64-pixel version has the same main colours and is quick to scan.
            var scale = Math.Min(1.0, 64.0 / Math.Max(source.PixelWidth, source.PixelHeight));
            System.Windows.Media.Imaging.BitmapSource small = scale < 1
                ? new System.Windows.Media.Imaging.TransformedBitmap(source, new System.Windows.Media.ScaleTransform(scale, scale))
                : source;
            var bgra = new System.Windows.Media.Imaging.FormatConvertedBitmap(small, System.Windows.Media.PixelFormats.Bgra32, null, 0);
            var stride = bgra.PixelWidth * 4;
            var pixels = new byte[stride * bgra.PixelHeight];
            bgra.CopyPixels(pixels, stride, 0);
            return LimboFiles.Core.Util.ColorPalette.Extract(pixels)
                .Select(c =>
                {
                    var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(c.R, c.G, c.B));
                    brush.Freeze();
                    return new Swatch(brush, c.Hex);
                })
                .ToArray();
        }
        catch
        {
            return Array.Empty<Swatch>();
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>true → Visible (or the reverse when <see cref="Invert"/> is true).</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        (value is true) ^ Invert ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
