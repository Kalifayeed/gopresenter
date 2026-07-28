using GoPresenter.Data;
using GoPresenter.Models;
using Microsoft.Data.Sqlite;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace GoPresenter.Repositories
{
    /// <summary>
    /// All database operations for Scripture (KJV).
    /// On first run this class downloads the KJV JSON from a public CDN and
    /// seeds the ScriptureVerses table (~31 000 rows, runs once in &lt;5 s).
    /// </summary>
    public static class ScriptureRepository
    {
        // ── Book metadata ─────────────────────────────────────────────────────

        /// <summary>Ordered list of all 66 canonical Bible book names.</summary>
        public static readonly IReadOnlyList<string> AllBooks = new[]
        {
            "Genesis","Exodus","Leviticus","Numbers","Deuteronomy",
            "Joshua","Judges","Ruth","1 Samuel","2 Samuel",
            "1 Kings","2 Kings","1 Chronicles","2 Chronicles",
            "Ezra","Nehemiah","Esther","Job","Psalms","Proverbs",
            "Ecclesiastes","Song of Solomon","Isaiah","Jeremiah",
            "Lamentations","Ezekiel","Daniel","Hosea","Joel","Amos",
            "Obadiah","Jonah","Micah","Nahum","Habakkuk","Zephaniah",
            "Haggai","Zechariah","Malachi",
            "Matthew","Mark","Luke","John","Acts",
            "Romans","1 Corinthians","2 Corinthians","Galatians",
            "Ephesians","Philippians","Colossians",
            "1 Thessalonians","2 Thessalonians",
            "1 Timothy","2 Timothy","Titus","Philemon",
            "Hebrews","James","1 Peter","2 Peter",
            "1 John","2 John","3 John","Jude","Revelation"
        };

        // ── Seeding ───────────────────────────────────────────────────────────

        /// <summary>
        /// Returns true if the ScriptureVerses table already has data.
        /// </summary>
        public static bool IsSeeded()
        {
            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.CommandText = "SELECT COUNT(1) FROM ScriptureVerses";
            return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
        }

        /// <summary>
        /// Downloads the KJV JSON from a CDN and bulk-inserts all verses.
        /// Format: { "book chapter:verse": "text", … }
        /// Uses the openbible.info KJV public domain JSON.
        /// </summary>
        public static async Task SeedKjvAsync(IProgress<(int done, int total)>? progress = null)
        {
            if (IsSeeded()) return;

            // Public-domain KJV JSON — ~2 MB
            const string url = "https://raw.githubusercontent.com/aruljohn/Bible-kjv/master/kjv.json";

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            var json = await http.GetStringAsync(url);

            // Schema: array of books
            // [ { "name": "Genesis", "chapters": [ ["In the beginning...", ...], [...] ] }, … ]
            using var doc = JsonDocument.Parse(json);
            var books = doc.RootElement.EnumerateArray().ToList();

            int total = books.Sum(b =>
                b.GetProperty("chapters").EnumerateArray()
                 .Sum(c => c.EnumerateArray().Count()));
            int done = 0;

            using var tx = DatabaseService.Sqlite.BeginTransaction();
            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT OR IGNORE INTO ScriptureVerses (Book, Chapter, Verse, Text, Translation)
                VALUES (@book, @chapter, @verse, @text, 'KJV')
                """;

            var pBook    = cmd.Parameters.Add("@book",    SqliteType.Text);
            var pChapter = cmd.Parameters.Add("@chapter", SqliteType.Integer);
            var pVerse   = cmd.Parameters.Add("@verse",   SqliteType.Integer);
            var pText    = cmd.Parameters.Add("@text",    SqliteType.Text);

            foreach (var bookEl in books)
            {
                string bookName = bookEl.GetProperty("name").GetString() ?? "";
                int chapterNum  = 0;

                foreach (var chapterEl in bookEl.GetProperty("chapters").EnumerateArray())
                {
                    chapterNum++;
                    int verseNum = 0;

                    foreach (var verseEl in chapterEl.EnumerateArray())
                    {
                        verseNum++;
                        pBook.Value    = bookName;
                        pChapter.Value = chapterNum;
                        pVerse.Value   = verseNum;
                        pText.Value    = verseEl.GetString() ?? "";
                        cmd.ExecuteNonQuery();

                        done++;
                        if (done % 500 == 0)
                            progress?.Report((done, total));
                    }
                }
            }

            tx.Commit();
            progress?.Report((total, total));

            // Create index for fast full-text search
            using var idxCmd = DatabaseService.Sqlite.CreateCommand();
            idxCmd.CommandText = """
                CREATE INDEX IF NOT EXISTS idx_scripture_book_ch ON ScriptureVerses(Book, Chapter);
                CREATE INDEX IF NOT EXISTS idx_scripture_text    ON ScriptureVerses(Text);
                """;
            idxCmd.ExecuteNonQuery();
        }

        // ── Queries ───────────────────────────────────────────────────────────

        /// <summary>Returns all unique chapter numbers for the given book.</summary>
        public static List<int> GetChapters(string book)
        {
            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.CommandText = """
                SELECT DISTINCT Chapter FROM ScriptureVerses
                WHERE Book = @book ORDER BY Chapter
                """;
            cmd.Parameters.AddWithValue("@book", book);
            var list = new List<int>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(r.GetInt32(0));
            return list;
        }

        /// <summary>Returns all verses for a given book + chapter.</summary>
        public static List<ScriptureVerse> GetChapter(string book, int chapter)
        {
            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.CommandText = """
                SELECT Id, Book, Chapter, Verse, Text, Translation
                FROM   ScriptureVerses
                WHERE  Book = @book AND Chapter = @chapter
                ORDER  BY Verse
                """;
            cmd.Parameters.AddWithValue("@book",    book);
            cmd.Parameters.AddWithValue("@chapter", chapter);
            return ReadVerses(cmd);
        }

        /// <summary>Returns a specific verse range (inclusive).</summary>
        public static List<ScriptureVerse> GetVerses(string book, int chapter, int startVerse, int endVerse)
        {
            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.CommandText = """
                SELECT Id, Book, Chapter, Verse, Text, Translation
                FROM   ScriptureVerses
                WHERE  Book = @book AND Chapter = @chapter
                  AND  Verse BETWEEN @start AND @end
                ORDER  BY Verse
                """;
            cmd.Parameters.AddWithValue("@book",    book);
            cmd.Parameters.AddWithValue("@chapter", chapter);
            cmd.Parameters.AddWithValue("@start",   startVerse);
            cmd.Parameters.AddWithValue("@end",     endVerse);
            return ReadVerses(cmd);
        }

        /// <summary>
        /// Full-text search across all verse text.
        /// Returns up to <paramref name="limit"/> results.
        /// </summary>
        public static List<ScriptureVerse> Search(string query, int limit = 60)
        {
            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.CommandText = """
                SELECT Id, Book, Chapter, Verse, Text, Translation
                FROM   ScriptureVerses
                WHERE  Text LIKE @q COLLATE NOCASE
                ORDER  BY Book, Chapter, Verse
                LIMIT  @limit
                """;
            cmd.Parameters.AddWithValue("@q",     $"%{query}%");
            cmd.Parameters.AddWithValue("@limit", limit);
            return ReadVerses(cmd);
        }

        /// <summary>Builds a <see cref="ScripturePassage"/> from a verse range.</summary>
        public static ScripturePassage GetPassage(string book, int chapter, int startVerse, int endVerse)
        {
            var verses = GetVerses(book, chapter, startVerse, endVerse);
            return new ScripturePassage
            {
                Book        = book,
                Chapter     = chapter,
                StartVerse  = startVerse,
                EndVerse    = endVerse,
                Translation = "KJV",
                Verses      = verses
            };
        }

        // ── Helpers ───────────────────────────────────────────────────────────

        private static List<ScriptureVerse> ReadVerses(SqliteCommand cmd)
        {
            var list = new List<ScriptureVerse>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new ScriptureVerse
                {
                    Id          = r.GetInt32(0),
                    Book        = r.GetString(1),
                    Chapter     = r.GetInt32(2),
                    Verse       = r.GetInt32(3),
                    Text        = r.GetString(4),
                    Translation = r.GetString(5),
                });
            }
            return list;
        }
    }
}
