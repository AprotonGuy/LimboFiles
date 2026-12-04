namespace LimboFiles.Core.Archives;

/// <summary>Protection against archive bombs and runaway extractions. Adjustable for tests (and later in Settings).</summary>
public sealed record ArchiveLimits
{
    /// <summary>Archives listing more entries than this are refused.</summary>
    public int MaxEntries { get; init; } = 200_000;

    /// <summary>Upper bound for everything extracted from one archive, measured on real bytes written.</summary>
    public long MaxTotalBytes { get; init; } = 100L * 1024 * 1024 * 1024;

    /// <summary>Entries bigger than this AND compressed more than <see cref="MaxCompressionRatio"/> are blocked.</summary>
    public long SuspiciousSizeBytes { get; init; } = 50L * 1024 * 1024;

    public double MaxCompressionRatio { get; init; } = 1000;

    /// <summary>The UI asks for confirmation before extracting more than this.</summary>
    public long WarnTotalBytes { get; init; } = 2L * 1024 * 1024 * 1024;

    /// <summary>Single entries whose size the archive doesn't state are capped at this.</summary>
    public long MaxUnknownEntryBytes { get; init; } = 8L * 1024 * 1024 * 1024;

    /// <summary>Images previewed straight from an archive are read into memory up to this size.</summary>
    public long MaxPreviewBytes { get; init; } = 128L * 1024 * 1024;
}
