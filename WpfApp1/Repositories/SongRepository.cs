using GoPresenter.Data;
using GoPresenter.Models;
using Microsoft.Data.Sqlite;

namespace GoPresenter.Repositories
{
    /// <summary>
    /// All SQLite CRUD operations for the Songs table.
    /// Every write records a <see cref="SongStatus"/> so local changes can be pushed to the remote content service.
    /// </summary>
    public static class SongRepository
    {
        private const string Columns = "Id, Title, Artist, Lyrics, Tags, CreatedAt, UpdatedAt, RemoteId, Status, BranchId";

        /// <summary>
        /// Restricts a query to songs this login may actually see: shared with the whole organization
        /// (BranchId = '') or scoped to this exact branch. Without this, a song pulled while logged in
        /// as one branch (e.g. a branch-specific translation or arrangement, see <see cref="Song.BranchId"/>)
        /// would stay visible locally forever after switching to a different branch of the same
        /// organization, since nothing else ever removes it from the local cache.
        /// </summary>
        private const string BranchScopeFilter = "(BranchId = '' OR BranchId = @branch)";

        private static void BindBranchScope(SqliteCommand cmd) =>
            cmd.Parameters.AddWithValue("@branch", TenantService.BranchId?.ToString() ?? "");

        // ── Read ──────────────────────────────────────────────────────────────

        /// <summary>Returns every song ordered by title.</summary>
        public static List<Song> GetAll()
        {
            const string sql = $"""
                SELECT {Columns}
                FROM   Songs
                WHERE  Status <> 'deleted' AND {BranchScopeFilter}
                ORDER  BY Title COLLATE NOCASE
                """;

            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.CommandText = sql;
            BindBranchScope(cmd);
            return ReadSongs(cmd);
        }

        /// <summary>Returns songs whose title or artist contains <paramref name="query"/>.</summary>
        public static List<Song> Search(string query)
        {
            const string sql = $"""
                SELECT {Columns}
                FROM   Songs
                WHERE  Status <> 'deleted' AND {BranchScopeFilter}
                  AND (Title  LIKE @q COLLATE NOCASE
                    OR Artist LIKE @q COLLATE NOCASE
                    OR Tags   LIKE @q COLLATE NOCASE)
                ORDER  BY Title COLLATE NOCASE
                """;

            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@q", $"%{query}%");
            BindBranchScope(cmd);
            return ReadSongs(cmd);
        }

        /// <summary>Returns a single song by primary key, or null if not found (including when it belongs
        /// to a branch other than the one currently logged in).</summary>
        public static Song? GetById(int id)
        {
            const string sql = $"""
                SELECT {Columns}
                FROM   Songs WHERE Id = @id AND Status <> 'deleted' AND {BranchScopeFilter}
                """;

            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@id", id);
            BindBranchScope(cmd);
            return ReadSongs(cmd).FirstOrDefault();
        }

        // ── Write ─────────────────────────────────────────────────────────────

        /// <summary>Inserts a new song and sets its <see cref="Song.Id"/>.</summary>
        public static void Insert(Song song)
        {
            const string sql = """
                INSERT INTO Songs (Title, Artist, Lyrics, Tags, BranchId, Status, CreatedAt, UpdatedAt)
                VALUES (@title, @artist, @lyrics, @tags, @branch, 'new', datetime('now'), datetime('now'));
                SELECT last_insert_rowid();
                """;

            using var tx  = DatabaseService.Sqlite.BeginTransaction();
            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            BindParams(cmd, song);
            song.Id = Convert.ToInt32(cmd.ExecuteScalar());
            tx.Commit();
            song.Status = SongStatus.New;
            SongSyncService.RequestSync();
        }

        /// <summary>Updates an existing song record and marks it as changed since the last sync.</summary>
        public static void Update(Song song)
        {
            // A song never pushed stays 'new' (it is still a create on the remote side).
            const string sql = """
                UPDATE Songs
                SET    Title     = @title,
                       Artist    = @artist,
                       Lyrics    = @lyrics,
                       Tags      = @tags,
                       BranchId  = @branch,
                       Status    = CASE WHEN Status = 'new' THEN 'new' ELSE 'modified' END,
                       UpdatedAt = datetime('now')
                WHERE  Id = @id AND Status <> 'deleted'
                """;

            using var tx  = DatabaseService.Sqlite.BeginTransaction();
            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            BindParams(cmd, song);
            cmd.Parameters.AddWithValue("@id", song.Id);
            var affected = cmd.ExecuteNonQuery();
            tx.Commit();

            if (affected == 0)
                throw new InvalidOperationException($"Song with Id={song.Id} was not found in the database.");
            SongSyncService.RequestSync();
        }

        /// <summary>
        /// Deletes a song by id. A song that exists on the remote is only marked 'deleted'
        /// (and hidden) so the next sync can remove it there too; a never-pushed song is removed outright.
        /// </summary>
        public static void Delete(int id)
        {
            using var tx  = DatabaseService.Sqlite.BeginTransaction();
            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                DELETE FROM Songs WHERE Id = @id AND RemoteId IS NULL;
                UPDATE Songs SET Status = 'deleted', UpdatedAt = datetime('now') WHERE Id = @id;
                """;
            cmd.Parameters.AddWithValue("@id", id);
            cmd.ExecuteNonQuery();
            tx.Commit();
            SongSyncService.RequestSync();
        }


        // ── Helpers ───────────────────────────────────────────────────────────

        private static void BindParams(SqliteCommand cmd, Song s)
        {
            cmd.Parameters.AddWithValue("@title",  s.Title);
            cmd.Parameters.AddWithValue("@artist", s.Artist);
            cmd.Parameters.AddWithValue("@lyrics", s.Lyrics);
            cmd.Parameters.AddWithValue("@tags",   s.Tags);
            cmd.Parameters.AddWithValue("@branch", s.BranchId);
        }

        private static List<Song> ReadSongs(SqliteCommand cmd)
        {
            var list = new List<Song>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new Song
                {
                    Id        = reader.GetInt32(0),
                    Title     = reader.GetString(1),
                    Artist    = reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                    Lyrics    = reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                    Tags      = reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
                    CreatedAt = reader.IsDBNull(5) ? string.Empty : reader.GetString(5),
                    UpdatedAt = reader.IsDBNull(6) ? string.Empty : reader.GetString(6),
                    RemoteId  = reader.IsDBNull(7) ? string.Empty : reader.GetString(7),
                    Status    = reader.IsDBNull(8) ? SongStatus.New : reader.GetString(8),
                    BranchId  = reader.IsDBNull(9) ? string.Empty : reader.GetString(9),
                });
            }
            return list;
        }
    }
}
