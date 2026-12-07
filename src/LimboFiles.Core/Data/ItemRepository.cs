using LimboFiles.Core.Model;
using Microsoft.Data.Sqlite;
using static LimboFiles.Core.Data.DbValues;

namespace LimboFiles.Core.Data;

public sealed class ItemRepository(LimboDatabase db)
{
    private const string Columns =
        "id, original_name, extension, category, size_bytes, sha256, imported_at_utc, state, " +
        "is_archive, extract_state, extracted_bytes, thumb_state, last_saved_to, last_saved_at_utc, " +
        "kind, pinned, source_path, index_state, index_error, favorite";

    private const string EntryColumns =
        "entry_path, is_directory, size_bytes, modified_utc, sha256, source_key, compressed_bytes, rejected_reason, extracted_rel_path";

    public void Insert(VaultItem item)
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            INSERT INTO items ({Columns})
            VALUES ($id, $name, $ext, $cat, $size, $sha, $imported, $state,
                    $archive, $extract, $extracted, $thumb, $savedTo, $savedAt,
                    $kind, $pinned, $source, $indexState, $indexError, $favorite)
            """;
        Add(command, "$id", item.Id);
        Add(command, "$name", item.OriginalName);
        Add(command, "$ext", item.Extension);
        Add(command, "$cat", (int)item.Category);
        Add(command, "$size", item.SizeBytes);
        Add(command, "$sha", item.Sha256);
        Add(command, "$imported", ToDb(item.ImportedAtUtc));
        Add(command, "$state", (int)item.State);
        Add(command, "$archive", item.IsArchive ? 1 : 0);
        Add(command, "$extract", (int)item.ExtractState);
        Add(command, "$extracted", item.ExtractedBytes);
        Add(command, "$thumb", (int)item.ThumbState);
        Add(command, "$savedTo", item.LastSavedTo);
        Add(command, "$savedAt", ToDb(item.LastSavedAtUtc));
        Add(command, "$kind", (int)item.Kind);
        Add(command, "$pinned", item.IsPinned ? 1 : 0);
        Add(command, "$source", item.SourcePath);
        Add(command, "$indexState", (int)item.IndexState);
        Add(command, "$indexError", item.IndexError);
        Add(command, "$favorite", item.IsFavorite ? 1 : 0);
        command.ExecuteNonQuery();
    }

    public void MarkReady(string id, long sizeBytes, string? sha256)
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE items SET state = $state, size_bytes = $size, sha256 = $sha WHERE id = $id";
        Add(command, "$state", (int)ItemState.Ready);
        Add(command, "$size", sizeBytes);
        Add(command, "$sha", sha256);
        Add(command, "$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>New name (and the extension/category that follow from it) after the stored file was renamed.</summary>
    public void Rename(string id, string name, string extension, FileCategory category)
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE items SET original_name = $name, extension = $ext, category = $cat WHERE id = $id";
        Add(command, "$name", name);
        Add(command, "$ext", extension);
        Add(command, "$cat", (int)category);
        Add(command, "$id", id);
        command.ExecuteNonQuery();
    }

    public void SetState(string id, ItemState state) => SetInt(id, "state", (int)state);

    public void SetThumbState(string id, ThumbState state) => SetInt(id, "thumb_state", (int)state);

    public void SetPinned(string id, bool pinned) => SetInt(id, "pinned", pinned ? 1 : 0);

    public void SetFavorite(string id, bool favorite) => SetInt(id, "favorite", favorite ? 1 : 0);

    public void SetIndexState(string id, IndexState state, string? error)
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE items SET index_state = $state, index_error = $error WHERE id = $id";
        Add(command, "$state", (int)state);
        Add(command, "$error", error);
        Add(command, "$id", id);
        command.ExecuteNonQuery();
    }

    public void SetExtractState(string id, ExtractState state, long extractedBytes)
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE items SET extract_state = $state, extracted_bytes = $bytes WHERE id = $id";
        Add(command, "$state", (int)state);
        Add(command, "$bytes", extractedBytes);
        Add(command, "$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>Remembers where an item was last saved to (shown in the details panel).</summary>
    public void SetLastSaved(string id, string path, DateTime savedAtUtc)
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE items SET last_saved_to = $to, last_saved_at_utc = $at WHERE id = $id";
        Add(command, "$to", path);
        Add(command, "$at", ToDb(savedAtUtc));
        Add(command, "$id", id);
        command.ExecuteNonQuery();
    }

    private void SetInt(string id, string column, int value)
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"UPDATE items SET {column} = $value WHERE id = $id";
        Add(command, "$value", value);
        Add(command, "$id", id);
        command.ExecuteNonQuery();
    }

    public bool Delete(string id)
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM items WHERE id = $id";
        Add(command, "$id", id);
        return command.ExecuteNonQuery() > 0;
    }

    public VaultItem? Get(string id) =>
        Query($"SELECT {Columns} FROM items WHERE id = $id", c => Add(c, "$id", id)).FirstOrDefault();

    public IReadOnlyList<VaultItem> GetAll() =>
        Query($"SELECT {Columns} FROM items ORDER BY imported_at_utc DESC", null);

    public IReadOnlyList<VaultItem> GetByState(ItemState state) =>
        Query($"SELECT {Columns} FROM items WHERE state = $state", c => Add(c, "$state", (int)state));

    // ===================== Entries =====================

    /// <summary>Records the contents of a folder item in one transaction.</summary>
    public void InsertEntries(string itemId, IEnumerable<ItemEntry> entries) => WriteEntries(itemId, entries, replace: false);

    /// <summary>Replaces the whole entry list of an item (archive re-index) in one transaction.</summary>
    public void ReplaceEntries(string itemId, IEnumerable<ItemEntry> entries) => WriteEntries(itemId, entries, replace: true);

    private void WriteEntries(string itemId, IEnumerable<ItemEntry> entries, bool replace)
    {
        using var connection = db.Open();
        using var tx = connection.BeginTransaction();
        if (replace)
        {
            using var clear = connection.CreateCommand();
            clear.Transaction = tx;
            clear.CommandText = "DELETE FROM entries WHERE item_id = $item";
            Add(clear, "$item", itemId);
            clear.ExecuteNonQuery();
        }

        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = $"""
            INSERT INTO entries (item_id, category, {EntryColumns})
            VALUES ($item, $cat, $path, $dir, $size, $modified, $sha, $key, $packed, $rejected, $extracted)
            """;
        var item = command.Parameters.Add("$item", SqliteType.Text);
        var cat = command.Parameters.Add("$cat", SqliteType.Integer);
        var path = command.Parameters.Add("$path", SqliteType.Text);
        var dir = command.Parameters.Add("$dir", SqliteType.Integer);
        var size = command.Parameters.Add("$size", SqliteType.Integer);
        var modified = command.Parameters.Add("$modified", SqliteType.Text);
        var sha = command.Parameters.Add("$sha", SqliteType.Text);
        var key = command.Parameters.Add("$key", SqliteType.Text);
        var packed = command.Parameters.Add("$packed", SqliteType.Integer);
        var rejected = command.Parameters.Add("$rejected", SqliteType.Text);
        var extracted = command.Parameters.Add("$extracted", SqliteType.Text);
        foreach (var entry in entries)
        {
            item.Value = itemId;
            cat.Value = (int)(entry.IsDirectory ? FileCategory.Other
                : FileCategorizer.Categorize(FileCategorizer.NormalizeExtension(entry.Path)));
            path.Value = entry.Path;
            dir.Value = entry.IsDirectory ? 1 : 0;
            size.Value = entry.SizeBytes;
            modified.Value = (object?)ToDb(entry.ModifiedUtc) ?? DBNull.Value;
            sha.Value = (object?)entry.Sha256 ?? DBNull.Value;
            key.Value = (object?)entry.SourceKey ?? DBNull.Value;
            packed.Value = entry.PackedBytes;
            rejected.Value = (object?)entry.RejectedReason ?? DBNull.Value;
            extracted.Value = (object?)entry.ExtractedPath ?? DBNull.Value;
            command.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public IReadOnlyList<ItemEntry> GetEntries(string itemId)
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        // Archive order (insertion order): duplicate names are matched to archive entries by position.
        command.CommandText = $"SELECT {EntryColumns} FROM entries WHERE item_id = $item ORDER BY id";
        Add(command, "$item", itemId);
        using var reader = command.ExecuteReader();
        var list = new List<ItemEntry>();
        while (reader.Read())
        {
            list.Add(new ItemEntry(
                Path: reader.GetString(0),
                IsDirectory: reader.GetInt32(1) != 0,
                SizeBytes: reader.GetInt64(2),
                ModifiedUtc: NullableDate(reader, 3),
                Sha256: NullableString(reader, 4),
                SourceKey: NullableString(reader, 5),
                PackedBytes: reader.GetInt64(6),
                RejectedReason: NullableString(reader, 7),
                ExtractedPath: NullableString(reader, 8)));
        }
        return list;
    }

    /// <summary>Records extracted files (path relative to the item's extracted folder) in one transaction.</summary>
    public void MarkEntriesExtracted(string itemId, IEnumerable<(string EntryPath, string ExtractedPath)> extracted)
    {
        using var connection = db.Open();
        using var tx = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "UPDATE entries SET extracted_rel_path = $extracted WHERE item_id = $item AND entry_path = $path";
        var item = command.Parameters.Add("$item", SqliteType.Text);
        var path = command.Parameters.Add("$path", SqliteType.Text);
        var value = command.Parameters.Add("$extracted", SqliteType.Text);
        foreach (var (entryPath, extractedPath) in extracted)
        {
            item.Value = itemId;
            path.Value = entryPath;
            value.Value = extractedPath;
            command.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void ClearExtractedMarks(string itemId)
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE entries SET extracted_rel_path = NULL WHERE item_id = $item";
        Add(command, "$item", itemId);
        command.ExecuteNonQuery();
    }

    public EntryStats GetEntryStats(string itemId)
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COALESCE(SUM(CASE WHEN is_directory = 0 THEN 1 ELSE 0 END), 0),
                   COALESCE(SUM(CASE WHEN is_directory = 1 THEN 1 ELSE 0 END), 0)
            FROM entries WHERE item_id = $item
            """;
        Add(command, "$item", itemId);
        using var reader = command.ExecuteReader();
        reader.Read();
        return new EntryStats(reader.GetInt32(0), reader.GetInt32(1));
    }

    /// <summary>
    /// Items containing a file or folder whose path matches every search term (case-insensitive).
    /// Lets search find "albedo.png" inside an imported folder or archive.
    /// </summary>
    public IReadOnlySet<string> FindItemIdsByEntry(string? search)
    {
        var terms = (search ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (terms.Length == 0) return result;

        using var connection = db.Open();
        using var command = connection.CreateCommand();
        var conditions = new List<string>();
        for (var i = 0; i < terms.Length; i++)
        {
            conditions.Add($"entry_path LIKE $t{i} ESCAPE '\\'");
            var escaped = terms[i].Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
            Add(command, $"$t{i}", "%" + escaped + "%");
        }
        command.CommandText = $"SELECT DISTINCT item_id FROM entries WHERE {string.Join(" AND ", conditions)} LIMIT 2000";
        using var reader = command.ExecuteReader();
        while (reader.Read()) result.Add(reader.GetString(0));
        return result;
    }

    private List<VaultItem> Query(string sql, Action<SqliteCommand>? bind)
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        bind?.Invoke(command);
        using var reader = command.ExecuteReader();
        var items = new List<VaultItem>();
        while (reader.Read()) items.Add(Read(reader));
        return items;
    }

    private static VaultItem Read(SqliteDataReader r) => new(
        Id: r.GetString(0),
        OriginalName: r.GetString(1),
        Extension: r.GetString(2),
        Category: (FileCategory)r.GetInt32(3),
        SizeBytes: r.GetInt64(4),
        Sha256: NullableString(r, 5),
        ImportedAtUtc: FromDb(r.GetString(6)),
        State: (ItemState)r.GetInt32(7),
        IsArchive: r.GetInt32(8) != 0,
        ExtractState: (ExtractState)r.GetInt32(9),
        ExtractedBytes: r.GetInt64(10),
        ThumbState: (ThumbState)r.GetInt32(11),
        LastSavedTo: NullableString(r, 12),
        LastSavedAtUtc: NullableDate(r, 13),
        Kind: (ItemKind)r.GetInt32(14),
        IsPinned: r.GetInt32(15) != 0,
        SourcePath: NullableString(r, 16),
        IndexState: (IndexState)r.GetInt32(17),
        IndexError: NullableString(r, 18),
        IsFavorite: r.GetInt32(19) != 0);
}
