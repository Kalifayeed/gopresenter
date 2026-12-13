using System.IO;
using System.Security.Cryptography;
using JsonSerializer = System.Text.Json.JsonSerializer;
using LiteDB;
using Microsoft.Data.Sqlite;

namespace GoPresenter.Helpers;

public static class LibraryBackup
{
    private static readonly string[] DataFiles = ["gopresenter.db", "gopresenter_docs.litedb", "last_schedule.json"];
    private static readonly string[] Sidecars = ["gopresenter.db-wal", "gopresenter.db-shm", "gopresenter_docs-log.litedb"];
    public sealed record Manifest(int Format, string Version, DateTimeOffset CreatedUtc, Dictionary<string, string> Hashes);
    private sealed record RestoreJournal(string RollbackFolder, string[] ExistingFiles);

    public static string Create(string dataDirectory, LiteDatabase? liveDocuments = null)
    {
        string root = Path.Combine(dataDirectory, "Backups");
        Directory.CreateDirectory(root);
        string name = $"backup-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}-{Guid.NewGuid():N}";
        string pending = Path.Combine(root, name + ".pending");
        string completed = Path.Combine(root, name);
        Directory.CreateDirectory(pending);
        string sourceSqlite = Path.Combine(dataDirectory, DataFiles[0]);
        using (var source = OpenSqlite(sourceSqlite, true))
        using (var target = OpenSqlite(Path.Combine(pending, DataFiles[0]), false))
            source.BackupDatabase(target);

        LiteDatabase? ownedDocuments = null;
        bool readTransaction = false;
        try
        {
            var documents = liveDocuments ?? (ownedDocuments = new LiteDatabase(new ConnectionString
            {
                Filename = Path.Combine(dataDirectory, DataFiles[1]), ReadOnly = true
            }));
            if (liveDocuments != null) readTransaction = documents.BeginTrans();
            using var target = new LiteDatabase(Path.Combine(pending, DataFiles[1]));
            foreach (string collectionName in documents.GetCollectionNames().ToArray())
            {
                var collection = documents.GetCollection(collectionName);
                var destination = target.GetCollection(collectionName);
                destination.InsertBulk(collection.FindAll());
            }
            target.GetCollection("themes").EnsureIndex("Name", true);
            target.GetCollection("settings").EnsureIndex("Key", true);
            target.GetCollection("media").EnsureIndex("FilePath");
            target.Checkpoint();
        }
        finally
        {
            if (readTransaction) liveDocuments!.Rollback();
            ownedDocuments?.Dispose();
        }

        string schedule = Path.Combine(dataDirectory, DataFiles[2]);
        if (File.Exists(schedule)) File.Copy(schedule, Path.Combine(pending, DataFiles[2]));
        var hashes = DataFiles.Where(file => File.Exists(Path.Combine(pending, file)))
            .ToDictionary(file => file, file => Hash(Path.Combine(pending, file)));
        File.WriteAllText(Path.Combine(pending, "manifest.json"), JsonSerializer.Serialize(
            new Manifest(1, AppPaths.Version, DateTimeOffset.UtcNow, hashes)));
        Verify(pending);
        Directory.Move(pending, completed);
        AppLog.Write("backup", "Library backup created and verified.");
        return completed;
    }

    public static Manifest Verify(string backupDirectory)
    {
        var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(Path.Combine(backupDirectory, "manifest.json")))
            ?? throw new InvalidDataException("Missing backup manifest.");
        if (manifest.Format != 1 || manifest.Hashes == null ||
            !manifest.Hashes.ContainsKey(DataFiles[0]) || !manifest.Hashes.ContainsKey(DataFiles[1]) ||
            manifest.Hashes.Keys.Any(file => !DataFiles.Contains(file, StringComparer.Ordinal)))
            throw new InvalidDataException("Unrecognized backup format or file names.");
        foreach (var entry in manifest.Hashes)
            if (!string.Equals(Hash(Path.Combine(backupDirectory, entry.Key)), entry.Value, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The backup integrity check failed. The original library has not been changed.");
        if (manifest.Hashes.ContainsKey(DataFiles[2]))
        {
            using var schedule = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(backupDirectory, DataFiles[2])));
            if (!schedule.RootElement.TryGetProperty("Version", out var version) || version.GetInt32() != 1)
                throw new InvalidDataException("Unsupported schedule backup format.");
        }

