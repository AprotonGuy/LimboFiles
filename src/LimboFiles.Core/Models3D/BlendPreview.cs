using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace LimboFiles.Core.Models3D;

/// <summary>
/// The preview picture Blender saved inside a .blend file: RGBA bytes, rows top to bottom. <c>BlenderVersion</c> is
/// the version that saved the file (279 = 2.79, 405 = 4.5, 502 = 5.2; 0 when unknown).
/// </summary>
public sealed record BlendThumbnail(int Width, int Height, byte[] Rgba, int BlenderVersion = 0)
{
    /// <summary>
    /// Before 2.80 Blender saved a shot of the 3D viewport (grid, selection outlines); 2.80+ saves either a render
    /// through the scene camera (square, fine) or, without a camera, a small shot of the whole window (wide).
    /// </summary>
    public bool IsProperPreview => Width == Height && BlenderVersion >= 280;
}

/// <summary>
/// Reads the small preview picture Blender stores in a .blend file when it saves (the "TEST" block near the start).
/// No Blender needed and nothing is executed: only the file header and the first blocks are read.
/// Handles the classic header ("BLENDER-v405"), the Blender 5 header ("BLENDER17-01v0502"), and gzip- (old)
/// or Zstandard-compressed (Blender 3.0+) files.
/// </summary>
public static class BlendPreview
{
    /// <summary>Blender writes 128×128 (older) to 256×256 previews; anything far bigger is not a preview.</summary>
    public const int MaxSide = 1024;

    /// <summary>The preview block comes right after the render info; stop looking after this many blocks or bytes.</summary>
    private const int MaxBlocksToScan = 64;
    private const long MaxBytesToScan = 64L * 1024 * 1024;

    private static readonly byte[] GzipMagic = [0x1F, 0x8B];
    private static readonly byte[] ZstdMagic = [0x28, 0xB5, 0x2F, 0xFD];

