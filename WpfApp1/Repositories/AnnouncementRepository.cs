using GoPresenter.Data;
using GoPresenter.Models;
using Microsoft.Data.Sqlite;

namespace GoPresenter.Repositories
{
    /// <summary>
    /// All SQLite CRUD operations for the Announcements table.
    /// </summary>
    public static class AnnouncementRepository
    {
        // ── Read ──────────────────────────────────────────────────────────────

        /// <summary>Returns every announcement ordered by active status then title.</summary>
        public static List<Announcement> GetAll()
        {
            const string sql = """
                SELECT Id, Title, Body, StartDate, EndDate, IsActive, ImagePath
                FROM   Announcements
                ORDER  BY IsActive DESC, Title COLLATE NOCASE
                """;

            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.CommandText = sql;
            return ReadAnnouncements(cmd);
        }

        /// <summary>Returns announcements whose title or body contains <paramref name="query"/>.</summary>
        public static List<Announcement> Search(string query)
        {
            const string sql = """
                SELECT Id, Title, Body, StartDate, EndDate, IsActive, ImagePath
                FROM   Announcements
                WHERE  Title LIKE @q COLLATE NOCASE
                    OR Body  LIKE @q COLLATE NOCASE
                ORDER  BY IsActive DESC, Title COLLATE NOCASE
                """;

            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@q", $"%{query}%");
            return ReadAnnouncements(cmd);
        }

        /// <summary>Returns a single announcement by primary key, or null if not found.</summary>
        public static Announcement? GetById(int id)
        {
            const string sql = """
                SELECT Id, Title, Body, StartDate, EndDate, IsActive, ImagePath
                FROM   Announcements WHERE Id = @id
                """;

            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@id", id);
            return ReadAnnouncements(cmd).FirstOrDefault();
        }

        // ── Write ─────────────────────────────────────────────────────────────

        /// <summary>Inserts a new announcement and sets its <see cref="Announcement.Id"/>.</summary>
        public static void Insert(Announcement a)
        {
            const string sql = """
                INSERT INTO Announcements (Title, Body, StartDate, EndDate, IsActive, ImagePath)
                VALUES (@title, @body, @startDate, @endDate, @isActive, @imagePath);
                SELECT last_insert_rowid();
                """;

            using var tx  = DatabaseService.Sqlite.BeginTransaction();
            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            BindParams(cmd, a);
            a.Id = Convert.ToInt32(cmd.ExecuteScalar());
            tx.Commit();
        }

        /// <summary>Updates an existing announcement record.</summary>
        public static void Update(Announcement a)
        {
            const string sql = """
                UPDATE Announcements
                SET    Title     = @title,
                       Body      = @body,
                       StartDate = @startDate,
                       EndDate   = @endDate,
                       IsActive  = @isActive,
                       ImagePath = @imagePath
                WHERE  Id = @id
                """;

            using var tx  = DatabaseService.Sqlite.BeginTransaction();
            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            BindParams(cmd, a);
            cmd.Parameters.AddWithValue("@id", a.Id);
            var affected = cmd.ExecuteNonQuery();
            tx.Commit();

            if (affected == 0)
                throw new InvalidOperationException($"Announcement with Id={a.Id} was not found in the database.");
        }

        /// <summary>Permanently deletes an announcement by id.</summary>
        public static void Delete(int id)
        {
            using var tx  = DatabaseService.Sqlite.BeginTransaction();
            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM Announcements WHERE Id = @id";
            cmd.Parameters.AddWithValue("@id", id);
            cmd.ExecuteNonQuery();
            tx.Commit();
        }

        // ── Helpers ───────────────────────────────────────────────────────────

        private static void BindParams(SqliteCommand cmd, Announcement a)
        {
            cmd.Parameters.AddWithValue("@title",     a.Title);
            cmd.Parameters.AddWithValue("@body",      a.Body);
            cmd.Parameters.AddWithValue("@startDate", string.IsNullOrWhiteSpace(a.StartDate)
                                                        ? (object)DBNull.Value
                                                        : a.StartDate);
            cmd.Parameters.AddWithValue("@endDate",   string.IsNullOrWhiteSpace(a.EndDate)
                                                        ? (object)DBNull.Value
                                                        : a.EndDate);
            cmd.Parameters.AddWithValue("@isActive",  a.IsActive ? 1 : 0);
            cmd.Parameters.AddWithValue("@imagePath", string.IsNullOrWhiteSpace(a.ImagePath)
                                                        ? (object)DBNull.Value
                                                        : a.ImagePath);
        }

        private static List<Announcement> ReadAnnouncements(SqliteCommand cmd)
        {
            var list = new List<Announcement>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new Announcement
                {
                    Id        = reader.GetInt32(0),
                    Title     = reader.GetString(1),
                    Body      = reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                    StartDate = reader.IsDBNull(3) ? null : reader.GetString(3),
                    EndDate   = reader.IsDBNull(4) ? null : reader.GetString(4),
                    IsActive  = reader.GetInt32(5) != 0,
                    ImagePath = reader.IsDBNull(6) ? null : reader.GetString(6),
                });
            }
            return list;
        }
    }
}
