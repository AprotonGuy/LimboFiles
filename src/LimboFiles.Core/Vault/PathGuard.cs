namespace LimboFiles.Core.Vault;

public sealed class UnsafePathException(string message) : IOException(message);

/// <summary>
/// The single gate every LIMBOFILES write/delete goes through. A path passes only when it
/// resolves strictly inside the given root and no existing segment between the root and
/// the target is a reparse point (junction/symlink) that could redirect outside it.
/// </summary>
public static class PathGuard
{
    public static string EnsureInside(string root, string candidate)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));

        if (!full.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new UnsafePathException($"Refused: '{candidate}' is not inside '{fullRoot}'.");

        var relative = full[(fullRoot.Length + 1)..];
        var current = fullRoot;
        foreach (var segment in relative.Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, segment);
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(current);
            }
            catch (FileNotFoundException) { break; }
            catch (DirectoryNotFoundException) { break; }

            if (attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new UnsafePathException($"Refused: '{current}' is a link and could point outside LIMBOFILES.");
        }

        return full;
    }
}
