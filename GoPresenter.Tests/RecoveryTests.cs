using System.IO;
using System.Text.Json;
using GoPresenter.Data;
using GoPresenter.Helpers;
using LiteDB;
using Microsoft.Data.Sqlite;
using Xunit;
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace GoPresenter.Tests;

public sealed class RecoveryTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "GoPresenter-tests-" + Guid.NewGuid().ToString("N"));

    public RecoveryTests()
    {
        Directory.CreateDirectory(_directory);
        using (var database = OpenDatabase())
        {
            using var command = database.CreateCommand();
            command.CommandText = "CREATE TABLE Songs(Id INTEGER PRIMARY KEY, Title TEXT); INSERT INTO Songs VALUES(1, 'Original'); CREATE TABLE Announcements(Id INTEGER PRIMARY KEY);";
            command.ExecuteNonQuery();
        }
        using var documents = new LiteDatabase(Path.Combine(_directory, "gopresenter_docs.litedb"));
        documents.GetCollection("settings").Insert(new BsonDocument { ["Key"] = "test-setting", ["Value"] = "Original" });
        File.WriteAllText(Path.Combine(_directory, "last_schedule.json"), "{\"Version\":1,\"Items\":[]}");
    }

    [Fact]
    public void BackupRestoresBothDatabasesAndScheduleAfterChanges()
    {
        string backup = LibraryBackup.Create(_directory);
        var manifest = LibraryBackup.Verify(backup);
        Assert.Equal(3, manifest.Hashes.Count);
        using (var database = OpenDatabase())
        {
            using var command = database.CreateCommand();
            command.CommandText = "UPDATE Songs SET Title = 'Changed'";
            command.ExecuteNonQuery();
        }
        using (var documents = new LiteDatabase(Path.Combine(_directory, "gopresenter_docs.litedb")))
            documents.GetCollection("settings").DeleteAll();
        File.WriteAllText(Path.Combine(_directory, "last_schedule.json"), "changed");
        LibraryBackup.QueueRestore(_directory, backup);
        LibraryBackup.ApplyPendingRestore(_directory);
        using var restored = OpenDatabase();
        using var read = restored.CreateCommand();
        read.CommandText = "SELECT Title FROM Songs WHERE Id = 1";
        Assert.Equal("Original", read.ExecuteScalar());
        using var restoredDocuments = new LiteDatabase(Path.Combine(_directory, "gopresenter_docs.litedb"));
        Assert.Equal("Original", restoredDocuments.GetCollection("settings").FindAll().Single()["Value"].AsString);
        Assert.Contains("Version", File.ReadAllText(Path.Combine(_directory, "last_schedule.json")));
        Assert.Single(Directory.GetDirectories(_directory, "restore-safety-*"));
        Assert.False(File.Exists(Path.Combine(_directory, "restore-journal.json")));
    }

    [Fact]
    public void CorruptBackupCannotBeQueuedOrChangeOriginal()
    {
        string backup = LibraryBackup.Create(_directory);
        File.AppendAllText(Path.Combine(backup, "gopresenter.db"), "tampered");
        Assert.Throws<InvalidDataException>(() => LibraryBackup.QueueRestore(_directory, backup));
        Assert.False(File.Exists(Path.Combine(_directory, "restore-request.json")));
        using var database = OpenDatabase();
        using var command = database.CreateCommand();
        command.CommandText = "SELECT Title FROM Songs";
        Assert.Equal("Original", command.ExecuteScalar());
    }

    [Fact]
    public void ManifestCannotEscapeBackupDirectory()
    {
        string backup = LibraryBackup.Create(_directory);
        string manifestPath = Path.Combine(backup, "manifest.json");
        var manifest = JsonSerializer.Deserialize<LibraryBackup.Manifest>(File.ReadAllText(manifestPath))!;
        manifest.Hashes.Add("../outside.txt", "ignored");
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest));
        Assert.Throws<InvalidDataException>(() => LibraryBackup.Verify(backup));
    }

    [Fact]
    public void OpenDocumentsCanBeBackedUpWithoutClosingThePlayerLibrary()
    {
        using var documents = new LiteDatabase(Path.Combine(_directory, "gopresenter_docs.litedb"));
        string backup = LibraryBackup.Create(_directory, documents);
        LibraryBackup.Verify(backup);
        Assert.Single(documents.GetCollection("settings").FindAll());
    }

    [Fact]
    public void InvalidScheduleDoesNotProduceACompletedBackup()
    {
        File.WriteAllText(Path.Combine(_directory, "last_schedule.json"), "{\"Version\":999}");
        Assert.Throws<InvalidDataException>(() => LibraryBackup.Create(_directory));
        Assert.Null(LibraryBackup.Latest(_directory));
    }

    [Fact]
    public void InvalidPreviousBackupIsReplacedByAFreshVerifiedSnapshot()
    {
        string backup = LibraryBackup.Create(_directory);
        File.AppendAllText(Path.Combine(backup, "gopresenter.db"), "tampered");
        LibraryBackup.CreateIfDue(_directory);
        string latest = LibraryBackup.Latest(_directory)!;
        Assert.NotEqual(backup, latest);
        LibraryBackup.Verify(latest);
    }

    [Fact]
    public void InterruptedRestoreRecoversOriginalFilesBeforeOpeningLibrary()
    {
        string safety = Path.Combine(_directory, "restore-safety-test");
        Directory.CreateDirectory(safety);
        string[] files = ["gopresenter.db", "gopresenter_docs.litedb", "last_schedule.json"];
        foreach (string file in files) File.Copy(Path.Combine(_directory, file), Path.Combine(safety, file));
        File.WriteAllText(Path.Combine(_directory, "restore-journal.json"), JsonSerializer.Serialize(new
        {
            RollbackFolder = "restore-safety-test", ExistingFiles = files
        }));
        File.WriteAllText(Path.Combine(_directory, "gopresenter.db"), "interrupted replacement");
        LibraryBackup.ApplyPendingRestore(_directory);
        using var database = OpenDatabase();
        using var command = database.CreateCommand();
        command.CommandText = "SELECT Title FROM Songs";
        Assert.Equal("Original", command.ExecuteScalar());
    }

    [Fact]
    public void MigrationPreservesLegacyRowsAndIsRepeatable()
    {
        using var database = OpenDatabase();
        SchemaMigration.Apply(database, _ => { });
        SchemaMigration.Apply(database, _ => throw new Exception("Must not reapply"));
        using var command = database.CreateCommand();
        command.CommandText = "SELECT Title || ':' || Status || ':' || BranchId FROM Songs";
        Assert.Equal("Original:new:", command.ExecuteScalar());
    }

    [Fact]
    public void FailedMigrationRollsBackDataAndVersion()
    {
        using var database = OpenDatabase();
        Assert.Throws<InvalidOperationException>(() => SchemaMigration.Apply(database, transaction =>
        {
            using var change = database.CreateCommand();
            change.Transaction = transaction;
            change.CommandText = "UPDATE Songs SET Title = 'Should roll back'";
            change.ExecuteNonQuery();
            throw new InvalidOperationException("Simulated migration failure");
        }));
        using var command = database.CreateCommand();
        command.CommandText = "SELECT Title FROM Songs";
        Assert.Equal("Original", command.ExecuteScalar());
        command.CommandText = "PRAGMA user_version";
        Assert.Equal(0L, command.ExecuteScalar());
    }

    [Fact]
    public void FutureSchemaIsRejectedWithoutDowngrade()
    {
        using var database = OpenDatabase();
        using var command = database.CreateCommand();
        command.CommandText = "PRAGMA user_version=999";
        command.ExecuteNonQuery();
        Assert.Throws<InvalidOperationException>(() => SchemaMigration.Apply(database, _ => { }));
    }

    private SqliteConnection OpenDatabase()
    {
        var database = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_directory, "gopresenter.db"), Pooling = false
        }.ToString());
        database.Open();
        return database;
    }

    public void Dispose() => Directory.Delete(_directory, true);
}
