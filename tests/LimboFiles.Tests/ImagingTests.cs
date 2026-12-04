using System.Buffers.Binary;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LimboFiles.App.Services;
using LimboFiles.Core.Logging;
using LimboFiles.Core.Model;

namespace LimboFiles.Tests;

public class ImagingTests
{
    private static BitmapSource Solid(int width, int height, Color color, PixelFormat? format = null)
    {
        var pf = format ?? PixelFormats.Bgra32;
        var stride = width * 4;
        var pixels = new byte[stride * height];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = color.B;
            pixels[i + 1] = color.G;
            pixels[i + 2] = color.R;
            pixels[i + 3] = color.A;
        }
        return BitmapSource.Create(width, height, 96, 96, pf, null, pixels, stride);
    }

    private static void SavePng(BitmapSource source, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static async Task<VaultItem> ImportAsync(TestEnv env, string path) =>
        (await env.Vault.Import.ImportAsync([path], ImportMode.Copy))[0].Item!;

    [Fact]
    public async Task Thumbnail_is_small_keeps_aspect_ratio_and_is_cached_on_disk()
    {
        using var env = new TestEnv();
        var source = Path.Combine(env.SourceDir, "wide.png");
        SavePng(Solid(4000, 2000, Colors.OrangeRed), source);
        var item = await ImportAsync(env, source);
        var cache = new ThumbnailCache(env.Vault, NullLog.Instance);

        Assert.True(cache.IsCandidate(item));
        var thumb = cache.GetOrCreate(item)!;

        Assert.Equal(ThumbnailCache.ThumbnailSide, thumb.PixelWidth);
        Assert.Equal(ThumbnailCache.ThumbnailSide / 2, thumb.PixelHeight);
        Assert.True(File.Exists(env.Paths.ThumbFile(item.Id)));
        Assert.Equal(ThumbState.Ready, env.Vault.Items.Get(item.Id)!.ThumbState);

        // Second request is served from the cache file, not the original.
        TestEnv.ForceDelete(env.Paths.OriginalFile(item.Id, item.OriginalName));
        Assert.NotNull(cache.GetOrCreate(item));
    }

    [Fact]
    public void Exif_orientation_is_applied_to_info_and_decoded_image()
    {
        using var env = new TestEnv();
        var path = Path.Combine(env.SourceDir, "phone.jpg");
        var metadata = new BitmapMetadata("jpg");
        metadata.SetQuery("/app1/ifd/{ushort=274}", (ushort)6); // "rotate 90° clockwise"
        var encoder = new JpegBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Solid(400, 200, Colors.SteelBlue), null, metadata, null));
        using (var stream = File.Create(path)) encoder.Save(stream);

        var info = ImageService.ReadInfo(path)!.Value;
        Assert.Equal((200, 400, 6), (info.Width, info.Height, info.Orientation));

        var image = ImageService.Load(path, 100)!;
        Assert.Equal(50, image.PixelWidth);
        Assert.Equal(100, image.PixelHeight);
    }

    [Fact]
    public void Transparent_pixels_are_flattened_onto_the_tile_colour()
    {
        var flattened = ImageService.Flatten(Solid(4, 4, Color.FromArgb(0, 255, 255, 255)), ThumbnailCache.TileBackground);
        var pixels = new byte[4 * 4 * 4];
        flattened.CopyPixels(pixels, 16, 0);

        Assert.Equal(ThumbnailCache.TileBackground.B, pixels[0]);
        Assert.Equal(ThumbnailCache.TileBackground.G, pixels[1]);
        Assert.Equal(ThumbnailCache.TileBackground.R, pixels[2]);
    }

    [Fact]
    public async Task Corrupt_image_is_marked_failed_and_not_retried()
    {
        using var env = new TestEnv();
        var path = env.CreateSource("broken.png", 5000); // random bytes with a .png name
        var item = await ImportAsync(env, path);
        var cache = new ThumbnailCache(env.Vault, NullLog.Instance);

        Assert.Null(cache.GetOrCreate(item));

        var updated = env.Vault.Items.Get(item.Id)!;
        Assert.Equal(ThumbState.Failed, updated.ThumbState);
        Assert.False(cache.IsCandidate(updated));
        Assert.False(File.Exists(env.Paths.ThumbFile(item.Id)));
    }

    [Fact]
    public async Task Non_image_files_are_never_decoded()
    {
        using var env = new TestEnv();
        var item = await ImportAsync(env, env.CreateSource("model.fbx"));
        var cache = new ThumbnailCache(env.Vault, NullLog.Instance);

        Assert.False(cache.IsCandidate(item));
        Assert.Null(await cache.GetAsync(item));
    }

    [Fact]
    public void Decompression_bomb_header_is_refused_without_decoding()
    {
        using var env = new TestEnv();
        var path = Path.Combine(env.SourceDir, "bomb.png");
        File.WriteAllBytes(path, PngHeaderOnly(30_000, 30_000));

        var info = ImageService.ReadInfo(path);
        Assert.Equal(30_000, info?.Width);
        Assert.Null(ImageService.Load(path, 360));
    }

    /// <summary>A tiny PNG whose header claims huge dimensions (with no real pixel data).</summary>
    private static byte[] PngHeaderOnly(int width, int height)
    {
        var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 2; // RGB
        WriteChunk(output, "IHDR", ihdr);
        WriteChunk(output, "IDAT", [0x78, 0x9C, 0x03, 0x00, 0x00, 0x00, 0x00, 0x01]);
        WriteChunk(output, "IEND", []);
        return output.ToArray();

        static void WriteChunk(Stream s, string type, byte[] data)
        {
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
            s.Write(length);
            var typeAndData = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
            s.Write(typeAndData);
            Span<byte> crc = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32(typeAndData));
            s.Write(crc);
        }

        static uint Crc32(byte[] bytes)
        {
            var crc = 0xFFFFFFFFu;
            foreach (var b in bytes)
            {
                crc ^= b;
                for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
            }
            return ~crc;
        }
    }
}
