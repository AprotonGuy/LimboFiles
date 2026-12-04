using System.Text;
using System.Windows.Media.Imaging;
using LimboFiles.App.Services;

namespace LimboFiles.Tests;

public class VectorTests
{
    private const string Svg = """
        <svg xmlns="http://www.w3.org/2000/svg" width="200" height="100" viewBox="0 0 200 100" onload="alert(1)">
          <script>alert('nope')</script>
          <rect width="200" height="100" fill="#446077"/>
          <circle cx="100" cy="50" r="40" fill="#CAEBE0"/>
          <image href="https://tracker.example/p.png" width="10" height="10"/>
        </svg>
        """;

    private static Func<Stream> Open(string text) => () => new MemoryStream(Encoding.UTF8.GetBytes(text));

    [Fact]
    public void Svg_is_sanitised_and_rendered_as_vector_drawing()
    {
        var svg = VectorService.LoadSvg(Open(Svg));

        Assert.Equal(200, svg.Size.Width, 1);
        Assert.Equal(100, svg.Size.Height, 1);
        Assert.True(svg.RemovedUnsafeParts >= 3);
        Assert.True(svg.Image.IsFrozen);
    }

    [Fact]
    public void Svg_thumbnail_has_the_right_shape_and_colours()
    {
        var bitmap = VectorService.RenderSvgBitmap(Open(Svg), 120);

        Assert.Equal(120, bitmap.PixelWidth);
        Assert.Equal(60, bitmap.PixelHeight);
        var pixels = new byte[4];
        bitmap.CopyPixels(new System.Windows.Int32Rect(2, 2, 1, 1), pixels, 4, 0); // corner: Steel Blue rect
        Assert.InRange(pixels[2], 0x40, 0x48);
        Assert.InRange(pixels[1], 0x5C, 0x64);
        Assert.InRange(pixels[0], 0x73, 0x7B);
    }

    [Fact]
    public void Broken_and_hostile_svgs_fail_cleanly()
    {
        Assert.Throws<InvalidDataException>(() => VectorService.LoadSvg(Open("<svg xmlns='http://www.w3.org/2000/svg'><rect")));
        Assert.Throws<InvalidDataException>(() => VectorService.LoadSvg(Open(
            "<!DOCTYPE svg [<!ENTITY x SYSTEM 'file:///C:/Windows/win.ini'>]><svg xmlns='http://www.w3.org/2000/svg'><text>&x;</text></svg>")));
    }

    [Fact]
    public async Task Pdf_pages_render_from_disk_and_from_memory()
    {
        using var env = new TestEnv();
        var path = Path.Combine(env.SourceDir, "two-pages.pdf");
        File.WriteAllBytes(path, MinimalPdf());

        using (var pdf = await VectorService.OpenPdfAsync(path, null))
        {
            Assert.Equal(2, pdf.PageCount);
            Assert.Equal(200 * 96 / 72.0, pdf.PageSize(0).Width, 1); // points → WPF units (1/96 inch)
            Assert.Equal(300 * 96 / 72.0, pdf.PageSize(1).Width, 1);
            var page = await pdf.RenderPageAsync(1, 600);
            Assert.Equal(600, page.PixelWidth);
            Assert.Equal(200, page.PixelHeight); // 300×100 pt page at 600 px wide
        }

        using (var fromMemory = await VectorService.OpenPdfAsync(null, () => File.ReadAllBytes(path)))
            Assert.Equal(2, fromMemory.PageCount);

        var thumb = await Task.Run(() => VectorService.RenderPdfFirstPage(path, 120));
        Assert.Equal(120, thumb.PixelHeight); // first page is 200×400 pt (portrait)
        Assert.Equal(60, thumb.PixelWidth);
    }

    [Fact]
    public async Task Non_pdf_data_is_reported_not_crashing()
    {
        using var env = new TestEnv();
        var path = env.CreateSource("fake.ai", 3000);
        await Assert.ThrowsAsync<InvalidDataException>(() => VectorService.OpenPdfAsync(path, null));
    }

    [Theory]
    [InlineData("png", ViewerKind.Raster)]
    [InlineData("GIF", ViewerKind.AnimatedGif)]
    [InlineData("svg", ViewerKind.Svg)]
    [InlineData("pdf", ViewerKind.Pdf)]
    [InlineData("ai", ViewerKind.Pdf)]
    [InlineData("eps", ViewerKind.Eps)]
    [InlineData("blend", ViewerKind.None)]
    public void Files_go_to_the_right_viewer(string extension, ViewerKind kind) =>
        Assert.Equal(kind, ViewerFormats.KindOf(extension));

    /// <summary>A valid two-page PDF (200×400 pt and 300×100 pt) with a correct cross-reference table.</summary>
    internal static byte[] MinimalPdf()
    {
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 5 0 R] /Count 2 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 400] /Contents 4 0 R >>",
            Stream("0.27 0.38 0.47 rg 20 20 160 360 re f"),
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 100] /Contents 6 0 R >>",
            Stream("0.79 0.92 0.88 rg 10 10 280 80 re f"),
        };
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(pdf.ToString()));
            pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = Encoding.ASCII.GetByteCount(pdf.ToString());
        pdf.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());

        static string Stream(string content) => $"<< /Length {content.Length} >>\nstream\n{content}\nendstream";
    }
}
