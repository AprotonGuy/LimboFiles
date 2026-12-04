namespace LimboFiles.Core.Workspace;

/// <summary>What gets copied into the workspace.</summary>
public enum WorkspaceScope
{
    /// <summary>Only the file itself.</summary>
    SingleFile = 0,
    /// <summary>The whole folder or archive, so textures and linked files keep their relative paths.</summary>
    WholeItem = 1,
}

public enum SessionKind { OpenWith = 0, DragOut = 1 }

/// <summary>Stored as an integer — never renumber.</summary>
public enum SessionFileStatus { Unchanged = 0, Modified = 1, New = 2, Missing = 3, ImportedBack = 4 }

public sealed record WorkspaceSession(
    string Id,
    string ItemId,
    string? EntryPath,
    string DisplayName,
    string MainRelativePath,
    WorkspaceScope Scope,
    SessionKind Kind,
    string? AppPath,
    string? AppName,
    int? ProcessId,
    DateTime StartedUtc,
    DateTime? LastScanUtc);

public sealed record SessionFile(
    string RelativePath,
    string? BaselineSha256,
    long BaselineSize,
    long SeenSize,
    DateTime? SeenModifiedUtc,
    SessionFileStatus Status);

public sealed record SessionScan(int Unchanged, int Modified, int New, int Missing)
{
    public int Changed => Modified + New;
    public bool HasChanges => Modified + New + Missing > 0;
}

public sealed record AppPreference(string Extension, string AppPath, string AppName);

/// <summary>An app the user marked as favourite; <see cref="Order"/> decides its place and its Ctrl+number.</summary>
public sealed record FavouriteApp(string AppPath, string AppName, int Order);
