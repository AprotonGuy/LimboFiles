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
    string? IndexError = null,
    bool IsFavorite = false)
{
    public bool IsBrowsable => Kind is ItemKind.Folder or ItemKind.Linked || IsArchive || IsLinkedArchive;

    /// <summary>A zip/7z/rar… shown from e.g. Downloads. Opening it takes a copy of just that archive into LIMBOFILES first.</summary>
    public bool IsLinkedArchive => Kind == ItemKind.LinkedFile && Category == FileCategory.Archive;

    /// <summary>Shown from a folder on the PC (e.g. Downloads) where it is — not stored in LIMBOFILES.</summary>
    public bool IsLinked => Kind is ItemKind.Linked or ItemKind.LinkedFile;

    /// <summary>Bytes LIMBOFILES itself uses for this item (nothing for linked files and folders).</summary>
    public long TotalStoredBytes => IsLinked ? 0 : SizeBytes + ExtractedBytes;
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
