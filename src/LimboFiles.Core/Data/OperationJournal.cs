using LimboFiles.Core.Model;
using static LimboFiles.Core.Data.DbValues;

namespace LimboFiles.Core.Data;

/// <summary>
/// Records every multi-step file operation before it starts, so an operation that was
/// running when LIMBOFILES crashed or the PC lost power can be recognised at the next start.
/// </summary>
public sealed class OperationJournal(LimboDatabase db)
{
    public long Begin(OperationKind kind, string? itemId, string? detail)
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO operations (item_id, kind, state, started_utc, detail)
            VALUES ($item, $kind, $state, $started, $detail);
            SELECT last_insert_rowid();
            """;
        Add(command, "$item", itemId);
        Add(command, "$kind", (int)kind);
        Add(command, "$state", (int)OperationState.Running);
        Add(command, "$started", ToDb(DateTime.UtcNow));
        Add(command, "$detail", detail);
        return Convert.ToInt64(command.ExecuteScalar());
    }

    public void Complete(long id) => Finish(id, OperationState.Done, null);

    public void Fail(long id, string? detail) => Finish(id, OperationState.Failed, detail);

    public IReadOnlyList<OperationRecord> GetRunning()
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, item_id, kind, state, started_utc, detail FROM operations WHERE state = $state";
        Add(command, "$state", (int)OperationState.Running);
        using var reader = command.ExecuteReader();
        var list = new List<OperationRecord>();
        while (reader.Read())
        {
            list.Add(new OperationRecord(
                reader.GetInt64(0),
                NullableString(reader, 1),
                (OperationKind)reader.GetInt32(2),
                (OperationState)reader.GetInt32(3),
                FromDb(reader.GetString(4)),
                NullableString(reader, 5)));
        }
        return list;
    }

    /// <summary>Removes finished journal entries older than <paramref name="age"/>.</summary>
    public int PruneFinished(TimeSpan age)
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM operations WHERE state <> $running AND started_utc < $cutoff";
        Add(command, "$running", (int)OperationState.Running);
        Add(command, "$cutoff", ToDb(DateTime.UtcNow - age));
        return command.ExecuteNonQuery();
    }

    private void Finish(long id, OperationState state, string? detail)
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE operations SET state = $state, finished_utc = $finished, detail = COALESCE($detail, detail)
            WHERE id = $id
            """;
        Add(command, "$state", (int)state);
        Add(command, "$finished", ToDb(DateTime.UtcNow));
        Add(command, "$detail", detail);
        Add(command, "$id", id);
        command.ExecuteNonQuery();
    }
}
