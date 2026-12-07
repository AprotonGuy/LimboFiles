namespace LimboFiles.Core.Util;

/// <summary>Checks a new file or folder name the way Windows Explorer would accept it.</summary>
public static class FileNames
{
    private static readonly char[] Invalid = Path.GetInvalidFileNameChars();

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>Null when the name can be used; otherwise a short explanation for the user.</summary>
    public static string? Problem(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "The name can't be empty.";
        if (name.IndexOfAny(Invalid) >= 0) return "A name can't contain any of these characters: \\ / : * ? \" < > |";
        if (name is "." or "..") return "That name isn't allowed.";
        if (name.EndsWith('.') || name.EndsWith(' ')) return "A name can't end with a dot or a space.";
        if (name.StartsWith(' ')) return "A name can't start with a space.";
        if (Reserved.Contains(Path.GetFileNameWithoutExtension(name).TrimEnd())) return $"Windows reserves the name “{name}”.";
        if (name.Length > 255) return "The name is too long (255 characters at most).";
        return null;
    }
}
