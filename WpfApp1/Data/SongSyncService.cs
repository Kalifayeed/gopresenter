using System.IO;
using System.Net.NetworkInformation;
using GoPresenter.Models;
using GoPresenter.Repositories;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace GoPresenter.Data
{
    /// <summary>
    /// Keeps the local Songs table in step with the shared remote PostgreSQL song library,
    /// so every branch of the same organization sees songs added elsewhere.
    ///
    /// Every song belongs to exactly one organization (<see cref="TenantService"/>), and is either
    /// shared with every branch of that organization or kept to the one branch that created it
    /// (<see cref="Song.BranchId"/>). A sync pushes local changes first (Status 'new' / 'modified' /
    /// 'deleted'), then pulls every remote row in scope whose <c>rev</c> is above the last one seen.
    /// Runs at startup, shortly after any local song change, when the network comes back, and every
    /// few minutes. Offline is not an error: the pending changes simply wait for the next attempt, and
    /// a sync quietly does nothing until an organization has been set up (<see cref="TenantService.IsConfigured"/>).
    ///
    /// Lyrics, titles and tags are copied verbatim in both directions (no trimming or newline
    /// changes) so slide breaks and line layout look the same on every machine.
    /// </summary>
    public static class SongSyncService
    {
        private const string LastRevSettingKeyPrefix = "RemoteSongDbLastRev";

        private static readonly TimeSpan Debounce     = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(5);

        private static readonly SemaphoreSlim RunLock = new(1, 1);
        private static readonly object Gate = new();
        private static Timer? _debounceTimer;
        private static Timer? _pollTimer;
        private static bool _started;

        public static string Status { get; private set; } = "Not started";
        public static DateTimeOffset? LastSuccessUtc { get; private set; }

        /// <summary>Raised (on a background thread) after a pull changed the local song library.</summary>
        public static event Action? SongsChanged;

        /// <summary>Starts the background triggers (poll timer + network-came-back). Call once after <see cref="DatabaseService.Initialize"/>.</summary>
        public static void Start()
        {
            if (_started) return;
            _started = true;
            NetworkChange.NetworkAvailabilityChanged += NetworkAvailabilityChanged;
            _pollTimer = new Timer(_ => _ = SyncNowAsync(), null, TimeSpan.Zero, PollInterval);
        }

        /// <summary>Schedules a sync a few seconds from now; repeated calls collapse into one run.</summary>
        public static void RequestSync()
        {
            lock (Gate)
            {
                if (!_started) return;
                _debounceTimer ??= new Timer(_ => _ = SyncNowAsync());
                _debounceTimer.Change(Debounce, Timeout.InfiniteTimeSpan);
            }
        }

        private static void NetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs args)
        {
            if (args.IsAvailable) RequestSync();
        }

        public static void Stop()
        {
            lock (Gate)
            {
                _started = false;
                NetworkChange.NetworkAvailabilityChanged -= NetworkAvailabilityChanged;
                _pollTimer?.Dispose();
                _debounceTimer?.Dispose();
                _pollTimer = null;
                _debounceTimer = null;
            }
        }

        public static async Task<IDisposable> PauseForMaintenanceAsync()
        {
            await RunLock.WaitAsync();
            return new MaintenanceLease();
        }

        private sealed class MaintenanceLease : IDisposable
        {
            private bool _disposed;
            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                RunLock.Release();
            }
        }

        /// <summary>
        /// Applies the organizations/branches/songs schema to the remote database and backfills any
        /// pre-multitenancy songs (<c>organization_id IS NULL</c>) onto the default organization — a pure
        /// remote-side fix, independent of whether this machine has a local organization configured.
        /// Returns a human-readable summary. Safe to call repeatedly (every statement is idempotent).
        /// </summary>
        public static async Task<string> MigrateRemoteSchemaOnceAsync()
        {
            var connectionString = RemoteConnection.Resolve();
            if (connectionString == null) return "No remote connection configured.";

            try
            {
                await using var remote = new NpgsqlConnection(connectionString);
                await remote.OpenAsync().ConfigureAwait(false);

                await TenantService.EnsureSchemaAsync(remote).ConfigureAwait(false);
                await EnsureRemoteSchemaAsync(remote).ConfigureAwait(false);

                await using var count = new NpgsqlCommand("SELECT count(*) FROM songs WHERE organization_id = @id", remote);
                count.Parameters.AddWithValue("id", TenantService.DefaultOrganizationId);
                var total = (long)(await count.ExecuteScalarAsync().ConfigureAwait(false))!;

                return $"Schema migrated. {total} song(s) now belong to the default organization (RATC).";
            }
            catch (Exception ex) when (RemoteConnection.IsConnectivityException(ex))
            {
                return $"Could not reach the remote database: {ex.Message}";
            }
        }

        /// <summary>Pushes local changes and pulls remote ones. Returns false when nothing could be synced right now.</summary>
        public static async Task<bool> SyncNowAsync()
        {
            var orgId = TenantService.OrganizationId;
            if (orgId == null)
            {
                Status = "No organization configured";
                Log("no organization configured; song sync disabled");
                return false;
            }

            var connectionString = RemoteConnection.Resolve();
            if (connectionString == null)
            {
                Status = "Local mode; cloud connection not configured";
                Log("no remote connection configured; song sync disabled");
                return false;
            }

            if (!NetworkInterface.GetIsNetworkAvailable())
            {
                Status = "Offline; changes remain on this computer";
                return false;
            }

            if (!await RunLock.WaitAsync(0).ConfigureAwait(false)) return false;
            try
            {
                Status = "Synchronizing";
                await using var remote = new NpgsqlConnection(connectionString);
                await remote.OpenAsync().ConfigureAwait(false);

                await TenantService.EnsureSchemaAsync(remote).ConfigureAwait(false);
                await EnsureRemoteSchemaAsync(remote).ConfigureAwait(false);
                await TenantService.EnsureBranchRegisteredAsync(remote).ConfigureAwait(false);

                var branchId = TenantService.BranchId; // known by now unless EnsureBranchRegisteredAsync itself failed

                using var local = DatabaseService.OpenConnection();
                int pushed = await PushAsync(local, remote, orgId.Value, branchId).ConfigureAwait(false);
                int pulled = await PullAsync(local, remote, orgId.Value, branchId).ConfigureAwait(false);

                Log($"sync done: pushed {pushed}, pulled {pulled}");
                LastSuccessUtc = DateTimeOffset.UtcNow;
                Status = "Up to date";
                if (pulled > 0) SongsChanged?.Invoke();
                return true;
            }
            catch (Exception ex) when (RemoteConnection.IsConnectivityException(ex) || ex is SqliteException)
            {
                Status = "Connection unavailable; will retry";
                Log($"sync skipped: {ex.Message}");
                return false;
            }
            catch (Exception ex)
            {
                Status = "Sync failed; see diagnostics";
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
            //
            // organization_id scopes every song to one organization; branch_id is NULL for a song
            // shared with every branch of that organization, or set to keep it to just one branch.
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

                ALTER TABLE songs ADD COLUMN IF NOT EXISTS organization_id uuid REFERENCES organizations(id);
                ALTER TABLE songs ADD COLUMN IF NOT EXISTS branch_id       uuid REFERENCES branches(id);

                UPDATE songs SET organization_id = @defaultOrg WHERE organization_id IS NULL;

                CREATE INDEX IF NOT EXISTS songs_org_idx ON songs (organization_id);
                CREATE INDEX IF NOT EXISTS songs_branch_idx ON songs (branch_id);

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
            cmd.Parameters.AddWithValue("defaultOrg", TenantService.DefaultOrganizationId);
            await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        // ── Push ──────────────────────────────────────────────────────────────

        private static async Task<int> PushAsync(SqliteConnection local, NpgsqlConnection remote, Guid orgId, Guid? branchId)
        {
            var pending = new List<Song>();
            using (var cmd = local.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT Id, Title, Artist, Lyrics, Tags, RemoteId, Status, UpdatedAt, BranchId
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
                        BranchId  = r.IsDBNull(8) ? string.Empty : r.GetString(8),
                    });
                }
            }

            int count = 0;
            foreach (var song in pending)
            {
                // A song scoped to this branch, but this branch has no remote id yet (no network at
                // creation time) — can't push a branch-scoped row without knowing the branch id, so
                // wait for the next sync once EnsureBranchRegisteredAsync has resolved it.
                if (song.BranchId.Length > 0 && branchId == null) continue;

                if (song.Status == SongStatus.Deleted)
                {
                    if (song.RemoteId.Length > 0)
                    {
                        await using var del = new NpgsqlCommand(
                            "UPDATE songs SET deleted = true WHERE id = @id AND organization_id = @org AND NOT deleted", remote);
                        del.Parameters.AddWithValue("id", Guid.Parse(song.RemoteId));
                        del.Parameters.AddWithValue("org", orgId);
                        await del.ExecuteNonQueryAsync().ConfigureAwait(false);
                    }
                    Exec(local, "DELETE FROM Songs WHERE Id = @id AND Status = 'deleted'", ("@id", song.Id));
                    count++;
                    continue;
                }

                object? songBranchParam = song.BranchId.Length > 0 ? Guid.Parse(song.BranchId) : DBNull.Value;

                string? remoteId = song.RemoteId.Length > 0 ? song.RemoteId : null;
                if (remoteId != null)
                {
                    await using var upd = new NpgsqlCommand("""
                        UPDATE songs SET title = @title, artist = @artist, lyrics = @lyrics, tags = @tags,
                               branch_id = @branch, deleted = false
                        WHERE id = @id AND organization_id = @org
                        """, remote);
                    BindRemote(upd, song);
                    upd.Parameters.AddWithValue("branch", songBranchParam);
                    upd.Parameters.AddWithValue("id", Guid.Parse(remoteId));
                    upd.Parameters.AddWithValue("org", orgId);
                    // 0 rows: gone remotely, or it belonged to a different organization (e.g. after
                    // switching organizations) — either way, re-create it fresh under this one.
                    if (await upd.ExecuteNonQueryAsync().ConfigureAwait(false) == 0) remoteId = null;
                }

                if (remoteId == null)
                {
                    // Another branch may already have uploaded the very same song — link to it instead of
                    // duplicating, as long as it's shared at the same scope (org-wide vs. this exact branch).
                    await using var find = new NpgsqlCommand("""
                        SELECT id FROM songs
                        WHERE NOT deleted AND organization_id = @org
                          AND NOT (branch_id IS DISTINCT FROM @branch)
                          AND lower(title) = lower(@title) AND lyrics = @lyrics
                        ORDER BY rev LIMIT 1
                        """, remote);
                    BindRemote(find, song);
                    find.Parameters.AddWithValue("org", orgId);
                    find.Parameters.AddWithValue("branch", songBranchParam);
                    if (await find.ExecuteScalarAsync().ConfigureAwait(false) is Guid existing)
                    {
                        remoteId = existing.ToString();
                    }
                    else
                    {
                        await using var ins = new NpgsqlCommand("""
                            INSERT INTO songs (organization_id, branch_id, title, artist, lyrics, tags)
                            VALUES (@org, @branch, @title, @artist, @lyrics, @tags)
                            RETURNING id
                            """, remote);
                        BindRemote(ins, song);
                        ins.Parameters.AddWithValue("org", orgId);
                        ins.Parameters.AddWithValue("branch", songBranchParam);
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

        private static async Task<int> PullAsync(SqliteConnection local, NpgsqlConnection remote, Guid orgId, Guid? branchId)
        {
            string lastRevKey = $"{LastRevSettingKeyPrefix}:{orgId}";
            long lastRev = long.TryParse(SettingsRepository.GetValue(lastRevKey), out var v) ? v : 0;

            var rows = new List<(string Id, string Title, string Artist, string Lyrics, string Tags, bool Deleted, DateTime Created, long Rev, string BranchId)>();
            await using (var cmd = new NpgsqlCommand("""
                SELECT id, title, artist, lyrics, tags, deleted, created_at, rev, branch_id
                FROM   songs
                WHERE  rev > @rev AND organization_id = @org
                  AND (branch_id IS NULL OR branch_id = @branch)
                ORDER BY rev
                """, remote))
            {
                cmd.Parameters.AddWithValue("rev", lastRev);
                cmd.Parameters.AddWithValue("org", orgId);
                // Branch not registered yet (offline so far): only organization-wide songs are in scope.
                cmd.Parameters.AddWithValue("branch", branchId.HasValue ? (object)branchId.Value : Guid.Empty);
                await using var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
                while (await r.ReadAsync().ConfigureAwait(false))
                    rows.Add((r.GetGuid(0).ToString(), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                              r.GetBoolean(5), r.GetDateTime(6), r.GetInt64(7),
                              r.IsDBNull(8) ? string.Empty : r.GetGuid(8).ToString()));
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
                            INSERT INTO Songs (Title, Artist, Lyrics, Tags, BranchId, RemoteId, Status, CreatedAt, UpdatedAt)
                            VALUES (@title, @artist, @lyrics, @tags, @branch, @rid, 'synced', @created, datetime('now'))
                            """, tx,
                            ("@title", row.Title), ("@artist", row.Artist), ("@lyrics", row.Lyrics), ("@tags", row.Tags),
                            ("@branch", row.BranchId), ("@rid", row.Id), ("@created", row.Created.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss")));
                    }
                    else if (status == SongStatus.Synced)
                    {
                        // Unpushed local edits win; they go up on the next push.
                        changed += Exec(local, """
                            UPDATE Songs SET Title = @title, Artist = @artist, Lyrics = @lyrics, Tags = @tags, BranchId = @branch, UpdatedAt = datetime('now')
                            WHERE RemoteId = @rid AND Status = 'synced'
                              AND (Title <> @title OR IFNULL(Artist,'') <> @artist OR IFNULL(Lyrics,'') <> @lyrics OR IFNULL(Tags,'') <> @tags OR BranchId <> @branch)
                            """, tx,
                            ("@title", row.Title), ("@artist", row.Artist), ("@lyrics", row.Lyrics), ("@tags", row.Tags),
                            ("@branch", row.BranchId), ("@rid", row.Id));
                    }
                }
                tx.Commit();
            }

            SettingsRepository.SetValue(lastRevKey, rows[^1].Rev.ToString());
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

        private static void Log(string message) => Helpers.AppLog.Write("sync", message);
    }
}
