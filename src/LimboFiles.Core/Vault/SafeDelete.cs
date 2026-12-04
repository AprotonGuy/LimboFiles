namespace LimboFiles.Core.Vault;

/// <summary>
/// Deletes inside LIMBOFILES only. Every target is checked by <see cref="PathGuard"/>; links found
/// while walking a tree are removed as links and never followed.
/// </summary>
public static class SafeDelete
{
    private static readonly int[] RetryDelaysMs = [150, 400, 1000];

    public static void DeleteDirectoryTree(string directory, string mustBeInside)
    {
        var full = PathGuard.EnsureInside(mustBeInside, directory);
        if (!Directory.Exists(full)) return;
        WithRetry(() => DeleteTreeCore(full));
    }

    public static void DeleteFile(string file, string mustBeInside)
    {
        var full = PathGuard.EnsureInside(mustBeInside, file);
        if (!File.Exists(full)) return;
        WithRetry(() =>
        {
            var attributes = File.GetAttributes(full);
            if (attributes.HasFlag(FileAttributes.ReadOnly))
                File.SetAttributes(full, attributes & ~FileAttributes.ReadOnly);
            File.Delete(full);
        });
    }

    private static void DeleteTreeCore(string directory)
    {
        if (!Directory.Exists(directory)) return;

        if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
        {
            Directory.Delete(directory, recursive: false); // removes the link itself, not its target
            return;
        }

        var options = new EnumerationOptions
        {
            AttributesToSkip = 0,
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
        };
        foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos("*", options))
        {
            if (entry is DirectoryInfo subDirectory)
            {
                DeleteTreeCore(subDirectory.FullName);
            }
            else
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReadOnly))
                    entry.Attributes &= ~FileAttributes.ReadOnly;
                entry.Delete();
            }
        }

        Directory.Delete(directory, recursive: false);
    }

    /// <summary>Antivirus scanners and indexers briefly lock new files; retry a few times.</summary>
    private static void WithRetry(Action action)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       && ex is not UnsafePathException
                                       && attempt < RetryDelaysMs.Length)
            {
                Thread.Sleep(RetryDelaysMs[attempt]);
            }
        }
    }
}