        using (var connection = OpenSqlite(Path.Combine(backupDirectory, DataFiles[0]), true))
        {
            using var check = connection.CreateCommand();
            check.CommandText = "PRAGMA quick_check";
            if (!string.Equals(check.ExecuteScalar()?.ToString(), "ok", StringComparison.Ordinal))
                throw new InvalidDataException("The backup database did not pass its integrity check.");
            check.CommandText = "PRAGMA user_version";
            if (Convert.ToInt32(check.ExecuteScalar()) > Data.SchemaMigration.CurrentVersion)
                throw new InvalidDataException("Use a newer GoPresenter to restore this backup.");
            check.CommandText = "SELECT COUNT(*) FROM Songs";
            check.ExecuteScalar();
        }
        using var documents = new LiteDatabase(new ConnectionString
        {
            Filename = Path.Combine(backupDirectory, DataFiles[1]), ReadOnly = true
        });
        foreach (string collection in documents.GetCollectionNames())
            foreach (var document in documents.GetCollection(collection).FindAll()) _ = document.Count;
        return manifest;
    }

    public static string? Latest(string dataDirectory) => Directory.Exists(Path.Combine(dataDirectory, "Backups"))
        ? Directory.EnumerateDirectories(Path.Combine(dataDirectory, "Backups"), "backup-*")
            .Where(path => !path.EndsWith(".pending", StringComparison.Ordinal) && File.Exists(Path.Combine(path, "manifest.json")))
            .OrderByDescending(Directory.GetCreationTimeUtc).ThenByDescending(path => path, StringComparer.Ordinal).FirstOrDefault()
        : null;

    public static void CreateIfDue(string dataDirectory)
    {
        if (!File.Exists(Path.Combine(dataDirectory, DataFiles[0])) || !File.Exists(Path.Combine(dataDirectory, DataFiles[1]))) return;
        string? latest = Latest(dataDirectory);
        if (latest != null)
        {
            try
            {
                var manifest = Verify(latest);
                if (manifest.Version == AppPaths.Version && DateTimeOffset.UtcNow - manifest.CreatedUtc < TimeSpan.FromDays(1)) return;
            }
            catch (Exception exception)
            {
                AppLog.Write("backup", "Previous backup verification failed; creating a fresh snapshot.", exception);
            }
        }
        Create(dataDirectory);
    }

    public static void QueueRestore(string dataDirectory, string backupDirectory)
    {
        Verify(backupDirectory);
        string request = Path.Combine(dataDirectory, "restore-request.json");
        File.WriteAllText(request + ".tmp", JsonSerializer.Serialize(Path.GetFullPath(backupDirectory)));
        File.Move(request + ".tmp", request, true);
    }

    public static void ApplyPendingRestore(string dataDirectory)
    {
        string journalPath = Path.Combine(dataDirectory, "restore-journal.json");
        string requestPath = Path.Combine(dataDirectory, "restore-request.json");
        if (File.Exists(journalPath))
        {
            RollBack(dataDirectory, journalPath);
            File.Delete(requestPath);
            AppLog.Write("restore", "Recovered the previous library after an interrupted restore.");
            return;
        }
        if (!File.Exists(requestPath)) return;
        string backupDirectory = JsonSerializer.Deserialize<string>(File.ReadAllText(requestPath))
            ?? throw new InvalidDataException("Invalid restore request.");
        var manifest = Verify(backupDirectory);
        string rollbackName = "restore-safety-" + Guid.NewGuid().ToString("N");
        string rollbackDirectory = Path.Combine(dataDirectory, rollbackName);
        Directory.CreateDirectory(rollbackDirectory);
        var existing = DataFiles.Concat(Sidecars).Where(file => File.Exists(Path.Combine(dataDirectory, file))).ToArray();
        foreach (string file in existing) File.Copy(Path.Combine(dataDirectory, file), Path.Combine(rollbackDirectory, file));
        File.WriteAllText(journalPath + ".tmp", JsonSerializer.Serialize(new RestoreJournal(rollbackName, existing)));
        File.Move(journalPath + ".tmp", journalPath);
        try
        {
            foreach (string file in Sidecars) File.Delete(Path.Combine(dataDirectory, file));
            foreach (string file in DataFiles)
            {
                if (manifest.Hashes.ContainsKey(file)) File.Copy(Path.Combine(backupDirectory, file), Path.Combine(dataDirectory, file), true);
                else File.Delete(Path.Combine(dataDirectory, file));
            }
            File.Delete(requestPath);
            File.Delete(journalPath);
            AppLog.Write("restore", "Library restored. Pre-restore safety copy retained.");
        }
        catch
        {
            RollBack(dataDirectory, journalPath);
            File.Delete(requestPath);
            throw;
        }
    }

    private static void RollBack(string dataDirectory, string journalPath)
    {
        var journal = JsonSerializer.Deserialize<RestoreJournal>(File.ReadAllText(journalPath))
            ?? throw new InvalidDataException("Invalid restore journal.");
        if (!journal.RollbackFolder.StartsWith("restore-safety-", StringComparison.Ordinal) ||
            Path.GetFileName(journal.RollbackFolder) != journal.RollbackFolder ||
            journal.ExistingFiles.Any(file => !DataFiles.Concat(Sidecars).Contains(file)))
            throw new InvalidDataException("Invalid restore safety paths.");
        foreach (string file in DataFiles.Concat(Sidecars))
        {
            if (journal.ExistingFiles.Contains(file))
                File.Copy(Path.Combine(dataDirectory, journal.RollbackFolder, file), Path.Combine(dataDirectory, file), true);
            else File.Delete(Path.Combine(dataDirectory, file));
        }
        File.Delete(journalPath);
    }

    private static SqliteConnection OpenSqlite(string path, bool readOnly)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            Pooling = false, DefaultTimeout = 10
        }.ToString());
        connection.Open();
        return connection;
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
