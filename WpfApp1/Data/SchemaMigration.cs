using Microsoft.Data.Sqlite;

namespace GoPresenter.Data;

public static class SchemaMigration
{
    public const int CurrentVersion = 1;

    public static void Apply(SqliteConnection connection, Action<SqliteTransaction> createSchema)
    {
        using var versionCommand = connection.CreateCommand();
        versionCommand.CommandText = "PRAGMA user_version";
        int version = Convert.ToInt32(versionCommand.ExecuteScalar());
        if (version > CurrentVersion)
            throw new InvalidOperationException("This library was created by a newer GoPresenter. Open it with that version.");
        if (version == CurrentVersion) return;

        using var transaction = connection.BeginTransaction();
        createSchema(transaction);
        AddColumn(connection, transaction, "Announcements", "ImagePath", "TEXT");
        AddColumn(connection, transaction, "Songs", "RemoteId", "TEXT");
        AddColumn(connection, transaction, "Songs", "Status", "TEXT NOT NULL DEFAULT 'new'");
        AddColumn(connection, transaction, "Songs", "BranchId", "TEXT NOT NULL DEFAULT ''");
        using var finish = connection.CreateCommand();
        finish.Transaction = transaction;
        finish.CommandText = """
            CREATE INDEX IF NOT EXISTS idx_songs_status ON Songs(Status);
            CREATE UNIQUE INDEX IF NOT EXISTS idx_songs_remote ON Songs(RemoteId) WHERE RemoteId IS NOT NULL;
            PRAGMA user_version=1;
            """;
        finish.ExecuteNonQuery();
        transaction.Commit();
    }

    private static void AddColumn(SqliteConnection connection, SqliteTransaction transaction,
        string table, string column, string definition)
    {
        using var check = connection.CreateCommand();
        check.Transaction = transaction;
        check.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = @column";
        check.Parameters.AddWithValue("@column", column);
        if (Convert.ToInt32(check.ExecuteScalar()) > 0) return;
        check.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition}";
        check.ExecuteNonQuery();
    }
}
