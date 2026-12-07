using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using LimboFiles.Core.Model;
using LimboFiles.Core.Models3D;
using LimboFiles.Core.Vault;
using Xunit;

namespace LimboFiles.Tests;

/// <summary>The preview picture inside .blend files, and the names of stored 3D pictures.</summary>
public class ModelThumbnailTests
{
    // 2×2 picture, rows bottom-up as Blender stores them: bottom row red/green, top row blue/white.
    private static readonly byte[] Pixels =
    [
        255, 0, 0, 255, 0, 255, 0, 255,
        0, 0, 255, 255, 255, 255, 255, 255,
    ];

    /// <summary>A minimal .blend: header, one unrelated block, the TEST block, ENDB.</summary>
    private static byte[] ClassicBlend(bool withPreview = true)
    {
        using var data = new MemoryStream();
        data.Write(Encoding.ASCII.GetBytes("BLENDER-v405"));
        WriteClassicBlock(data, "REND", new byte[72]);
        if (withPreview) WriteClassicBlock(data, "TEST", Picture(2, 2, Pixels));
        WriteClassicBlock(data, "ENDB", []);
        return data.ToArray();
    }

    private static void WriteClassicBlock(Stream data, string code, byte[] body)
    {
        var head = new byte[24]; // code, len, 8-byte pointer, SDNA index, count
        Encoding.ASCII.GetBytes(code).CopyTo(head, 0);
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(4), body.Length);
        data.Write(head);
        data.Write(body);
    }

    /// <summary>Blender 5 layout: 17-byte header and 32-byte block heads with a 64-bit length at offset 16.</summary>
    private static byte[] Blender5Blend()
    {
        using var data = new MemoryStream();
        data.Write(Encoding.ASCII.GetBytes("BLENDER17-01v0502"));
        foreach (var (code, body) in new[] { ("REND", new byte[40]), ("TEST", Picture(2, 2, Pixels)), ("ENDB", Array.Empty<byte>()) })
        {
            var head = new byte[32];
            Encoding.ASCII.GetBytes(code).CopyTo(head, 0);
            BinaryPrimitives.WriteInt64LittleEndian(head.AsSpan(16), body.Length);
            data.Write(head);
            data.Write(body);
        }
        return data.ToArray();
    }

    private static byte[] Picture(int width, int height, byte[] pixels)
    {
        var body = new byte[8 + pixels.Length];
        BinaryPrimitives.WriteInt32LittleEndian(body, width);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4), height);
        pixels.CopyTo(body, 8);
        return body;
    }

    private static void AssertPicture(BlendThumbnail? picture)
    {
        Assert.NotNull(picture);
        Assert.Equal(2, picture.Width);
        Assert.Equal(2, picture.Height);
        // Flipped to top-down: the first pixel is now the blue one.
        Assert.Equal(new byte[] { 0, 0, 255, 255, 255, 255, 255, 255, 255, 0, 0, 255, 0, 255, 0, 255 }, picture.Rgba);
    }

    [Fact]
    public void Reads_the_preview_of_a_classic_blend()
    {
        var picture = BlendPreview.Read(ClassicBlend());
        AssertPicture(picture);
        Assert.Equal(405, picture!.BlenderVersion);
        Assert.True(picture.IsProperPreview);
    }

    [Fact]
    public void Reads_the_preview_of_a_Blender_5_blend()
    {
        var picture = BlendPreview.Read(Blender5Blend());
        AssertPicture(picture);
        Assert.Equal(502, picture!.BlenderVersion);
    }

    [Fact]
    public void Window_screenshots_and_old_viewport_shots_are_not_proper_previews()
    {
        var old = ClassicBlend();
        Encoding.ASCII.GetBytes("279").CopyTo(old, 9);
        Assert.False(BlendPreview.Read(old)!.IsProperPreview);
        Assert.False(new BlendThumbnail(128, 66, new byte[128 * 66 * 4], 405).IsProperPreview);
    }

    [Fact]
    public void Reads_the_preview_of_a_gzip_compressed_blend()
    {
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Fastest, leaveOpen: true)) gzip.Write(ClassicBlend());
        AssertPicture(BlendPreview.Read(packed.ToArray()));
    }

    [Fact]
    public void Reads_the_preview_of_a_zstd_compressed_blend()
    {
        using var packed = new MemoryStream();
        using (var zstd = new SharpCompress.Compressors.ZStandard.CompressionStream(packed)) zstd.Write(ClassicBlend());
        AssertPicture(BlendPreview.Read(packed.ToArray()));
    }

    [Fact]
    public void A_blend_without_preview_has_none() => Assert.Null(BlendPreview.Read(ClassicBlend(withPreview: false)));

    [Theory]
    [InlineData("")]
    [InlineData("BLEND")]
    [InlineData("PK\u0003\u0004 not a blend at all")]
    [InlineData("BLENDER-x405")]
    public void Other_or_damaged_data_gives_no_preview(string text) => Assert.Null(BlendPreview.Read(Encoding.ASCII.GetBytes(text)));

    [Fact]
    public void A_cut_off_or_oversized_picture_gives_no_preview()
    {
        var cut = ClassicBlend();
        Assert.Null(BlendPreview.Read(cut[..^40]));

        using var data = new MemoryStream();
        data.Write(Encoding.ASCII.GetBytes("BLENDER-v405"));
        WriteClassicBlock(data, "TEST", Picture(5000, 5000, new byte[16]));
        Assert.Null(BlendPreview.Read(data.ToArray()));
    }

    [Fact]
    public void Damaged_compressed_data_gives_no_preview()
    {
        Assert.Null(BlendPreview.Read(new byte[] { 0x1F, 0x8B, 1, 2, 3, 4, 5 }));
        Assert.Null(BlendPreview.Read(new byte[] { 0x28, 0xB5, 0x2F, 0xFD, 9, 9, 9, 9, 9 }));
    }

    [Fact]
    public void Entry_keys_follow_the_file_and_stay_safe_as_file_names()
    {
        var id = Guid.NewGuid().ToString("N");
        var when = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var entry = new ItemEntry("models/chair.fbx", false, 1234, when, null);

        var key = ModelThumbnailKeys.ForEntry(id, entry);
        Assert.StartsWith(id + "-", key);
        Assert.True(VaultPaths.IsValidThumbKey(key));
        Assert.Equal(key, ModelThumbnailKeys.ForEntry(id, entry with { }));
        Assert.NotEqual(key, ModelThumbnailKeys.ForEntry(id, entry with { SizeBytes = 1235 }));
        Assert.NotEqual(key, ModelThumbnailKeys.ForEntry(id, entry with { Path = "models/table.fbx" }));
        Assert.True(VaultPaths.IsValidThumbKey(ModelThumbnailKeys.ForItem(id)));
        Assert.Throws<ArgumentException>(() => ModelThumbnailKeys.ForItem("../evil"));
    }

    [Theory]
    [InlineData("..\\..\\x")]
    [InlineData("0123456789abcdef0123456789abcdef-../../../../x")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF")]
    [InlineData("0123456789abcdef0123456789abcdef-0123456789ABCDEF")]
    public void Unsafe_thumbnail_keys_are_refused(string key)
    {
        Assert.False(VaultPaths.IsValidThumbKey(key));
        var paths = new VaultPaths(Path.Combine(Path.GetTempPath(), "never-created"));
        Assert.Throws<UnsafePathException>(() => paths.ThumbViewFile(key));
        Assert.Throws<UnsafePathException>(() => paths.ModelThumbFile(key));
    }

    [Fact]
    public void Deleting_an_item_removes_its_model_pictures_only()
    {
        using var env = new TestEnv();
        var paths = env.Vault.Paths;
        var id = Guid.NewGuid().ToString("N");
        var other = Guid.NewGuid().ToString("N");
        var entryKey = ModelThumbnailKeys.ForEntry(id, new ItemEntry("a.glb", false, 10, null, null));
        File.WriteAllBytes(paths.ModelThumbFile(id), [1]);
        File.WriteAllBytes(paths.ThumbViewFile(entryKey), [1]);
        File.WriteAllBytes(paths.ThumbViewFile(id, madeByBlender: true), [1]);
        File.WriteAllBytes(paths.ModelThumbFile(other), [1]);

        ModelThumbnailKeys.DeleteAllFor(paths, id);

        Assert.False(File.Exists(paths.ModelThumbFile(id)));
        Assert.False(File.Exists(paths.ThumbViewFile(entryKey)));
        Assert.False(File.Exists(paths.ThumbViewFile(id, madeByBlender: true)));
        Assert.True(File.Exists(paths.ModelThumbFile(other)));
    }

    [Theory]
    [InlineData("glb", 10, true)]
    [InlineData("fbx", 0, false)]
    [InlineData("blend", 3L * 1024 * 1024 * 1024, true)]
    [InlineData("obj", 600L * 1024 * 1024, false)]
    [InlineData("png", 10, false)]
    public void Which_3D_files_get_a_picture(string extension, long size, bool expected) =>
        Assert.Equal(expected, ModelThumbnailPolicy.IsCandidate(extension, size));
}
