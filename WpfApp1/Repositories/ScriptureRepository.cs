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

        public static readonly IReadOnlyList<string> Translations = new[] 
        { 
            "KJV", "BBE", "SVD", "SCH", "GRE", "ESP", "RVR", "FIN", 
            "FPR", "APE", "KOR", "PAA", "PAC", "PNV", "RCO", "RUS", 
            "VIE", "ZCU", "ZNC" 
        };

        public static string GetTranslationName(string code) => code switch
        {
            "KJV" => "KJV — King James Version",
            "BBE" => "BBE — Bible in Basic English",
            "SVD" => "SVD — Arabic Smith & Van Dyck",
            "SCH" => "SCH — German Schlachter",
            "GRE" => "GRE — Greek New Testament",
            "ESP" => "ESP — Esperanto",
            "RVR" => "RVR — Spanish Reina-Valera",
            "FIN" => "FIN — Finnish",
            "FPR" => "FPR — Finnish Pyhä Raamattu",
            "APE" => "APE — French Ostervald",
            "KOR" => "KOR — Korean",
            "PAA" => "PAA — Portuguese Almeida Recebida",
            "PAC" => "PAC — Portuguese Almeida Corrigida Fiel",
            "PNV" => "PNV — Portuguese Nova Versão Internacional",
            "RCO" => "RCO — Romanian Cornilescu",
            "RUS" => "RUS — Russian Synodal",
            "VIE" => "VIE — Vietnamese",
            "ZCU" => "ZCU — Chinese Union Version",
            "ZNC" => "ZNC — Chinese New Chinese Version",
            _ => code
        };

        /// <summary>
        /// Returns true if the specific translation has been seeded.
        /// </summary>
        public static bool IsVersionSeeded(string translation)
        {
            using var cmd = DatabaseService.Sqlite.CreateCommand();
            cmd.CommandText = "SELECT COUNT(1) FROM ScriptureVerses WHERE Translation = @t";
            cmd.Parameters.AddWithValue("@t", translation);
            return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
        }

        /// <summary>
        /// Downloads the specified JSON from a CDN and bulk-inserts all verses.
        /// </summary>
        public static async Task SeedVersionAsync(string version, IProgress<(int done, int total)>? progress = null)
        {
            if (IsVersionSeeded(version)) return;

            var bibles = new Dictionary<string, string> 
            {
                { "KJV", "https://raw.githubusercontent.com/thiagobodruk/bible/master/json/en_kjv.json" },
                { "BBE", "https://raw.githubusercontent.com/thiagobodruk/bible/master/json/en_bbe.json" },
                { "SVD", "https://raw.githubusercontent.com/thiagobodruk/bible/master/json/ar_svd.json" },
                { "SCH", "https://raw.githubusercontent.com/thiagobodruk/bible/master/json/de_schlachter.json" },
                { "GRE", "https://raw.githubusercontent.com/thiagobodruk/bible/master/json/el_greek.json" },
                { "ESP", "https://raw.githubusercontent.com/thiagobodruk/bible/master/json/eo_esperanto.json" },
                { "RVR", "https://raw.githubusercontent.com/thiagobodruk/bible/master/json/es_rvr.json" },
                { "FIN", "https://raw.githubusercontent.com/thiagobodruk/bible/master/json/fi_finnish.json" },
                { "FPR", "https://raw.githubusercontent.com/thiagobodruk/bible/master/json/fi_pr.json" },
                { "APE", "https://raw.githubusercontent.com/thiagobodruk/bible/master/json/fr_apee.json" },
                { "KOR", "https://raw.githubusercontent.com/thiagobodruk/bible/master/json/ko_ko.json" },
                { "PAA", "https://raw.githubusercontent.com/thiagobodruk/bible/master/json/pt_aa.json" },
                { "PAC", "https://raw.githubusercontent.com/thiagobodruk/bible/master/json/pt_acf.json" },
                { "PNV", "https://raw.githubusercontent.com/thiagobodruk/bible/master/json/pt_nvi.json" },
                { "RCO", "https://raw.githubusercontent.com/thiagobodruk/bible/master/json/ro_cornilescu.json" },
                { "RUS", "https://raw.githubusercontent.com/thiagobodruk/bible/master/json/ru_synodal.json" },
                { "VIE", "https://raw.githubusercontent.com/thiagobodruk/bible/master/json/vi_vietnamese.json" },
                { "ZCU", "https://raw.githubusercontent.com/thiagobodruk/bible/master/json/zh_cuv.json" },
                { "ZNC", "https://raw.githubusercontent.com/thiagobodruk/bible/master/json/zh_ncv.json" }
            };

            if (!bibles.TryGetValue(version, out string? url))
                throw new Exception($"Unknown translation {version}");

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

            int total = 31102; // Approx verses
            int done = 0;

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
            pTranslation.Value = version;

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

        /// <summary>Returns verses matching a keyword search. Matches all words.</summary>
        public static List<ScriptureVerse> Search(string query, string translation = "KJV", int limit = 100)
        {
            using var cmd = DatabaseService.Sqlite.CreateCommand();
            
            var words = query.Split(new[] { ' ', '\t', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return new List<ScriptureVerse>();

            var whereClauses = new List<string>();
            for (int i = 0; i < words.Length; i++)
            {
                whereClauses.Add($"Text LIKE @w{i} COLLATE NOCASE");
                cmd.Parameters.AddWithValue($"@w{i}", $"%{words[i]}%");
            }

            cmd.CommandText = $"""
                SELECT Id, Book, Chapter, Verse, Text, Translation
                FROM   ScriptureVerses
                WHERE  {string.Join(" AND ", whereClauses)} AND Translation = @translation
                ORDER  BY Book, Chapter, Verse
                LIMIT  @limit
                """;
                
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
