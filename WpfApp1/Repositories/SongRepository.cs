using GoPresenter.Data;
using GoPresenter.Models;
using Microsoft.Data.Sqlite;

namespace GoPresenter.Repositories
{
    /// <summary>
    /// All SQLite CRUD operations for the Songs table.
    /// </summary>
    public static class SongRepository
    {
        // ── Read ──────────────────────────────────────────────────────────────

        /// <summary>Returns every song ordered by title.</summary>
        public static List<Song> GetAll()
        {
            const string sql = """
                SELECT Id, Title, Artist, Lyrics, Tags, CreatedAt, UpdatedAt
                FROM   Songs
                ORDER  BY Title COLLATE NOCASE
                """;

            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.CommandText = sql;
            return ReadSongs(cmd);
        }

        /// <summary>Returns songs whose title or artist contains <paramref name="query"/>.</summary>
        public static List<Song> Search(string query)
        {
            const string sql = """
                SELECT Id, Title, Artist, Lyrics, Tags, CreatedAt, UpdatedAt
                FROM   Songs
                WHERE  Title  LIKE @q COLLATE NOCASE
                    OR Artist LIKE @q COLLATE NOCASE
                    OR Tags   LIKE @q COLLATE NOCASE
                ORDER  BY Title COLLATE NOCASE
                """;

            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@q", $"%{query}%");
            return ReadSongs(cmd);
        }

        /// <summary>Returns a single song by primary key, or null if not found.</summary>
        public static Song? GetById(int id)
        {
            const string sql = """
                SELECT Id, Title, Artist, Lyrics, Tags, CreatedAt, UpdatedAt
                FROM   Songs WHERE Id = @id
                """;

            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@id", id);
            return ReadSongs(cmd).FirstOrDefault();
        }

        // ── Write ─────────────────────────────────────────────────────────────

        /// <summary>Inserts a new song and sets its <see cref="Song.Id"/>.</summary>
        public static void Insert(Song song)
        {
            const string sql = """
                INSERT INTO Songs (Title, Artist, Lyrics, Tags, CreatedAt, UpdatedAt)
                VALUES (@title, @artist, @lyrics, @tags, datetime('now'), datetime('now'));
                SELECT last_insert_rowid();
                """;

            using var tx  = DatabaseService.Sqlite.BeginTransaction();
            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            BindParams(cmd, song);
            song.Id = Convert.ToInt32(cmd.ExecuteScalar());
            tx.Commit();
        }

        /// <summary>Updates an existing song record.</summary>
        public static void Update(Song song)
        {
            const string sql = """
                UPDATE Songs
                SET    Title     = @title,
                       Artist    = @artist,
                       Lyrics    = @lyrics,
                       Tags      = @tags,
                       UpdatedAt = datetime('now')
                WHERE  Id = @id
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
        }

        /// <summary>Permanently deletes a song by id.</summary>
        public static void Delete(int id)
        {
            using var tx  = DatabaseService.Sqlite.BeginTransaction();
            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM Songs WHERE Id = @id";
            cmd.Parameters.AddWithValue("@id", id);
            cmd.ExecuteNonQuery();
            tx.Commit();
        }


        // ── Helpers ───────────────────────────────────────────────────────────

        private static void BindParams(SqliteCommand cmd, Song s)
        {
            cmd.Parameters.AddWithValue("@title",  s.Title);
            cmd.Parameters.AddWithValue("@artist", s.Artist);
            cmd.Parameters.AddWithValue("@lyrics", s.Lyrics);
            cmd.Parameters.AddWithValue("@tags",   s.Tags);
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
                });
            }
            return list;
        }
    }
}
