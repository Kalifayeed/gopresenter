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

        public static readonly IReadOnlyList<string> Translations = new[] { "KJV", "BBE" };

        /// <summary>
        /// Returns true if all translations have been seeded.
        /// </summary>
        public static bool IsSeeded()
        {
            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.CommandText = "SELECT COUNT(DISTINCT Translation) FROM ScriptureVerses";
            return Convert.ToInt64(cmd.ExecuteScalar()) >= Translations.Count;
        }

        /// <summary>
        /// Downloads the KJV and BBE JSON from a CDN and bulk-inserts all verses.
        /// </summary>
        public static async Task SeedBiblesAsync(IProgress<(int done, int total)>? progress = null)
        {
            if (IsSeeded()) return;

            var bibles = new[] 
            {
                ("KJV", "https://raw.githubusercontent.com/aruljohn/Bible-kjv/master/kjv.json"),
                ("BBE", "https://raw.githubusercontent.com/thiagobodruk/bible/master/json/en_bbe.json")
            };

            // Check which translations are missing
            var missingBibles = new List<(string translation, string url)>();
            using (var cmdCheck = DatabaseService.Sqlite.CreateCommand())
            {
                cmdCheck.CommandText = "SELECT COUNT(1) FROM ScriptureVerses WHERE Translation = @t";
                var pT = cmdCheck.Parameters.Add("@t", SqliteType.Text);
                foreach (var b in bibles)
                {
                    pT.Value = b.Item1;
                    if (Convert.ToInt64(cmdCheck.ExecuteScalar()) == 0)
                        missingBibles.Add(b);
                }
            }

            if (missingBibles.Count == 0) return;

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

            int total = 31102 * missingBibles.Count; // Approx verses
            int done = 0;

            foreach (var (translation, url) in missingBibles)
            {
                var json = await http.GetStringAsync(url);
                using var doc = JsonDocument.Parse(json);
                var books = doc.RootElement.EnumerateArray().ToList();

                using var tx = DatabaseService.Sqlite.BeginTransaction();
                using var cmd = DatabaseService.Sqlite.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT OR IGNORE INTO ScriptureVerses (Book, Chapter, Verse, Text, Translation)
                    VALUES (@book, @chapter, @verse, @text, @translation)
                    """;

                var pBook        = cmd.Parameters.Add("@book",        SqliteType.Text);
                var pChapter     = cmd.Parameters.Add("@chapter",     SqliteType.Integer);
                var pVerse       = cmd.Parameters.Add("@verse",       SqliteType.Integer);
                var pText        = cmd.Parameters.Add("@text",        SqliteType.Text);
                var pTranslation = cmd.Parameters.Add("@translation", SqliteType.Text);
                pTranslation.Value = translation;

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
                            if (done % 1000 == 0)
                                progress?.Report((done, total));
                        }
                    }
                }
                tx.Commit();
            }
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
        public static List<ScriptureVerse> GetChapter(string book, int chapter, string translation = "KJV")
        {
            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.CommandText = """
                SELECT Id, Book, Chapter, Verse, Text, Translation
                FROM   ScriptureVerses
                WHERE  Book = @book AND Chapter = @chapter AND Translation = @translation
                ORDER  BY Verse
                """;
            cmd.Parameters.AddWithValue("@book",    book);
            cmd.Parameters.AddWithValue("@chapter", chapter);
            cmd.Parameters.AddWithValue("@translation", translation);
            return ReadVerses(cmd);
        }

        /// <summary>Returns a specific verse range (inclusive).</summary>
        public static List<ScriptureVerse> GetVerses(string book, int chapter, int startVerse, int endVerse, string translation = "KJV")
        {
            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.CommandText = """
                SELECT Id, Book, Chapter, Verse, Text, Translation
                FROM   ScriptureVerses
                WHERE  Book = @book AND Chapter = @chapter AND Translation = @translation
                  AND  Verse BETWEEN @start AND @end
                ORDER  BY Verse
                """;
            cmd.Parameters.AddWithValue("@book",    book);
            cmd.Parameters.AddWithValue("@chapter", chapter);
            cmd.Parameters.AddWithValue("@translation", translation);
            cmd.Parameters.AddWithValue("@start",   startVerse);
            cmd.Parameters.AddWithValue("@end",     endVerse);
            return ReadVerses(cmd);
        }

        /// <summary>
        /// Full-text search across all verse text for a specific translation.
        /// Returns up to <paramref name="limit"/> results.
        /// </summary>
        public static List<ScriptureVerse> Search(string query, string translation = "KJV", int limit = 60)
        {
            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.CommandText = """
                SELECT Id, Book, Chapter, Verse, Text, Translation
                FROM   ScriptureVerses
                WHERE  Text LIKE @q COLLATE NOCASE AND Translation = @translation
                ORDER  BY Book, Chapter, Verse
                LIMIT  @limit
                """;
            cmd.Parameters.AddWithValue("@q",     $"%{query}%");
            cmd.Parameters.AddWithValue("@translation", translation);
            cmd.Parameters.AddWithValue("@limit", limit);
            return ReadVerses(cmd);
        }

        /// <summary>Builds a <see cref="ScripturePassage"/> from a verse range.</summary>
        public static ScripturePassage GetPassage(string book, int chapter, int startVerse, int endVerse, string translation = "KJV")
        {
            var verses = GetVerses(book, chapter, startVerse, endVerse, translation);
            return new ScripturePassage
            {
                Book        = book,
                Chapter     = chapter,
                StartVerse  = startVerse,
                EndVerse    = endVerse,
                Translation = translation,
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