    public static BlendThumbnail? Read(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);
        return Read(file);
    }

    public static BlendThumbnail? Read(byte[] data)
    {
        using var memory = new MemoryStream(data, writable: false);
        return Read(memory);
    }

    /// <summary>Null when the file has no preview, isn't a .blend, or is damaged. Never throws for bad data.</summary>
    public static BlendThumbnail? Read(Stream input)
    {
        try
        {
            var start = new byte[4];
            var got = ReadUpTo(input, start, 4);
            if (got < 4) return null;
            var head = new PrefixedStream(start, input);
            if (start.AsSpan(0, 2).SequenceEqual(GzipMagic))
            {
                using var gzip = new GZipStream(head, CompressionMode.Decompress, leaveOpen: true);
                return ReadBlend(gzip);
            }
            if (start.AsSpan().SequenceEqual(ZstdMagic))
            {
                using var zstd = new SharpCompress.Compressors.ZStandard.DecompressionStream(head);
                return ReadBlend(zstd);
            }
            return ReadBlend(head);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException or ArgumentException
                                       or InvalidOperationException or NotSupportedException or OverflowException)
        {
            return null;
        }
        catch (Exception ex) when (ex.GetType().Name.Contains("Zstd", StringComparison.Ordinal))
        {
            return null; // damaged compressed data
        }
    }

    private static BlendThumbnail? ReadBlend(Stream stream)
    {
        var magic = new byte[7];
        if (ReadUpTo(stream, magic, 7) < 7 || Encoding.ASCII.GetString(magic) != "BLENDER") return null;

        int pointerSize;
        bool littleEndian;
        int version;
        bool largeHeads; // Blender 5 file format: 64-bit block lengths
        var next = new byte[1];
        if (ReadUpTo(stream, next, 1) < 1) return null;
        if (next[0] is (byte)'-' or (byte)'_')
        {
            // Classic: "BLENDER" + pointer size ('-' = 8, '_' = 4) + endianness ('v' little, 'V' big) + "405"
            var rest = new byte[4];
            if (ReadUpTo(stream, rest, 4) < 4) return null;
            pointerSize = next[0] == '-' ? 8 : 4;
            littleEndian = rest[0] == 'v';
            if (rest[0] is not ((byte)'v' or (byte)'V')) return null;
            version = int.TryParse(Encoding.ASCII.GetString(rest, 1, 3), out var v) ? v : 0;
            largeHeads = false;
        }
        else if (next[0] is >= (byte)'0' and <= (byte)'9')
        {
            // Blender 5: "BLENDER" + header size ("17") + '-' + format version ("01") + endianness + version ("0502")
            var sizeDigit = new byte[1];
            if (ReadUpTo(stream, sizeDigit, 1) < 1) return null;
            if (!int.TryParse(Encoding.ASCII.GetString([next[0], sizeDigit[0]]), out var headerSize) || headerSize is < 17 or > 64) return null;
            var rest = new byte[headerSize - 9];
            if (ReadUpTo(stream, rest, rest.Length) < rest.Length) return null;
            if (rest[0] != '-' || !int.TryParse(Encoding.ASCII.GetString(rest, 1, 2), out var formatVersion) || formatVersion != 1) return null;
            if (rest[3] is not ((byte)'v' or (byte)'V')) return null;
            littleEndian = rest[3] == 'v';
            version = rest.Length >= 8 && int.TryParse(Encoding.ASCII.GetString(rest, 4, 4), out var v) ? v : 0;
            pointerSize = 8;
            largeHeads = true;
        }
        else
        {
            return null;
        }

        var headSize = largeHeads ? 32 : 16 + pointerSize; // code, len, old pointer, SDNA index, count
        var block = new byte[headSize];
        long scanned = 0;
        for (var i = 0; i < MaxBlocksToScan; i++)
        {
            if (ReadUpTo(stream, block, headSize) < headSize) return null;
            var code = Encoding.ASCII.GetString(block, 0, 4);
            long length = largeHeads ? Int64(block.AsSpan(16, 8), littleEndian) : Int32(block.AsSpan(4, 4), littleEndian);
            if (length < 0 || length > MaxBytesToScan) return null;
            if (code == "TEST") return ReadPicture(stream, length, littleEndian) is { } picture ? picture with { BlenderVersion = version } : null;
            if (code is "ENDB" or "DNA1") return null; // past the place where the preview would be
            scanned += headSize + length;
            if (scanned > MaxBytesToScan) return null;
            Skip(stream, length);
        }
        return null;
    }

    private static BlendThumbnail? ReadPicture(Stream stream, long length, bool littleEndian)
    {
        if (length < 8) return null;
        var size = new byte[8];
        if (ReadUpTo(stream, size, 8) < 8) return null;
        var width = Int32(size.AsSpan(0, 4), littleEndian);
        var height = Int32(size.AsSpan(4, 4), littleEndian);
        if (width is < 1 or > MaxSide || height is < 1 or > MaxSide) return null;
        var bytes = (long)width * height * 4;
        if (length < 8 + bytes) return null;
        var pixels = new byte[bytes];
        if (ReadUpTo(stream, pixels, pixels.Length) < pixels.Length) return null;

        // Blender stores the rows bottom-up (like OpenGL); flip them for normal images.
        var stride = width * 4;
        var flipped = new byte[pixels.Length];
        for (var row = 0; row < height; row++)
            Buffer.BlockCopy(pixels, row * stride, flipped, (height - 1 - row) * stride, stride);
        return new BlendThumbnail(width, height, flipped);
    }

    private static int Int32(ReadOnlySpan<byte> bytes, bool littleEndian) =>
        littleEndian ? BinaryPrimitives.ReadInt32LittleEndian(bytes) : BinaryPrimitives.ReadInt32BigEndian(bytes);

    private static long Int64(ReadOnlySpan<byte> bytes, bool littleEndian) =>
        littleEndian ? BinaryPrimitives.ReadInt64LittleEndian(bytes) : BinaryPrimitives.ReadInt64BigEndian(bytes);

    private static int ReadUpTo(Stream stream, byte[] buffer, int count)
    {
        var total = 0;
        while (total < count)
        {
            var read = stream.Read(buffer, total, count - total);
            if (read == 0) break;
            total += read;
        }
        return total;
    }

    private static void Skip(Stream stream, long count)
    {
        if (stream.CanSeek)
        {
            stream.Seek(count, SeekOrigin.Current);
            return;
        }
        var buffer = new byte[81920];
        while (count > 0)
        {
            var read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, count));
            if (read == 0) throw new EndOfStreamException();
            count -= read;
        }
    }

    /// <summary>The bytes already read to recognise the file type, followed by the rest of the stream.</summary>
    private sealed class PrefixedStream(byte[] prefix, Stream inner) : Stream
    {
        private int _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_position < prefix.Length)
            {
                var n = Math.Min(count, prefix.Length - _position);
                Buffer.BlockCopy(prefix, _position, buffer, offset, n);
                _position += n;
                return n;
            }
            return inner.Read(buffer, offset, count);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
