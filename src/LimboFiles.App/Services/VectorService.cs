using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LimboFiles.Core.Vector;
using SharpVectors.Converters;
using SharpVectors.Renderers.Wpf;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace LimboFiles.App.Services;

/// <summary>Which built-in viewer handles a file, by extension.</summary>
public enum ViewerKind { None, Raster, AnimatedGif, Svg, Pdf, Eps, Code }

public static class ViewerFormats
{
    public static ViewerKind KindOf(string extension) => extension.ToLowerInvariant() switch
    {
        "gif" => ViewerKind.AnimatedGif,
        "svg" => ViewerKind.Svg,
        "pdf" or "ai" => ViewerKind.Pdf,
        "eps" => ViewerKind.Eps,
        _ when ImageService.CanDecode(extension) => ViewerKind.Raster,
        _ when LimboFiles.Core.Code.CodeFormats.IsText(extension) => ViewerKind.Code,
        _ => ViewerKind.None,
    };

    public static bool CanView(string extension) => KindOf(extension) != ViewerKind.None;
}

/// <summary>
/// SVG (sanitised first, rendered by SharpVectors — no scripts, no network) and PDF/AI pages
/// (rendered by the PDF engine built into Windows). Originals are only ever read.
/// </summary>
public static class VectorService
{
    public const long MaxPdfBytes = 512L * 1024 * 1024;

    // ===================== SVG =====================

    public sealed record SvgDrawing(DrawingImage Image, Size Size, int RemovedUnsafeParts);

    /// <summary>Sanitises and converts an SVG into a frozen, resolution-independent drawing.</summary>
    public static SvgDrawing LoadSvg(Func<Stream> open) => StaWorker.Shared.Run(() =>
    {
        SvgSanitizer.Result clean;
        using (var input = open())
        {
            if (input.CanSeek && input.Length > SvgSanitizer.MaxSvgBytes)
                throw new InvalidDataException("This SVG is too large to preview safely.");
            clean = SvgSanitizer.Sanitize(input);
        }

        var settings = new WpfDrawingSettings
        {
            IncludeRuntime = false,
            TextAsGeometry = false,
            OptimizePath = true,
            EnsureViewboxSize = true,
        };
        var reader = new FileSvgReader(settings);
        using var text = new StringReader(clean.Svg);
        var drawing = reader.Read(text) ?? throw new InvalidDataException("This SVG has no visible content.");
        if (drawing.CanFreeze) drawing.Freeze();

        var bounds = drawing.Bounds;
        if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
            throw new InvalidDataException("This SVG has no visible content.");

        var image = new DrawingImage(drawing);
        image.Freeze();
        return new SvgDrawing(image, new Size(bounds.Width, bounds.Height), clean.RemovedCount);
    });

    /// <summary>Renders an SVG to a bitmap whose longest side is <paramref name="maxSide"/> (for thumbnails).</summary>
    public static BitmapSource RenderSvgBitmap(Func<Stream> open, int maxSide)
    {
        var svg = LoadSvg(open);
        return StaWorker.Shared.Run(() =>
        {
            var scale = maxSide / Math.Max(svg.Size.Width, svg.Size.Height);
            var width = Math.Max(1, (int)Math.Round(svg.Size.Width * scale));
            var height = Math.Max(1, (int)Math.Round(svg.Size.Height * scale));
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
                context.DrawImage(svg.Image, new Rect(0, 0, width, height));
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return (BitmapSource)bitmap;
        });
    }

    // ===================== PDF / AI =====================

    /// <summary>An open PDF (or PDF-compatible Illustrator file). Keep it while viewing; pages render on demand.</summary>
    public sealed class PdfHandle : IDisposable
    {
        private readonly PdfDocument _document;
        private readonly IRandomAccessStream? _stream;

        internal PdfHandle(PdfDocument document, IRandomAccessStream? stream)
        {
            _document = document;
            _stream = stream;
        }

        public int PageCount => (int)_document.PageCount;

        /// <summary>Size of a page in device-independent pixels (1/96 inch) — exactly WPF's unit, used for "actual size".</summary>
        public Size PageSize(int index)
        {
            using var page = _document.GetPage((uint)index);
            return new Size(page.Size.Width, page.Size.Height);
        }

        /// <summary>Renders one page with the given pixel width (white background, like paper).</summary>
        public async Task<BitmapSource> RenderPageAsync(int index, int pixelWidth)
        {
            using var page = _document.GetPage((uint)Math.Clamp(index, 0, PageCount - 1));
            using var output = new InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(output, new PdfPageRenderOptions
            {
                DestinationWidth = (uint)Math.Clamp(pixelWidth, 16, 8000),
                BitmapEncoderId = Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId,
            });
            output.Seek(0);
            using var stream = output.AsStreamForRead();
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }

        public void Dispose() => _stream?.Dispose();
    }

    public static async Task<PdfHandle> OpenPdfAsync(string? path, Func<byte[]?>? bytes)
    {
        try
        {
            if (path is not null)
            {
                if (new FileInfo(path).Length > MaxPdfBytes) throw new InvalidDataException("This PDF is too large to preview.");
                var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
                return new PdfHandle(await PdfDocument.LoadFromFileAsync(file), null);
            }

            var data = bytes?.Invoke() ?? throw new InvalidDataException("This file couldn't be read.");
            var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(data);
                await writer.StoreAsync();
                await writer.FlushAsync();
                writer.DetachStream();
            }
            return new PdfHandle(await PdfDocument.LoadFromStreamAsync(stream), stream);
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception ex) when (ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("This PDF is password-protected.", ex);
        }
        catch (Exception ex)
        {
            throw new InvalidDataException("This file can't be shown as a PDF. (Illustrator files only preview when saved \"PDF compatible\".)", ex);
        }
    }

    /// <summary>First page as a bitmap (thumbnails). Runs synchronously on a worker thread.</summary>
    public static BitmapSource RenderPdfFirstPage(string path, int maxSide)
    {
        using var pdf = Task.Run(() => OpenPdfAsync(path, null)).GetAwaiter().GetResult();
        var size = pdf.PageSize(0);
        var width = size.Width >= size.Height ? maxSide : (int)Math.Round(maxSide * size.Width / size.Height);
        return Task.Run(() => pdf.RenderPageAsync(0, width)).GetAwaiter().GetResult();
    }
}
