using System.IO;
using System.Net.NetworkInformation;
using System.Reflection;
using GoPresenter.Models;
using GoPresenter.Repositories;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace GoPresenter.Data
{
    /// <summary>
    /// Keeps the local Songs table in step with the shared remote PostgreSQL song library,
    /// so every branch sees songs added elsewhere.
    ///
    /// A sync pushes local changes first (Status 'new' / 'modified' / 'deleted'), then pulls every
    /// remote row whose <c>rev</c> is above the last one seen. Runs at startup, shortly after any
    /// local song change, when the network comes back, and every few minutes. Offline is not an
    /// error: the pending changes simply wait for the next attempt.
    ///
    /// Lyrics, titles and tags are copied verbatim in both directions (no trimming or newline
    /// changes) so slide breaks and line layout look the same on every machine.
    /// </summary>
    public static class SongSyncService
    {
        /// <summary>Setting that overrides the built-in connection (postgres:// URL or Npgsql string).</summary>
        public const string ConnectionSettingKey = "RemoteSongDb";
        private const string LastRevSettingKey = "RemoteSongDbLastRev";

        private static readonly TimeSpan Debounce     = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(5);

        private static readonly SemaphoreSlim RunLock = new(1, 1);
        private static readonly object Gate = new();
        private static Timer? _debounceTimer;
        private static Timer? _pollTimer;
        private static string? _connectionString;

        /// <summary>Raised (on a background thread) after a pull changed the local song library.</summary>
        public static event Action? SongsChanged;

        /// <summary>Starts the startup sync and the background triggers. Call once after <see cref="DatabaseService.Initialize"/>.</summary>
        public static void Start()
        {
            _connectionString = ResolveConnectionString();
            if (_connectionString == null)
            {
                Log("no remote connection configured; song sync disabled");
                return;
            }

            NetworkChange.NetworkAvailabilityChanged += (_, e) => { if (e.IsAvailable) RequestSync(); };
            _pollTimer = new Timer(_ => _ = SyncNowAsync(), null, TimeSpan.Zero, PollInterval);
        }

        /// <summary>Schedules a sync a few seconds from now; repeated calls collapse into one run.</summary>
        public static void RequestSync()
        {
            if (_connectionString == null) return;
            lock (Gate)
            {
                _debounceTimer ??= new Timer(_ => _ = SyncNowAsync());
                _debounceTimer.Change(Debounce, Timeout.InfiniteTimeSpan);
            }
        }

        /// <summary>Pushes local changes and pulls remote ones. Returns false when the remote could not be reached.</summary>
        public static async Task<bool> SyncNowAsync()
        {
            if (_connectionString == null) return false;
            if (!NetworkInterface.GetIsNetworkAvailable()) return false;

            await RunLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await using var remote = new NpgsqlConnection(_connectionString);
                await remote.OpenAsync().ConfigureAwait(false);
                await EnsureRemoteSchemaAsync(remote).ConfigureAwait(false);

                using var local = DatabaseService.OpenConnection();
                int pushed = await PushAsync(local, remote).ConfigureAwait(false);
                int pulled = await PullAsync(local, remote).ConfigureAwait(false);

                Log($"sync done: pushed {pushed}, pulled {pulled}");
                if (pulled > 0) SongsChanged?.Invoke();
                return true;
            }
            catch (Exception ex) when (ex is NpgsqlException or SqliteException or IOException
                                          or TimeoutException or System.Net.Sockets.SocketException)
            {
                Log($"sync skipped: {ex.Message}");
                return false;
            }
            catch (Exception ex)
            {
                Log($"sync failed: {ex}");
                return false;
            }
            finally
            {
                RunLock.Release();
            }
        }

        // ── Remote schema ─────────────────────────────────────────────────────

        private static async Task EnsureRemoteSchemaAsync(NpgsqlConnection remote)
        {
            // rev comes from one sequence and is bumped on every write, so "rev > last seen"
            // finds everything that changed since a client's previous pull.
            const string sql = """
                CREATE SEQUENCE IF NOT EXISTS songs_rev_seq;
                CREATE TABLE IF NOT EXISTS songs (
                    id         uuid        PRIMARY KEY DEFAULT gen_random_uuid(),
                    title      text        NOT NULL,
                    artist     text        NOT NULL DEFAULT '',
                    lyrics     text        NOT NULL DEFAULT '',
                    tags       text        NOT NULL DEFAULT '',
                    deleted    boolean     NOT NULL DEFAULT false,
                    created_at timestamptz NOT NULL DEFAULT now(),
                    updated_at timestamptz NOT NULL DEFAULT now(),
                    rev        bigint      NOT NULL DEFAULT nextval('songs_rev_seq')
                );
                CREATE INDEX IF NOT EXISTS songs_rev_idx ON songs (rev);

                CREATE OR REPLACE FUNCTION songs_bump_rev() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    NEW.rev        := nextval('songs_rev_seq');
                    NEW.updated_at := now();
                    RETURN NEW;
                END $$;

                DO $$
                BEGIN
                    IF NOT EXISTS (SELECT 1 FROM pg_trigger WHERE tgname = 'songs_bump_rev') THEN
                        CREATE TRIGGER songs_bump_rev BEFORE UPDATE ON songs
                            FOR EACH ROW EXECUTE FUNCTION songs_bump_rev();
                    END IF;
                END $$;
                """;
            await using var cmd = new NpgsqlCommand(sql, remote);
            await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        // ── Push ──────────────────────────────────────────────────────────────

        private static async Task<int> PushAsync(SqliteConnection local, NpgsqlConnection remote)
        {
            var pending = new List<Song>();
            using (var cmd = local.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT Id, Title, Artist, Lyrics, Tags, RemoteId, Status, UpdatedAt
                    FROM   Songs WHERE Status <> 'synced'
                    """;
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    pending.Add(new Song
                    {
                        Id        = r.GetInt32(0),
                        Title     = r.GetString(1),
                        Artist    = r.IsDBNull(2) ? string.Empty : r.GetString(2),
                        Lyrics    = r.IsDBNull(3) ? string.Empty : r.GetString(3),
                        Tags      = r.IsDBNull(4) ? string.Empty : r.GetString(4),
                        RemoteId  = r.IsDBNull(5) ? string.Empty : r.GetString(5),
                        Status    = r.GetString(6),
                        UpdatedAt = r.GetString(7),
                    });
                }
            }

            int count = 0;
            foreach (var song in pending)
            {
                if (song.Status == SongStatus.Deleted)
                {
                    if (song.RemoteId.Length > 0)
                    {
                        await using var del = new NpgsqlCommand(
                            "UPDATE songs SET deleted = true WHERE id = @id AND NOT deleted", remote);
                        del.Parameters.AddWithValue("id", Guid.Parse(song.RemoteId));
                        await del.ExecuteNonQueryAsync().ConfigureAwait(false);
                    }
                    Exec(local, "DELETE FROM Songs WHERE Id = @id AND Status = 'deleted'", ("@id", song.Id));
                    count++;
                    continue;
                }

                string? remoteId = song.RemoteId.Length > 0 ? song.RemoteId : null;
                if (remoteId != null)
                {
                    await using var upd = new NpgsqlCommand("""
                        UPDATE songs SET title = @title, artist = @artist, lyrics = @lyrics, tags = @tags, deleted = false
                        WHERE id = @id
                        """, remote);
                    BindRemote(upd, song);
                    upd.Parameters.AddWithValue("id", Guid.Parse(remoteId));
                    if (await upd.ExecuteNonQueryAsync().ConfigureAwait(false) == 0) remoteId = null; // gone remotely: re-create
                }

                if (remoteId == null)
                {
                    // Another branch may already have uploaded the very same song — link to it instead of duplicating.
                    await using var find = new NpgsqlCommand("""
                        SELECT id FROM songs
                        WHERE NOT deleted AND lower(title) = lower(@title) AND lyrics = @lyrics
                        ORDER BY rev LIMIT 1
                        """, remote);
                    BindRemote(find, song);
                    if (await find.ExecuteScalarAsync().ConfigureAwait(false) is Guid existing)
                    {
                        remoteId = existing.ToString();
                    }
                    else
                    {
                        await using var ins = new NpgsqlCommand("""
                            INSERT INTO songs (title, artist, lyrics, tags) VALUES (@title, @artist, @lyrics, @tags)
                            RETURNING id
                            """, remote);
                        BindRemote(ins, song);
                        remoteId = ((Guid)(await ins.ExecuteScalarAsync().ConfigureAwait(false))!).ToString();
                    }
                }

                // Only mark synced if the song was not edited while we were uploading it;
                // an edit made meanwhile stays pending (as 'modified', since it now exists remotely).
                Exec(local, """
                    UPDATE Songs
                    SET    RemoteId = @rid,
                           Status   = CASE WHEN Status = 'deleted' THEN 'deleted'
                                           WHEN UpdatedAt = @u   THEN 'synced'
                                           ELSE 'modified' END
                    WHERE  Id = @id
                    """, ("@rid", remoteId), ("@u", song.UpdatedAt), ("@id", song.Id));
                count++;
            }
            return count;
        }

        // ── Pull ──────────────────────────────────────────────────────────────

        private static async Task<int> PullAsync(SqliteConnection local, NpgsqlConnection remote)
        {
            long lastRev = long.TryParse(SettingsRepository.GetValue(LastRevSettingKey), out var v) ? v : 0;

            var rows = new List<(string Id, string Title, string Artist, string Lyrics, string Tags, bool Deleted, DateTime Created, long Rev)>();
            await using (var cmd = new NpgsqlCommand("""
                SELECT id, title, artist, lyrics, tags, deleted, created_at, rev
                FROM   songs WHERE rev > @rev ORDER BY rev
                """, remote))
            {
                cmd.Parameters.AddWithValue("rev", lastRev);
                await using var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
                while (await r.ReadAsync().ConfigureAwait(false))
                    rows.Add((r.GetGuid(0).ToString(), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                              r.GetBoolean(5), r.GetDateTime(6), r.GetInt64(7)));
            }
            if (rows.Count == 0) return 0;

            int changed = 0;
            using (var tx = local.BeginTransaction())
            {
                foreach (var row in rows)
                {
                    // Local Status for this remote song, or null when we don't have it.
                    string? status;
                    using (var find = local.CreateCommand())
                    {
                        find.Transaction = tx;
                        find.CommandText = "SELECT Status FROM Songs WHERE RemoteId = @rid";
                        find.Parameters.AddWithValue("@rid", row.Id);
                        status = find.ExecuteScalar() as string;
                    }

                    if (row.Deleted)
                    {
                        if (status != null)
                            changed += Exec(local, "DELETE FROM Songs WHERE RemoteId = @rid", tx, ("@rid", row.Id));
                        continue;
                    }

                    if (status == null)
                    {
                        changed += Exec(local, """
                            INSERT INTO Songs (Title, Artist, Lyrics, Tags, RemoteId, Status, CreatedAt, UpdatedAt)
                            VALUES (@title, @artist, @lyrics, @tags, @rid, 'synced', @created, datetime('now'))
                            """, tx,
                            ("@title", row.Title), ("@artist", row.Artist), ("@lyrics", row.Lyrics), ("@tags", row.Tags),
                            ("@rid", row.Id), ("@created", row.Created.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss")));
                    }
                    else if (status == SongStatus.Synced)
                    {
                        // Unpushed local edits win; they go up on the next push.
                        changed += Exec(local, """
                            UPDATE Songs SET Title = @title, Artist = @artist, Lyrics = @lyrics, Tags = @tags, UpdatedAt = datetime('now')
                            WHERE RemoteId = @rid AND Status = 'synced'
                              AND (Title <> @title OR IFNULL(Artist,'') <> @artist OR IFNULL(Lyrics,'') <> @lyrics OR IFNULL(Tags,'') <> @tags)
                            """, tx,
                            ("@title", row.Title), ("@artist", row.Artist), ("@lyrics", row.Lyrics), ("@tags", row.Tags),
                            ("@rid", row.Id));
                    }
                }
                tx.Commit();
            }

            SettingsRepository.SetValue(LastRevSettingKey, rows[^1].Rev.ToString());
            return changed;
        }

        // ── Helpers ───────────────────────────────────────────────────────────

        private static void BindRemote(NpgsqlCommand cmd, Song s)
        {
            cmd.Parameters.AddWithValue("title",  s.Title);
            cmd.Parameters.AddWithValue("artist", s.Artist);
            cmd.Parameters.AddWithValue("lyrics", s.Lyrics);
            cmd.Parameters.AddWithValue("tags",   s.Tags);
        }

        private static int Exec(SqliteConnection conn, string sql, params (string Name, object Value)[] args)
            => Exec(conn, sql, null, args);

        private static int Exec(SqliteConnection conn, string sql, SqliteTransaction? tx, params (string Name, object Value)[] args)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
            return cmd.ExecuteNonQuery();
        }

        /// <summary>
        /// The connection comes from the <see cref="ConnectionSettingKey"/> setting, else from the
        /// RemoteDb.txt embedded at build time (kept out of git so the password isn't published).
        /// </summary>
        private static string? ResolveConnectionString()
        {
            var raw = SettingsRepository.GetValue(ConnectionSettingKey);
            if (string.IsNullOrWhiteSpace(raw))
            {
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("GoPresenter.RemoteDb.txt");
                if (stream == null) return null;
                raw = new StreamReader(stream).ReadToEnd();
            }
            raw = raw.Trim();
            return raw.Length == 0 ? null : ToNpgsql(raw);
        }

        /// <summary>Converts a postgres://user:pass@host:port/db?sslmode=require URL to an Npgsql connection string.</summary>
        internal static string ToNpgsql(string raw)
        {
            if (!raw.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
                !raw.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
                return raw;

            var uri = new Uri(raw);
            var userInfo = uri.UserInfo.Split(':', 2);
            var b = new NpgsqlConnectionStringBuilder
            {
                Host     = uri.Host,
                Port     = uri.IsDefaultPort || uri.Port <= 0 ? 5432 : uri.Port,
                Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
                Username = Uri.UnescapeDataString(userInfo[0]),
                Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : null,
                Timeout  = 10,
                CommandTimeout = 30,
            };
            foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = pair.Split('=', 2);
                if (kv[0].Equals("sslmode", StringComparison.OrdinalIgnoreCase) && kv.Length == 2 &&
                    Enum.TryParse<SslMode>(kv[1].Replace("-", ""), true, out var mode))
                    b.SslMode = mode;
            }
            return b.ConnectionString;
        }

        private static void Log(string message) => System.Diagnostics.Debug.WriteLine($"[SongSync] {message}");
    }
}
