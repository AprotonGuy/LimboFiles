using LimboFiles.Core.Code;

namespace LimboFiles.App.Services;

/// <summary>A text/code file decoded for the read-only code view (details panel or Preview window).</summary>
public sealed record CodePreview(string Text, CodeLanguage Language, string EncodingName, int LineCount, bool Truncated, bool IsBinary)
{
    /// <summary>The details panel only needs the start of a file.</summary>
    public const long PanelBytes = 256 * 1024;
    public const int PanelLines = 300;

    /// <summary>"HTML · 16 lines · UTF-8" (or "first 300 lines" when cut short).</summary>
    public string Header => IsBinary
        ? "Not a text file"
        : $"{Language.Name} · {(Truncated ? $"first {LineCount:N0} lines" : LineCount == 1 ? "1 line" : $"{LineCount:N0} lines")} · {EncodingName}";

    public static CodePreview FromText(CodeText text, string extension) =>
        new(text.Text, CodeFormats.LanguageOf(extension) ?? new CodeLanguage("Text", CodeFamily.Plain),
            text.EncodingName, text.LineCount, text.Truncated, text.IsBinary);

    public static CodePreview FromFile(string path, string extension, long maxBytes = CodeFormats.MaxPreviewBytes, int maxLines = int.MaxValue) =>
        FromText(CodeText.ReadFile(path, maxBytes, maxLines), extension);

    public static CodePreview FromBytes(byte[] data, string extension, long maxBytes = CodeFormats.MaxPreviewBytes, int maxLines = int.MaxValue) =>
        FromText(CodeText.Decode(data.AsSpan(0, (int)Math.Min(data.Length, maxBytes)), data.Length, maxLines), extension);
}
