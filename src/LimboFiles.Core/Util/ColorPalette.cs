namespace LimboFiles.Core.Util;

/// <summary>
/// Finds the main colours of an image (the colour strip under the preview). Works on raw BGRA pixels so it
/// needs no UI code: colours are grouped into buckets, the busiest buckets win, and colours that look almost
/// the same as one already picked are skipped so the strip shows different colours.
/// </summary>
public static class ColorPalette
{
    public readonly record struct Rgb(byte R, byte G, byte B)
    {
        public string Hex => $"#{R:X2}{G:X2}{B:X2}";
    }

    /// <param name="bgra">Pixels, 4 bytes each (blue, green, red, alpha).</param>
    /// <param name="maxColours">How many colours to return at most.</param>
    /// <param name="minDistance">Colours closer than this (0–441, straight-line RGB distance) count as the same.</param>
    public static IReadOnlyList<Rgb> Extract(ReadOnlySpan<byte> bgra, int maxColours = 5, double minDistance = 40)
    {
        if (maxColours <= 0 || bgra.Length < 4) return [];

        // 5 bits per channel = 32 768 buckets; each keeps a running sum so the result is the bucket's average colour.
        var counts = new Dictionary<int, (int N, long R, long G, long B)>();
        for (var i = 0; i + 3 < bgra.Length; i += 4)
        {
            if (bgra[i + 3] < 128) continue; // ignore (mostly) transparent pixels
            int b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
            var key = (r >> 3) << 10 | (g >> 3) << 5 | (b >> 3);
            counts.TryGetValue(key, out var c);
            counts[key] = (c.N + 1, c.R + r, c.G + g, c.B + b);
        }

        var picked = new List<Rgb>();
        foreach (var bucket in counts.Values.OrderByDescending(c => c.N))
        {
            var colour = new Rgb((byte)(bucket.R / bucket.N), (byte)(bucket.G / bucket.N), (byte)(bucket.B / bucket.N));
            if (picked.Any(p => Distance(p, colour) < minDistance)) continue;
            picked.Add(colour);
            if (picked.Count == maxColours) break;
        }
        return picked;
    }

    private static double Distance(Rgb a, Rgb b)
    {
        double dr = a.R - b.R, dg = a.G - b.G, db = a.B - b.B;
        return Math.Sqrt(dr * dr + dg * dg + db * db);
    }
}
