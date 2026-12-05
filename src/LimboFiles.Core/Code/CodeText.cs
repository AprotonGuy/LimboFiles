using System.Text;

namespace LimboFiles.Core.Code;

/// <summary>A text file decoded for the read-only preview.</summary>
/// <param name="Text">The text (possibly cut short, see <paramref name="Truncated"/>), with line breaks as in the file.</param>
/// <param name="EncodingName">Shown to the user, e.g. "UTF-8".</param>
/// <param name="LineCount">Lines in <paramref name="Text"/>.</param>
/// <param name="Truncated">True when only the start of the file was read.</param>
/// <param name="IsBinary">True when the file is not text at all (then <paramref name="Text"/> is empty).</param>
public sealed record CodeText(string Text, string EncodingName, int LineCount, bool Truncated, bool IsBinary)
{
    public static readonly CodeText Binary = new("", "", 0, false, true);

    static CodeText() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>
    /// Decodes up to <paramref name="maxBytes"/> of <paramref name="data"/> and keeps at most <paramref name="maxLines"/> lines.
    /// Byte order marks win; otherwise strict UTF-8, falling back to Windows-1252 (old Western files).
    /// A NUL byte in the first 8 KB means the file is binary and is not shown as text.
    /// </summary>
    public static CodeText Decode(ReadOnlySpan<byte> data, long fullLength, int maxLines = int.MaxValue)
    {
        var bomLength = 0;
        Encoding? encoding = null;
        string name;
        if (data.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) { encoding = new UTF8Encoding(false); bomLength = 3; name = "UTF-8 (BOM)"; }
        else if (data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) { encoding = Encoding.Unicode; bomLength = 2; name = "UTF-16 LE"; }
        else if (data.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) { encoding = Encoding.BigEndianUnicode; bomLength = 2; name = "UTF-16 BE"; }
        else name = "UTF-8";

        var body = data[bomLength..];
        if (encoding is null)
        {
            if (body[..Math.Min(body.Length, 8192)].Contains((byte)0)) return Binary;
            // A cut-off read may end in the middle of a multi-byte character: drop that partial character.
            if (fullLength > data.Length) body = TrimPartialUtf8(body);
            try
            {
                encoding = new UTF8Encoding(false, throwOnInvalidBytes: true);
                return Finish(encoding.GetString(body), name, fullLength > data.Length, maxLines);
            }
            catch (DecoderFallbackException)
            {
                encoding = Encoding.GetEncoding(1252);
                name = "Windows-1252";
            }
        }
        return Finish(encoding.GetString(body), name, fullLength > data.Length, maxLines);
    }

    /// <summary>Reads the start of a file (at most <paramref name="maxBytes"/>).</summary>
    public static CodeText ReadFile(string path, long maxBytes, int maxLines = int.MaxValue)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var length = stream.Length;
        var buffer = new byte[(int)Math.Min(length, maxBytes)];
        stream.ReadExactly(buffer);
        return Decode(buffer, length, maxLines);
    }

    private static CodeText Finish(string text, string encodingName, bool truncated, int maxLines)
    {
        var lines = 1;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\n') continue;
            if (lines == maxLines)
            {
                text = text[..i].TrimEnd('\r');
                truncated = true;
                break;
            }
            lines++;
        }
        if (text.Length == 0) lines = 0;
        return new CodeText(text, encodingName, lines, truncated, false);
    }

    private static ReadOnlySpan<byte> TrimPartialUtf8(ReadOnlySpan<byte> bytes)
    {
        // Walk back over at most 3 continuation bytes to the lead byte of the last character.
        for (var back = 1; back <= Math.Min(4, bytes.Length); back++)
        {
            var b = bytes[^back];
            if ((b & 0xC0) == 0x80) continue; // continuation byte
            var needed = b >= 0xF0 ? 4 : b >= 0xE0 ? 3 : b >= 0xC0 ? 2 : 1;
            return needed > back ? bytes[..^back] : bytes;
        }
        return bytes;
    }
}
