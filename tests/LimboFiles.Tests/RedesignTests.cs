using LimboFiles.Core.Settings;
using LimboFiles.Core.Util;
using Xunit;

namespace LimboFiles.Tests;

/// <summary>v0.3.0 redesign: the colour strip under the preview and the tile-size slider.</summary>
public class RedesignTests
{
    private static byte[] Pixels(params (byte R, byte G, byte B, byte A, int Count)[] runs)
    {
        var list = new List<byte>();
        foreach (var (r, g, b, a, count) in runs)
            for (var i = 0; i < count; i++) list.AddRange([b, g, r, a]);
        return [.. list];
    }

    [Fact]
    public void Palette_lists_the_most_used_colours_first()
    {
        var pixels = Pixels((200, 30, 30, 255, 50), (20, 20, 200, 255, 120), (240, 240, 240, 255, 10));
        var colours = ColorPalette.Extract(pixels);
        Assert.Equal(3, colours.Count);
        Assert.Equal("#1414C8", colours[0].Hex); // blue: most pixels
        Assert.Equal("#C81E1E", colours[1].Hex);
        Assert.Equal("#F0F0F0", colours[2].Hex);
    }

    [Fact]
    public void Palette_skips_near_duplicates_and_transparent_pixels()
    {
        var pixels = Pixels((100, 100, 100, 255, 40), (104, 102, 100, 255, 30), (0, 255, 0, 0, 500), (250, 200, 0, 255, 5));
        var colours = ColorPalette.Extract(pixels);
        Assert.Equal(2, colours.Count); // the two greys count as one; the transparent green is ignored
        Assert.DoesNotContain(colours, c => c.G == 255 && c.R == 0);
    }

    [Fact]
    public void Palette_returns_at_most_the_asked_number()
    {
        var runs = Enumerable.Range(0, 10).Select(i => ((byte)(i * 25), (byte)(255 - i * 25), (byte)(i % 2 * 200), (byte)255, 10 + i)).ToArray();
        Assert.Equal(5, ColorPalette.Extract(Pixels(runs)).Count);
        Assert.Empty(ColorPalette.Extract([]));
    }

    [Fact]
    public void Tile_size_is_saved_and_kept_within_the_slider_range()
    {
        var root = Path.Combine(Path.GetTempPath(), "limbo-redesign-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new LimboFiles.Core.Vault.VaultPaths(root);
            var store = new SettingsStore(paths, LimboFiles.Core.Logging.NullLog.Instance);
            Assert.Equal(LimboSettings.DefaultTileSize, store.Load().TileSize);

            store.Save(new LimboSettings { TileSize = 240 });
            Assert.Equal(240, store.Load().TileSize);

            store.Save(new LimboSettings { TileSize = 5000 });
            Assert.Equal(LimboSettings.MaxTileSize, store.Load().TileSize);

            store.Save(new LimboSettings { TileSize = 10 });
            Assert.Equal(LimboSettings.MinTileSize, store.Load().TileSize);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
