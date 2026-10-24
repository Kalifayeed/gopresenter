using LiteDB;
using Microsoft.Data.Sqlite;
using System.IO;

namespace GoPresenter.Data
{
    /// <summary>
    /// Central database service for GoPresenter.
    ///
    /// • SQLite  (via Microsoft.Data.Sqlite) – relational data:
    ///     Songs, Scripture references, Announcements, Playlists.
    ///
    /// • LiteDB  – document / blob data:
    ///     Themes, Media metadata, Settings, cached thumbnails.
    /// </summary>
    public static class DatabaseService
    {
        // ── Paths ─────────────────────────────────────────────────────────────
        private static readonly string AppDataDir =
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "GoPresenter");

        private static readonly string SqlitePath  = Path.Combine(AppDataDir, "gopresenter.db");
        private static readonly string LiteDbPath  = Path.Combine(AppDataDir, "gopresenter_docs.litedb");

        // ── Connections ───────────────────────────────────────────────────────
        private static SqliteConnection? _sqlite;
        private static LiteDatabase?     _liteDb;

        /// <summary>Shared SQLite connection (keep-alive, WAL mode).</summary>
        public static SqliteConnection Sqlite
        {
            get
            {
                if (_sqlite is null) throw new InvalidOperationException("DatabaseService not initialized.");
                return _sqlite;
            }
        }

        /// <summary>Shared LiteDB database.</summary>
        public static LiteDatabase LiteDb
        {
            get
            {
                if (_liteDb is null) throw new InvalidOperationException("DatabaseService not initialized.");
                return _liteDb;
            }
        }

        // ── Lifecycle ─────────────────────────────────────────────────────────

        /// <summary>
        /// Opens both databases and creates schema if it doesn't exist yet.
        /// Call once at application startup.
        /// </summary>
        public static void Initialize()
        {
            Directory.CreateDirectory(AppDataDir);

            // ── SQLite ────────────────────────────────────────────────────────
            _sqlite = OpenConnection();

            // Enable WAL for better concurrent reads
            using (var cmd = _sqlite.CreateCommand())
            {
                cmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON;";
                cmd.ExecuteNonQuery();
            }

            CreateSqliteSchema();
            
            // Migrate announcements table
            try
            {
                using var alterCmd = _sqlite.CreateCommand();
                alterCmd.CommandText = "ALTER TABLE Announcements ADD COLUMN ImagePath TEXT;";
                alterCmd.ExecuteNonQuery();
            }
            catch { }

            // Migrate songs table: sync columns. Existing songs start as 'new' so the first sync uploads them.
            AddColumnIfMissing("Songs", "RemoteId", "TEXT");
            AddColumnIfMissing("Songs", "Status",   "TEXT NOT NULL DEFAULT 'new'");
            // BranchId empty = shared with the whole organization; set = only that one branch sees it.
            AddColumnIfMissing("Songs", "BranchId", "TEXT NOT NULL DEFAULT ''");
            using (var idxCmd = _sqlite.CreateCommand())
            {
                idxCmd.CommandText = """
                    CREATE INDEX IF NOT EXISTS idx_songs_status ON Songs(Status);
                    CREATE UNIQUE INDEX IF NOT EXISTS idx_songs_remote ON Songs(RemoteId) WHERE RemoteId IS NOT NULL;
                    """;
                idxCmd.ExecuteNonQuery();
            }

            // ── LiteDB ────────────────────────────────────────────────────────
            _liteDb = new LiteDatabase(LiteDbPath);
            CreateLiteDbSchema();

            System.Diagnostics.Debug.WriteLine("[DB] Databases initialized.");

            // Ensure Bible versions are seeded on startup
            Task.Run(async () =>
            {
                // KJV first: it is the default translation the Scripture view waits on.
                var versions = new[] { "KJV", "NIV", "NLT", "AMP", "NKJV", "ESV", "NASB", "MSG", "TPT" };
                foreach (var version in versions)
                {
                    try
                    {
                        await GoPresenter.Repositories.ScriptureRepository.SeedVersionAsync(version);
                        System.Diagnostics.Debug.WriteLine($"[DB] Seeded version: {version}");
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[DB] Error seeding {version}: {ex.Message}");
                    }
                }
            });
        }

        /// <summary>
        /// Opens a new SQLite connection to the application database.
        /// The shared <see cref="Sqlite"/> connection belongs to the UI thread; background
        /// work (Bible downloads, searches) must use its own connection, because a
        /// SqliteConnection is not thread-safe and an open transaction on it would make
        /// every UI query fail with "pending local transaction".
        /// </summary>
        public static SqliteConnection OpenConnection()
        {
            // Default Timeout = seconds a command waits on a locked database before failing.
            var conn = new SqliteConnection($"Data Source={SqlitePath};Default Timeout=120");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA busy_timeout=120000;";
            cmd.ExecuteNonQuery();
            return conn;
        }

        /// <summary>Cleanly closes both databases. Call on application exit.</summary>
        public static void Shutdown()
        {
            try { _sqlite?.Close(); } catch { }
            try { _sqlite?.Dispose(); } catch { }
            _sqlite = null;

            try { _liteDb?.Dispose(); } catch { }
            _liteDb = null;
        }

        // ── Schema creation ───────────────────────────────────────────────────

