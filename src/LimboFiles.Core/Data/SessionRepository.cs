using LimboFiles.Core.Workspace;
using Microsoft.Data.Sqlite;
using static LimboFiles.Core.Data.DbValues;

namespace LimboFiles.Core.Data;

public sealed class SessionRepository(LimboDatabase db)
{
    private const string Columns =
        "id, item_id, entry_path, display_name, main_rel_path, scope, kind, app_path, app_name, process_id, started_utc, last_scan_utc";

    public void Insert(WorkspaceSession s, IEnumerable<SessionFile> files)
    {
        using var connection = db.Open();
        using var tx = connection.BeginTransaction();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText = $"""
                INSERT INTO sessions ({Columns})
                VALUES ($id, $item, $entry, $name, $main, $scope, $kind, $appPath, $appName, $pid, $started, $scan)
                """;
            Add(command, "$id", s.Id);
            Add(command, "$item", s.ItemId);
            Add(command, "$entry", s.EntryPath);
            Add(command, "$name", s.DisplayName);
            Add(command, "$main", s.MainRelativePath);
            Add(command, "$scope", (int)s.Scope);
            Add(command, "$kind", (int)s.Kind);
            Add(command, "$appPath", s.AppPath);
            Add(command, "$appName", s.AppName);
            Add(command, "$pid", s.ProcessId);
            Add(command, "$started", ToDb(s.StartedUtc));
            Add(command, "$scan", ToDb(s.LastScanUtc));
            command.ExecuteNonQuery();
        }
        WriteFiles(connection, tx, s.Id, files);
        tx.Commit();
    }

    public void SetApp(string sessionId, string? appPath, string? appName, int? processId)
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE sessions SET app_path = $path, app_name = $name, process_id = $pid WHERE id = $id";
        Add(command, "$path", appPath);
        Add(command, "$name", appName);
        Add(command, "$pid", processId);
        Add(command, "$id", sessionId);
        command.ExecuteNonQuery();
    }

    /// <summary>Replaces the file list of a session (after a scan) in one transaction.</summary>
    public void ReplaceFiles(string sessionId, IEnumerable<SessionFile> files, DateTime scannedUtc)
    {
        using var connection = db.Open();
        using var tx = connection.BeginTransaction();
        using (var clear = connection.CreateCommand())
        {
            clear.Transaction = tx;
            clear.CommandText = "DELETE FROM session_files WHERE session_id = $id; UPDATE sessions SET last_scan_utc = $scan WHERE id = $id;";
            Add(clear, "$id", sessionId);
            Add(clear, "$scan", ToDb(scannedUtc));
            clear.ExecuteNonQuery();
        }
        WriteFiles(connection, tx, sessionId, files);
        tx.Commit();
    }

    private static void WriteFiles(SqliteConnection connection, SqliteTransaction tx, string sessionId, IEnumerable<SessionFile> files)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            INSERT INTO session_files (session_id, rel_path, baseline_sha256, baseline_size, seen_size, seen_modified, status)
            VALUES ($id, $path, $sha, $baseSize, $seenSize, $seenModified, $status)
            """;
        var id = command.Parameters.Add("$id", SqliteType.Text);
        var path = command.Parameters.Add("$path", SqliteType.Text);
        var sha = command.Parameters.Add("$sha", SqliteType.Text);
        var baseSize = command.Parameters.Add("$baseSize", SqliteType.Integer);
        var seenSize = command.Parameters.Add("$seenSize", SqliteType.Integer);
        var seenModified = command.Parameters.Add("$seenModified", SqliteType.Text);
        var status = command.Parameters.Add("$status", SqliteType.Integer);
        foreach (var f in files)
        {
            id.Value = sessionId;
            path.Value = f.RelativePath;
            sha.Value = (object?)f.BaselineSha256 ?? DBNull.Value;
            baseSize.Value = f.BaselineSize;
            seenSize.Value = f.SeenSize;
            seenModified.Value = (object?)ToDb(f.SeenModifiedUtc) ?? DBNull.Value;
            status.Value = (int)f.Status;
            command.ExecuteNonQuery();
        }
    }

    public WorkspaceSession? Get(string id) =>
        Query($"SELECT {Columns} FROM sessions WHERE id = $id", c => Add(c, "$id", id)).FirstOrDefault();

    public IReadOnlyList<WorkspaceSession> GetAll() =>
        Query($"SELECT {Columns} FROM sessions ORDER BY started_utc DESC", null);

    public IReadOnlyList<SessionFile> GetFiles(string sessionId)
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT rel_path, baseline_sha256, baseline_size, seen_size, seen_modified, status FROM session_files WHERE session_id = $id ORDER BY rel_path";
        Add(command, "$id", sessionId);
        using var reader = command.ExecuteReader();
        var list = new List<SessionFile>();
        while (reader.Read())
            list.Add(new SessionFile(reader.GetString(0), NullableString(reader, 1), reader.GetInt64(2), reader.GetInt64(3),
                NullableDate(reader, 4), (SessionFileStatus)reader.GetInt32(5)));
        return list;
    }

    public bool Delete(string id)
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM sessions WHERE id = $id";
        Add(command, "$id", id);
        return command.ExecuteNonQuery() > 0;
    }

    // ---------- preferred apps ----------

    public AppPreference? GetPreference(string extension)
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT extension, app_path, app_name FROM app_preferences WHERE extension = $ext";
        Add(command, "$ext", extension.ToLowerInvariant());
        using var reader = command.ExecuteReader();
        return reader.Read() ? new AppPreference(reader.GetString(0), reader.GetString(1), reader.GetString(2)) : null;
    }

    /// <summary>Every LIMBOFILES default app (one per file type).</summary>
    public IReadOnlyList<AppPreference> GetAllPreferences()
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT extension, app_path, app_name FROM app_preferences ORDER BY extension";
        using var reader = command.ExecuteReader();
        var list = new List<AppPreference>();
        while (reader.Read()) list.Add(new AppPreference(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        return list;
    }

    public void SetPreference(string extension, string? appPath, string? appName)
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        if (appPath is null)
        {
            command.CommandText = "DELETE FROM app_preferences WHERE extension = $ext";
        }
        else
        {
            command.CommandText = """
                INSERT INTO app_preferences (extension, app_path, app_name) VALUES ($ext, $path, $name)
                ON CONFLICT(extension) DO UPDATE SET app_path = excluded.app_path, app_name = excluded.app_name
                """;
            Add(command, "$path", appPath);
            Add(command, "$name", appName ?? Path.GetFileNameWithoutExtension(appPath));
        }
        Add(command, "$ext", extension.ToLowerInvariant());
        command.ExecuteNonQuery();
    }

    // ---------- favourite apps ----------

    /// <summary>Favourite apps in the user's order (shown as "Open in" buttons; Ctrl+1…9).</summary>
    public IReadOnlyList<FavouriteApp> GetFavourites()
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT app_path, app_name, sort_order FROM favourite_apps ORDER BY sort_order, app_name";
        using var reader = command.ExecuteReader();
        var list = new List<FavouriteApp>();
        while (reader.Read()) list.Add(new FavouriteApp(reader.GetString(0), reader.GetString(1), reader.GetInt32(2)));
        return list;
    }

    /// <summary>Adds an app at the end of the favourites (an app already there keeps its place; its name is refreshed).</summary>
    public void AddFavourite(string appPath, string appName)
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO favourite_apps (app_path, app_name, sort_order)
            VALUES ($path, $name, (SELECT COALESCE(MAX(sort_order), -1) + 1 FROM favourite_apps))
            ON CONFLICT(app_path) DO UPDATE SET app_name = excluded.app_name
            """;
        Add(command, "$path", appPath);
        Add(command, "$name", appName);
        command.ExecuteNonQuery();
    }

    /// <summary>Removes a favourite and stops using it as LIMBOFILES' default for any file type.</summary>
    public void RemoveFavourite(string appPath)
    {
        using var connection = db.Open();
        using var tx = connection.BeginTransaction();
        foreach (var sql in new[] { "DELETE FROM favourite_apps WHERE app_path = $path", "DELETE FROM app_preferences WHERE app_path = $path COLLATE NOCASE" })
        {
            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText = sql;
            Add(command, "$path", appPath);
            command.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>Stores a new order (paths not listed keep their relative order after the listed ones).</summary>
    public void SetFavouriteOrder(IReadOnlyList<string> appPaths)
    {
        var current = GetFavourites().Select(f => f.AppPath).ToList();
        var ordered = appPaths.Where(p => current.Contains(p, StringComparer.OrdinalIgnoreCase))
            .Concat(current.Where(p => !appPaths.Contains(p, StringComparer.OrdinalIgnoreCase))).ToList();
        using var connection = db.Open();
        using var tx = connection.BeginTransaction();
        for (var i = 0; i < ordered.Count; i++)
        {
            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText = "UPDATE favourite_apps SET sort_order = $order WHERE app_path = $path";
            Add(command, "$order", i);
            Add(command, "$path", ordered[i]);
            command.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>File types (extensions) that LIMBOFILES opens with this app by default.</summary>
    public IReadOnlyList<string> GetDefaultExtensions(string appPath)
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT extension FROM app_preferences WHERE app_path = $path COLLATE NOCASE ORDER BY extension";
        Add(command, "$path", appPath);
        using var reader = command.ExecuteReader();
        var list = new List<string>();
        while (reader.Read()) list.Add(reader.GetString(0));
        return list;
    }

    /// <summary>
    /// Makes this app LIMBOFILES' default for exactly these extensions: they are taken over from any other app,
    /// and extensions it no longer lists go back to Windows' default.
    /// </summary>
    public void SetDefaultExtensions(string appPath, string appName, IEnumerable<string> extensions)
    {
        var wanted = extensions.Select(NormalizeExtension).OfType<string>().Distinct().ToList();
        using var connection = db.Open();
        using var tx = connection.BeginTransaction();
        using (var clear = connection.CreateCommand())
        {
            clear.Transaction = tx;
            clear.CommandText = "DELETE FROM app_preferences WHERE app_path = $path COLLATE NOCASE";
            Add(clear, "$path", appPath);
            clear.ExecuteNonQuery();
        }
        foreach (var extension in wanted)
        {
            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText = """
                INSERT INTO app_preferences (extension, app_path, app_name) VALUES ($ext, $path, $name)
                ON CONFLICT(extension) DO UPDATE SET app_path = excluded.app_path, app_name = excluded.app_name
                """;
            Add(command, "$ext", extension);
            Add(command, "$path", appPath);
            Add(command, "$name", appName);
            command.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>"Eps", ".EPS ", "*.eps" → "eps". Null for anything that isn't a plain file extension.</summary>
    public static string? NormalizeExtension(string? text)
    {
        var value = (text ?? "").Trim().TrimStart('*').TrimStart('.').Trim().ToLowerInvariant();
        return value.Length is > 0 and <= 16 && value.All(char.IsAsciiLetterOrDigit) ? value : null;
    }

    private List<WorkspaceSession> Query(string sql, Action<SqliteCommand>? bind)
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        bind?.Invoke(command);
        using var reader = command.ExecuteReader();
        var list = new List<WorkspaceSession>();
        while (reader.Read())
        {
            list.Add(new WorkspaceSession(
                reader.GetString(0), reader.GetString(1), NullableString(reader, 2), reader.GetString(3), reader.GetString(4),
                (WorkspaceScope)reader.GetInt32(5), (SessionKind)reader.GetInt32(6), NullableString(reader, 7), NullableString(reader, 8),
                reader.IsDBNull(9) ? null : reader.GetInt32(9), FromDb(reader.GetString(10)), NullableDate(reader, 11)));
        }
        return list;
    }
}
