namespace LimboFiles.Core.Archives;

/// <summary>
/// Turns a raw path stored inside an archive into a safe relative path, or explains why it is refused.
/// Defends against Zip Slip / path traversal ("../"), absolute and UNC paths, drive letters,
/// alternate data streams (":"), reserved Windows device names, and names Windows would silently alter.
/// Every path that passes still goes through <c>PathGuard</c> before anything is written.
/// </summary>
public static class ArchiveEntrySanitizer
{
    private static readonly char[] InvalidChars = ['<', '>', '"', '|', '?', '*'];

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    public readonly record struct Result(string? Path, string? RejectedReason)
    {
        public bool IsSafe => Path is not null;
    }

    public static Result Sanitize(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return Reject("The entry has no name.");

        var normalized = key.Replace('\\', '/');
        if (normalized.Contains('\0')) return Reject("The name contains invalid characters.");
        if (normalized.StartsWith('/')) return Reject("Absolute or network path (would write outside LIMBOFILES).");
        if (normalized.Length >= 2 && normalized[1] == ':') return Reject("Drive-letter path (would write outside LIMBOFILES).");
        if (normalized.Contains(':')) return Reject("The name contains ':' (hidden data stream or drive).");

        var parts = new List<string>();
        foreach (var part in normalized.Split('/'))
        {
            if (part.Length == 0 || part == ".") continue;
            if (part == "..") return Reject("Path traversal (\"..\") — would write outside the archive folder.");
            if (part.IndexOfAny(InvalidChars) >= 0 || part.Any(char.IsControl)) return Reject("The name contains characters Windows doesn't allow.");
            if (part.EndsWith('.') || part.EndsWith(' ')) return Reject("The name ends with a dot or space (Windows would change it).");
            if (ReservedNames.Contains(part.Split('.')[0].TrimEnd())) return Reject($"\"{part}\" is a reserved Windows device name.");
            if (part.Length > 255) return Reject("A name in the path is longer than 255 characters.");
            parts.Add(part);
        }

        return parts.Count == 0 ? Reject("The entry has no name.") : new Result(string.Join('/', parts), null);
    }

    /// <summary>"name (2).ext" — used when two entries would land on the same path.</summary>
    public static string WithSuffix(string path, int number)
    {
        var slash = path.LastIndexOf('/');
        var folder = slash >= 0 ? path[..(slash + 1)] : "";
        var name = path[(slash + 1)..];
        var dot = name.LastIndexOf('.');
        return dot > 0
            ? $"{folder}{name[..dot]} ({number}){name[dot..]}"
            : $"{folder}{name} ({number})";
    }

    private static Result Reject(string reason) => new(null, reason);
}
