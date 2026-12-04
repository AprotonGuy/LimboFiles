namespace LimboFiles.Core.Model;

/// <summary>One file or folder held in LIMBOFILES. <see cref="Id"/> is also the name of its vault folder.</summary>
public sealed record VaultItem(
    string Id,
    string OriginalName,
    string Extension,
    FileCategory Category,
    long SizeBytes,
    string? Sha256,
    DateTime ImportedAtUtc,
    ItemState State,
    bool IsArchive,
    ExtractState ExtractState,
    long ExtractedBytes,
    ThumbState ThumbState,
    string? LastSavedTo,
    DateTime? LastSavedAtUtc,
    ItemKind Kind = ItemKind.File,
    bool IsPinned = false,
    string? SourcePath = null,
    IndexState IndexState = IndexState.None,
    string? IndexError = null)
{
    public bool IsBrowsable => Kind == ItemKind.Folder || IsArchive;
    public long TotalStoredBytes => SizeBytes + ExtractedBytes;
}

/// <summary>
/// One file or sub-folder inside a folder or archive item. <see cref="Path"/> is the safe relative path
/// ("/" separated); <see cref="SourceKey"/> is the raw name inside the archive.
/// </summary>
public sealed record ItemEntry(
    string Path,
    bool IsDirectory,
    long SizeBytes,
    DateTime? ModifiedUtc,
    string? Sha256,
    string? SourceKey = null,
    long PackedBytes = 0,
    string? RejectedReason = null,
    string? ExtractedPath = null)
{
    public string Name => Path[(Path.LastIndexOf('/') + 1)..];
    public bool IsBlocked => RejectedReason is not null;
    public bool IsExtracted => ExtractedPath is not null;
}

public sealed record EntryStats(int Files, int Folders);

public sealed record OperationRecord(
    long Id,
    string? ItemId,
    OperationKind Kind,
    OperationState State,
    DateTime StartedUtc,
    string? Detail);