        private static void AddColumnIfMissing(string table, string column, string definition)
        {
            using var check = _sqlite!.CreateCommand();
            check.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = @col";
            check.Parameters.AddWithValue("@col", column);
            if (Convert.ToInt32(check.ExecuteScalar()) > 0) return;

            using var alter = _sqlite.CreateCommand();
            alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition};";
            alter.ExecuteNonQuery();
        }

        private static void CreateSqliteSchema()
        {
            using var cmd = _sqlite!.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS Songs (
                    Id          INTEGER PRIMARY KEY AUTOINCREMENT,
                    Title       TEXT    NOT NULL,
                    Artist      TEXT,
                    Lyrics      TEXT,
                    Tags        TEXT,
                    CreatedAt   TEXT    NOT NULL DEFAULT (datetime('now')),
                    UpdatedAt   TEXT    NOT NULL DEFAULT (datetime('now')),
                    RemoteId    TEXT,
                    Status      TEXT    NOT NULL DEFAULT 'new' -- 'synced' | 'new' | 'modified' | 'deleted'
                );

                CREATE TABLE IF NOT EXISTS ScriptureVerses (
                    Id          INTEGER PRIMARY KEY AUTOINCREMENT,
                    Book        TEXT    NOT NULL,
                    Chapter     INTEGER NOT NULL,
                    Verse       INTEGER NOT NULL,
                    Text        TEXT    NOT NULL,
                    Translation TEXT    NOT NULL DEFAULT 'KJV'
                );

                CREATE TABLE IF NOT EXISTS Announcements (
                    Id          INTEGER PRIMARY KEY AUTOINCREMENT,
                    Title       TEXT    NOT NULL,
                    Body        TEXT,
                    StartDate   TEXT,
                    EndDate     TEXT,
                    IsActive    INTEGER NOT NULL DEFAULT 1,
                    ImagePath   TEXT
                );

                CREATE TABLE IF NOT EXISTS Playlists (
                    Id          INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name        TEXT    NOT NULL,
                    Description TEXT,
                    CreatedAt   TEXT    NOT NULL DEFAULT (datetime('now'))
                );

                CREATE TABLE IF NOT EXISTS PlaylistItems (
                    Id           INTEGER PRIMARY KEY AUTOINCREMENT,
                    PlaylistId   INTEGER NOT NULL REFERENCES Playlists(Id) ON DELETE CASCADE,
                    ItemType     TEXT    NOT NULL, -- 'song' | 'scripture' | 'media' | 'announcement'
                    ItemId       INTEGER NOT NULL,
                    SortOrder    INTEGER NOT NULL DEFAULT 0
                );
                """;
            cmd.ExecuteNonQuery();

            // Standard indexes for browsing
            using var idxCmd = _sqlite.CreateCommand();
            idxCmd.CommandText = """
                CREATE INDEX IF NOT EXISTS idx_scripture_book_ch ON ScriptureVerses(Book, Chapter);
                CREATE INDEX IF NOT EXISTS idx_scripture_translation ON ScriptureVerses(Translation);
                """;
            idxCmd.ExecuteNonQuery();

            // FTS5 virtual table for fast full-text search
            // We create it as a content table backed by ScriptureVerses so no data duplication.
            // The table is rebuilt lazily on first search if missing.
            using var ftsCmd = _sqlite.CreateCommand();
            ftsCmd.CommandText = """
                CREATE VIRTUAL TABLE IF NOT EXISTS ScriptureVersesFts
                USING fts5(
                    Text,
                    Book UNINDEXED,
                    Chapter UNINDEXED,
                    Verse UNINDEXED,
                    Translation UNINDEXED,
                    content='ScriptureVerses',
                    content_rowid='Id',
                    tokenize='porter unicode61 remove_diacritics 2'
                );
                """;
            try { ftsCmd.ExecuteNonQuery(); } catch { /* FTS5 may not be available in all builds */ }
        }

        /// <summary>
        /// Rebuilds the FTS5 index from the ScriptureVerses table.
        /// Call after seeding a new translation.
        /// </summary>
        public static void RebuildFts5Index(SqliteConnection? connection = null)
        {
            try
            {
                using var cmd = (connection ?? _sqlite!).CreateCommand();
                cmd.CommandText = "INSERT INTO ScriptureVersesFts(ScriptureVersesFts) VALUES('rebuild');";
                cmd.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DB] FTS5 rebuild failed (non-critical): {ex.Message}");
            }
        }

        private static void CreateLiteDbSchema()
        {
            // Ensure collections exist with indexes
            var themes = _liteDb!.GetCollection<ThemeDocument>("themes");
            themes.EnsureIndex(t => t.Name, unique: true);

            var settings = _liteDb.GetCollection<SettingDocument>("settings");
            settings.EnsureIndex(s => s.Key, unique: true);

            var media = _liteDb.GetCollection<MediaDocument>("media");
            media.EnsureIndex(m => m.FilePath);
        }
    }

    // ── LiteDB document models ─────────────────────────────────────────────────

    /// <summary>Slide / presentation theme stored in LiteDB.</summary>
    public class ThemeDocument
    {
        public ObjectId Id          { get; set; } = ObjectId.NewObjectId();
        public string   Name        { get; set; } = string.Empty;
        public string?  BackgroundImagePath { get; set; }
        public bool     IsDefault   { get; set; } = false;
    }

    /// <summary>Application setting key/value pair.</summary>
    public class SettingDocument
    {
        public ObjectId Id    { get; set; } = ObjectId.NewObjectId();
        public string   Key   { get; set; } = string.Empty;
        public string   Value { get; set; } = string.Empty;
    }

    /// <summary>Media file metadata (images, videos, audio).</summary>
    public class MediaDocument
    {
        public ObjectId Id            { get; set; } = ObjectId.NewObjectId();
        public string   FilePath      { get; set; } = string.Empty;
        /// <summary>Optional user-friendly label. Falls back to the filename when empty.</summary>
        public string?  DisplayName   { get; set; }
        public string   MediaType     { get; set; } = "video"; // video | image | audio
        public string?  ThumbnailB64  { get; set; }
        public long     FileSizeBytes { get; set; }
        public DateTime AddedAt       { get; set; } = DateTime.UtcNow;
    }
}
