namespace LimboFiles.Core.Model;

/// <summary>Sidebar category. Stored as an integer in the database — never renumber.</summary>
public enum FileCategory
{
    Other = 0,
    Image = 1,
    Archive = 2,
    Document = 3,
    Video = 4,
    Model3D = 5,
    Vector = 6,
    /// <summary>HTML, CSS, scripts, JSON, XML and other source code (schema v7).</summary>
    Code = 7,
}

/// <summary>What an item is on disk. Stored as an integer — never renumber.</summary>
public enum ItemKind
{
    File = 0,
    /// <summary>An imported folder, kept as one item with its structure.</summary>
    Folder = 1,
    /// <summary>A folder on the PC shown directly (e.g. Downloads) — nothing copied, never stored in the database.</summary>
    Linked = 2,
    /// <summary>A file in such a folder, listed in the library where it is — nothing copied, never stored in the database.</summary>
    LinkedFile = 3,
}

/// <summary>Lifecycle of a vault item. Stored as an integer — never renumber.</summary>
public enum ItemState
{
    /// <summary>Copy in progress. Seen at startup only if LIMBOFILES was interrupted.</summary>
    Importing = 0,
    Ready = 1,
    /// <summary>Delete started but not finished (e.g. a file was locked). Retried at startup.</summary>
    Deleting = 2,
    /// <summary>The database knows the item but its file is missing.</summary>
    Error = 3,
}

public enum ExtractState { None = 0, Extracting = 1, Extracted = 2, Failed = 3 }

/// <summary>Whether an archive's file list has been read into the database.</summary>
public enum IndexState { None = 0, Indexed = 1, Failed = 2 }

public enum ThumbState { None = 0, Ready = 1, Unsupported = 2, Failed = 3 }

public enum ImportMode
{
    /// <summary>Copy into LIMBOFILES; the original stays where it is.</summary>
    Copy,
    /// <summary>Copy into LIMBOFILES, verify, then remove the original.</summary>
    Move,
}

public enum OperationKind { Import = 0, Extract = 1, Delete = 2, Export = 3, Rename = 4, Replace = 5 }

public enum OperationState { Running = 0, Done = 1, Failed = 2 }
