using System.IO;
using System.Windows.Media.Imaging;

namespace LimboFiles.App.Services;

/// <summary>
/// One place that turns any viewable file (raster, GIF, SVG, PDF/AI) into a still bitmap — used for
/// thumbnails and the details panel. Reads from a real file when there is one, otherwise from bytes
/// (e.g. straight out of an archive). Returns null when the file can't be shown.
/// </summary>
public static class PreviewRenderer
{
    public static BitmapSource? Render(string extension, string? path, Func<byte[]?>? bytes, int maxSide)
    {
        try
        {
            switch (ViewerFormats.KindOf(extension))
            {
                case ViewerKind.Raster:
                case ViewerKind.AnimatedGif:
                    if (path is not null) return ImageService.Load(path, maxSide);
                    return bytes?.Invoke() is { } data ? ImageService.Load(data, maxSide) : null;

                case ViewerKind.Svg:
                    if (path is not null) return VectorService.RenderSvgBitmap(() => File.OpenRead(path), maxSide);
                    return bytes?.Invoke() is { } svg ? VectorService.RenderSvgBitmap(() => new MemoryStream(svg), maxSide) : null;

                case ViewerKind.Pdf:
                    if (path is not null) return VectorService.RenderPdfFirstPage(path, maxSide);
                    return null; // PDFs inside archives are previewed in the viewer, not as thumbnails

                default:
                    return null;
            }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>"1,920 × 1,080 px", "vector, 200 × 100" or "12 pages" — for the details panel.</summary>
    public static async Task<string?> DescribeAsync(string extension, string path)
    {
        try
        {
            switch (ViewerFormats.KindOf(extension))
            {
                case ViewerKind.Raster:
                case ViewerKind.AnimatedGif:
                    return ImageService.ReadInfo(path) is { } i ? $"{i.Width:N0} × {i.Height:N0} px" : null;
                case ViewerKind.Svg:
                    var svg = await Task.Run(() => VectorService.LoadSvg(() => File.OpenRead(path)));
                    return $"vector, {svg.Size.Width:N0} × {svg.Size.Height:N0}";
                case ViewerKind.Pdf:
                    using (var pdf = await VectorService.OpenPdfAsync(path, null))
                        return pdf.PageCount == 1 ? "1 page" : $"{pdf.PageCount:N0} pages";
                default:
                    return null;
            }
        }
        catch
        {
            return null;
        }
    }
}
