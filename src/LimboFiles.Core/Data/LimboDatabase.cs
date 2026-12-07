using Microsoft.Data.Sqlite;

namespace LimboFiles.Core.Data;

/// <summary>SQLite metadata store. Schema changes are applied through <see cref="Migrate"/>.</summary>
public sealed class LimboDatabase
{
    public const int CurrentSchemaVersion = 8;

    private readonly string _connectionString;

    public LimboDatabase(string filePath)
    {
        FilePath = filePath;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = filePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            // No pooling: the file is never held open between operations, which keeps
            // shutdown, backups and tests simple. Opening a SQLite connection is cheap.
            Pooling = false,
            DefaultTimeout = 30,
        }.ToString();
    }

    public string FilePath { get; }

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        Execute(connection, "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;");
        return connection;
    }

    public void Migrate()
    {
        using var connection = Open();
        Execute(connection, "PRAGMA journal_mode = WAL;");

        var version = Convert.ToInt32(Scalar(connection, "PRAGMA user_version;"));
        if (version > CurrentSchemaVersion)
            throw new InvalidOperationException(
                $"This LIMBOFILES database was created by a newer version of LIMBOFILES (schema {version}). Please update LIMBOFILES.");

        if (version < 1)
        {
            using var tx = connection.BeginTransaction();
            Execute(connection, Schema.V1, tx);
            Execute(connection, "PRAGMA user_version = 1;", tx);
            tx.Commit();
        }

        if (version < 2)
        {
            using var tx = connection.BeginTransaction();
            Execute(connection, Schema.V2, tx);
            Execute(connection, "PRAGMA user_version = 2;", tx);
            tx.Commit();
        }

        if (version < 3)
        {
            using var tx = connection.BeginTransaction();
            Execute(connection, Schema.V3, tx);
            Execute(connection, "PRAGMA user_version = 3;", tx);
            tx.Commit();
        }

        if (version < 4)
        {
            using var tx = connection.BeginTransaction();
            Execute(connection, Schema.V4, tx);
            Execute(connection, "PRAGMA user_version = 4;", tx);
            tx.Commit();
        }

        if (version < 5)
        {
            using var tx = connection.BeginTransaction();
            Execute(connection, Schema.V5, tx);
            Execute(connection, "PRAGMA user_version = 5;", tx);
            tx.Commit();
        }

        if (version < 6)
        {
            using var tx = connection.BeginTransaction();
            Execute(connection, Schema.V6, tx);
            Execute(connection, "PRAGMA user_version = 6;", tx);
            tx.Commit();
        }
        if (version < 7)
        {
            using var tx = connection.BeginTransaction();
            Execute(connection, Schema.V7, tx);
            Execute(connection, "PRAGMA user_version = 7;", tx);
            tx.Commit();
        }
        if (version < 8)
        {
            using var tx = connection.BeginTransaction();
            Execute(connection, Schema.V8, tx);
            Execute(connection, "PRAGMA user_version = 8;", tx);
            tx.Commit();
        }
    }

    internal static void Execute(SqliteConnection connection, string sql, SqliteTransaction? tx = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    internal static class Schema
    {
        public const string V1 = """
            CREATE TABLE items (
              id                 TEXT PRIMARY KEY,
              original_name      TEXT NOT NULL,
              extension          TEXT NOT NULL,
              category           INTEGER NOT NULL,
              size_bytes         INTEGER NOT NULL,
              sha256             TEXT,
              imported_at_utc    TEXT NOT NULL,
              state              INTEGER NOT NULL,
              is_archive         INTEGER NOT NULL DEFAULT 0,
              extract_state      INTEGER NOT NULL DEFAULT 0,
              extracted_bytes    INTEGER NOT NULL DEFAULT 0,
              thumb_state        INTEGER NOT NULL DEFAULT 0,
              last_saved_to      TEXT,
              last_saved_at_utc  TEXT
            );
            CREATE INDEX ix_items_name     ON items(original_name COLLATE NOCASE);
            CREATE INDEX ix_items_category ON items(category);
            CREATE INDEX ix_items_imported ON items(imported_at_utc);
            CREATE INDEX ix_items_state    ON items(state);

            CREATE TABLE archive_entries (
              id                 INTEGER PRIMARY KEY,
              item_id            TEXT NOT NULL REFERENCES items(id) ON DELETE CASCADE,
              entry_path         TEXT NOT NULL,
              is_directory       INTEGER NOT NULL,
              size_bytes         INTEGER NOT NULL,
              compressed_bytes   INTEGER NOT NULL,
              modified_utc       TEXT,
              category           INTEGER NOT NULL,
              extracted_rel_path TEXT,
              rejected_reason    TEXT
            );
            CREATE INDEX ix_archive_entries_item ON archive_entries(item_id);

            CREATE TABLE operations (
              id           INTEGER PRIMARY KEY,
              item_id      TEXT,
              kind         INTEGER NOT NULL,
              state        INTEGER NOT NULL,
              started_utc  TEXT NOT NULL,
              finished_utc TEXT,
              detail       TEXT
            );
            CREATE INDEX ix_operations_state ON operations(state);
            """;

        /// <summary>Folder items, pins, source paths, the Vectors category; archive_entries becomes entries.</summary>
        public const string V2 = """
            ALTER TABLE items ADD COLUMN kind INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE items ADD COLUMN pinned INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE items ADD COLUMN source_path TEXT;
            CREATE INDEX ix_items_pinned ON items(pinned);

            ALTER TABLE archive_entries RENAME TO entries;
            ALTER TABLE entries ADD COLUMN sha256 TEXT;
            DROP INDEX ix_archive_entries_item;
            CREATE INDEX ix_entries_item ON entries(item_id);

            UPDATE items SET category = 6 WHERE extension IN ('svg', 'svgz', 'eps', 'ai');
            """;

        /// <summary>Archive indexing state and the raw entry names needed to extract from archives.</summary>
        public const string V3 = """
            ALTER TABLE items ADD COLUMN index_state INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE items ADD COLUMN index_error TEXT;
            ALTER TABLE entries ADD COLUMN source_key TEXT;
            CREATE INDEX ix_entries_path ON entries(item_id, entry_path);
            UPDATE items SET index_state = 1 WHERE kind = 1;
            """;

        /// <summary>Workspace sessions (working copies opened in other apps) and preferred apps per extension.</summary>
        public const string V4 = """
            CREATE TABLE sessions (
              id             TEXT PRIMARY KEY,
              item_id        TEXT NOT NULL,
              entry_path     TEXT,
              display_name   TEXT NOT NULL,
              main_rel_path  TEXT NOT NULL,
              scope          INTEGER NOT NULL,
              kind           INTEGER NOT NULL,
              app_path       TEXT,
              app_name       TEXT,
              process_id     INTEGER,
              started_utc    TEXT NOT NULL,
              last_scan_utc  TEXT
            );
            CREATE INDEX ix_sessions_item ON sessions(item_id);

            CREATE TABLE session_files (
              session_id      TEXT NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
              rel_path        TEXT NOT NULL,
              baseline_sha256 TEXT,
              baseline_size   INTEGER NOT NULL,
              seen_size       INTEGER NOT NULL,
              seen_modified   TEXT,
              status          INTEGER NOT NULL,
              PRIMARY KEY (session_id, rel_path)
            );

            CREATE TABLE app_preferences (
              extension TEXT PRIMARY KEY,
              app_path  TEXT NOT NULL,
              app_name  TEXT NOT NULL
            );
            """;

        /// <summary>v5: favourite apps (shown as one-click "Open in" buttons), in the user's order.</summary>
        public const string V5 = """
            CREATE TABLE favourite_apps (
              app_path   TEXT PRIMARY KEY COLLATE NOCASE,
              app_name   TEXT NOT NULL,
              sort_order INTEGER NOT NULL
            );
            """;

        /// <summary>
        /// v6: was used by the copying inbox "Fetch" of 0.2.0 (never released). Unused since linked folders replaced it;
        /// kept so databases already upgraded to v6 stay valid.
        /// </summary>
        public const string V6 = """
            CREATE TABLE inbox_files (
              rel_path     TEXT PRIMARY KEY COLLATE NOCASE,
              is_folder    INTEGER NOT NULL,
              size_bytes   INTEGER NOT NULL,
              modified_utc TEXT NOT NULL,
              item_id      TEXT,
              fetched_utc  TEXT NOT NULL
            );
            CREATE INDEX ix_inbox_item ON inbox_files(item_id);
            """;
        /// <summary>v7: the Code category (HTML, CSS, scripts, JSON, XML…) for files already stored; JSON/XML leave Documents.</summary>
        public static readonly string V7 =
            $"UPDATE items SET category = 7 WHERE kind = 0 AND extension IN ({CodeList}); " +
            $"UPDATE entries SET category = 7 WHERE is_directory = 0 AND lower(entry_path) GLOB '*.*' AND category IN (0, 3) " +
            $"AND lower(substr(entry_path, length(rtrim(entry_path, replace(entry_path, '.', ''))) + 1)) IN ({CodeList});";

        /// <summary>v0.3.11+: favourite (star) items, shown in the sidebar's Favorites section.</summary>
        public const string V8 = "ALTER TABLE items ADD COLUMN favorite INTEGER NOT NULL DEFAULT 0;";

        private static string CodeList =>
            string.Join(", ", LimboFiles.Core.Code.CodeFormats.CodeExtensions.Order(StringComparer.Ordinal).Select(e => $"'{e}'"));
    }
}