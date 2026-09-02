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
            "NIV", "NLT", "AMP", "KJV", "NKJV", "ESV", "NASB", "MSG", "TPT"
        };

        public static string GetTranslationName(string code) => code switch
        {
            "NIV" => "NIV — New International Version",
            "NLT" => "NLT — New Living Translation",
            "AMP" => "AMP — Amplified Bible",
            "KJV" => "KJV — King James Version",
            "NKJV" => "NKJV — New King James Version",
            "ESV" => "ESV — English Standard Version",
            "NASB" => "NASB — New American Standard Bible",
            "MSG" => "MSG — The Message",
            "TPT" => "TPT — The Passion Translation",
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

        private class BollsVerseItem
        {
            public int book { get; set; }
            public int chapter { get; set; }
            public int verse { get; set; }
            public string text { get; set; } = string.Empty;
        }

        private static string CleanVerseText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            string cleaned = System.Text.RegularExpressions.Regex.Replace(text, @"<br\s*/?>", " ", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            cleaned = System.Text.RegularExpressions.Regex.Replace(cleaned, @"<[^>]+>", "");
            cleaned = System.Net.WebUtility.HtmlDecode(cleaned);
            cleaned = System.Text.RegularExpressions.Regex.Replace(cleaned, @"[ \t]+", " ");
            return cleaned.Trim();
        }

        public static async Task SeedJsonVersesAsync(Stream stream, string version, IProgress<(int done, int total)>? progress = null)
        {
            var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            var list = await JsonSerializer.DeserializeAsync<List<BollsVerseItem>>(stream, options);
            if (list == null || list.Count == 0) return;

            using var tx = DatabaseService.Sqlite.BeginTransaction();
            using var insertCmd = DatabaseService.Sqlite.CreateCommand();
            insertCmd.Transaction = tx;
            insertCmd.CommandText = """
                INSERT OR IGNORE INTO ScriptureVerses (Book, Chapter, Verse, Text, Translation)
                VALUES (@book, @chapter, @verse, @text, @translation)
                """;

            var pBook = insertCmd.Parameters.Add("@book", SqliteType.Text);
            var pChap = insertCmd.Parameters.Add("@chapter", SqliteType.Integer);
            var pVerse = insertCmd.Parameters.Add("@verse", SqliteType.Integer);
            var pText = insertCmd.Parameters.Add("@text", SqliteType.Text);
            var pTrans = insertCmd.Parameters.Add("@translation", SqliteType.Text);
            pTrans.Value = version;

            int count = 0;
            int total = list.Count;
            foreach (var item in list)
            {
                string bookName = (item.book >= 1 && item.book <= AllBooks.Count) 
                    ? AllBooks[item.book - 1] 
                    : item.book.ToString();

                pBook.Value = bookName;
                pChap.Value = item.chapter;
                pVerse.Value = item.verse;
                pText.Value = CleanVerseText(item.text);
                insertCmd.ExecuteNonQuery();

                count++;
                if (count % 1000 == 0)
                    progress?.Report((count, total));
            }

            tx.Commit();
            progress?.Report((total, total));

            // Ensure indices exist
            using var idxCmd = DatabaseService.Sqlite.CreateCommand();
            idxCmd.CommandText = """
                CREATE INDEX IF NOT EXISTS idx_scripture_book_ch ON ScriptureVerses(Book, Chapter);
                CREATE INDEX IF NOT EXISTS idx_scripture_text    ON ScriptureVerses(Text);
                """;
            idxCmd.ExecuteNonQuery();
        }

        /// <summary>
        /// Downloads the specified SQL from the SQLite-Databases repo or JSON CDN and bulk-inserts all verses.
        /// </summary>
        public static async Task SeedVersionAsync(string version, IProgress<(int done, int total)>? progress = null)
        {
            if (IsVersionSeeded(version)) return;

            if (version.Equals("MSG", StringComparison.OrdinalIgnoreCase))
            {
                progress?.Report((0, 100));
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
                using var response = await http.GetAsync("https://bolls.life/static/translations/MSG.json", HttpCompletionOption.ResponseHeadersRead);
                response.EnsureSuccessStatusCode();
                using var stream = await response.Content.ReadAsStreamAsync();
                await SeedJsonVersesAsync(stream, "MSG", progress);
                return;
            }

            if (version.Equals("TPT", StringComparison.OrdinalIgnoreCase))
            {
                progress?.Report((0, 100));

                // 1. Try embedded resource
                var asm = typeof(ScriptureRepository).Assembly;
                using (var resStream = asm.GetManifestResourceStream("GoPresenter.TPT.json"))
                {
                    if (resStream != null)
                    {
                        await SeedJsonVersesAsync(resStream, "TPT", progress);
                        return;
                    }
                }

                // 2. Try local file in AppContext or base directory
                string localPath = Path.Combine(AppContext.BaseDirectory, "TPT.json");
                if (File.Exists(localPath))
                {
                    using var fileStream = File.OpenRead(localPath);
                    await SeedJsonVersesAsync(fileStream, "TPT", progress);
                    return;
                }

                // 3. Fallback to remote CDN/GitHub if ever needed
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
                using var response = await http.GetAsync("https://raw.githubusercontent.com/hargarpay/bible-translations/main/json/TPT.json", HttpCompletionOption.ResponseHeadersRead);
                if (response.IsSuccessStatusCode)
                {
                    using var stream = await response.Content.ReadAsStreamAsync();
                    await SeedJsonVersesAsync(stream, "TPT", progress);
                    return;
                }

                return;
            }

            var bibles = new Dictionary<string, (string url, string tableName, string chapterCol)> 
            {
                { "KJV", ("https://raw.githubusercontent.com/BIBLE-Study/SQLite-Databases/main/kjv%20sqlite.sql", "kjv", "chapternumber") },
                { "NIV", ("https://raw.githubusercontent.com/BIBLE-Study/SQLite-Databases/main/niv%20sqlite.sql", "niv", "chapternumber") },
                { "NLT", ("https://raw.githubusercontent.com/BIBLE-Study/SQLite-Databases/main/nlt%20sqlite.sql", "nlt", "chapternumber") },
                { "AMP", ("https://raw.githubusercontent.com/BIBLE-Study/SQLite-Databases/main/amplified%20sqlite.sql", "amplified", "chapter") },
                { "NKJV", ("https://raw.githubusercontent.com/BIBLE-Study/SQLite-Databases/main/nkjv%20sqlite.sql", "nkjv", "chapter") },
                { "ESV", ("https://raw.githubusercontent.com/BIBLE-Study/SQLite-Databases/main/esv%20sqlite.sql", "esv", "chapter") },
                { "NASB", ("https://raw.githubusercontent.com/BIBLE-Study/SQLite-Databases/main/nasb%20sqlite.sql", "nasb", "chapternumber") }
            };

            if (!bibles.TryGetValue(version, out var bibleInfo))
                throw new Exception($"Unknown translation {version}");

            using var sqlHttp = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };

            progress?.Report((0, 100)); // Reporting start

            var sqlContent = await sqlHttp.GetStringAsync(bibleInfo.url);

            // Execute the raw SQL dump to create and populate the translation table
            using (var cmd = DatabaseService.Sqlite.CreateCommand())
            {
                cmd.CommandText = sqlContent;
                cmd.ExecuteNonQuery();
            }

            // Migrate data to ScriptureVerses and map book codes to full names
            using var tx = DatabaseService.Sqlite.BeginTransaction();
            using var migrateCmd = DatabaseService.Sqlite.CreateCommand();
            migrateCmd.Transaction = tx;
            
            string caseStatement = """
                CASE book
                    WHEN 'Gen' THEN 'Genesis'
                    WHEN 'Exo' THEN 'Exodus'
                    WHEN 'Lev' THEN 'Leviticus'
                    WHEN 'Num' THEN 'Numbers'
                    WHEN 'Deu' THEN 'Deuteronomy'
                    WHEN 'Jos' THEN 'Joshua'
                    WHEN 'Jdg' THEN 'Judges'
                    WHEN 'Rth' THEN 'Ruth'
                    WHEN '1Sa' THEN '1 Samuel'
                    WHEN '2Sa' THEN '2 Samuel'
                    WHEN '1Ki' THEN '1 Kings'
                    WHEN '2Ki' THEN '2 Kings'
                    WHEN '1Ch' THEN '1 Chronicles'
                    WHEN '2Ch' THEN '2 Chronicles'
                    WHEN 'Ezr' THEN 'Ezra'
                    WHEN 'Neh' THEN 'Nehemiah'
                    WHEN 'Est' THEN 'Esther'
                    WHEN 'Job' THEN 'Job'
                    WHEN 'Psa' THEN 'Psalms'
                    WHEN 'Pro' THEN 'Proverbs'
                    WHEN 'Ecc' THEN 'Ecclesiastes'
                    WHEN 'Son' THEN 'Song of Solomon'
                    WHEN 'Isa' THEN 'Isaiah'
                    WHEN 'Jer' THEN 'Jeremiah'
                    WHEN 'Lam' THEN 'Lamentations'
                    WHEN 'Eze' THEN 'Ezekiel'
                    WHEN 'Dan' THEN 'Daniel'
                    WHEN 'Hos' THEN 'Hosea'
                    WHEN 'Joe' THEN 'Joel'
                    WHEN 'Amo' THEN 'Amos'
                    WHEN 'Oba' THEN 'Obadiah'
                    WHEN 'Jon' THEN 'Jonah'
                    WHEN 'Mic' THEN 'Micah'
                    WHEN 'Nah' THEN 'Nahum'
                    WHEN 'Hab' THEN 'Habakkuk'
                    WHEN 'Zep' THEN 'Zephaniah'
                    WHEN 'Hag' THEN 'Haggai'
                    WHEN 'Zec' THEN 'Zechariah'
                    WHEN 'Mal' THEN 'Malachi'
                    WHEN 'Mat' THEN 'Matthew'
                    WHEN 'Mar' THEN 'Mark'
                    WHEN 'Luk' THEN 'Luke'
                    WHEN 'Joh' THEN 'John'
                    WHEN 'Act' THEN 'Acts'
                    WHEN 'Rom' THEN 'Romans'
                    WHEN '1Co' THEN '1 Corinthians'
                    WHEN '2Co' THEN '2 Corinthians'
                    WHEN 'Gal' THEN 'Galatians'
                    WHEN 'Eph' THEN 'Ephesians'
                    WHEN 'Php' THEN 'Philippians'
                    WHEN 'Col' THEN 'Colossians'
                    WHEN '1Th' THEN '1 Thessalonians'
                    WHEN '2Th' THEN '2 Thessalonians'
                    WHEN '1Ti' THEN '1 Timothy'
                    WHEN '2Ti' THEN '2 Timothy'
                    WHEN 'Tit' THEN 'Titus'
                    WHEN 'Phm' THEN 'Philemon'
                    WHEN 'Heb' THEN 'Hebrews'
                    WHEN 'Jas' THEN 'James'
                    WHEN '1Pe' THEN '1 Peter'
                    WHEN '2Pe' THEN '2 Peter'
                    WHEN '1Jo' THEN '1 John'
                    WHEN '2Jo' THEN '2 John'
                    WHEN '3Jo' THEN '3 John'
                    WHEN 'Jud' THEN 'Jude'
                    WHEN 'Rev' THEN 'Revelation'
                    ELSE book
                END
                """;

            migrateCmd.CommandText = $"""
                INSERT OR IGNORE INTO ScriptureVerses (Book, Chapter, Verse, Text, Translation)
                SELECT {caseStatement}, {bibleInfo.chapterCol}, versenumber, verse, @translation 
                FROM "{bibleInfo.tableName}";
                
                DROP TABLE "{bibleInfo.tableName}";
                """;
            migrateCmd.Parameters.AddWithValue("@translation", version);
            migrateCmd.ExecuteNonQuery();
            
            tx.Commit();
            progress?.Report((100, 100));

            // Ensure indices exist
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
        /// Searches all seeded verses for <paramref name="query"/> using a ranked strategy:
        /// <list type="number">
        ///   <item>Reference match — e.g. "John 3:16" or "Romans 8"</item>
        ///   <item>Exact phrase — all words appear in order</item>
        ///   <item>All words — every word appears anywhere in the verse</item>
        ///   <item>Any word  — at least one word appears (lowest score)</item>
        /// </list>
        /// Results are sorted by score (highest first) then by canonical book order.
        /// </summary>
        public static List<ScriptureVerse> Search(string query, string translation = "KJV", int limit = 300)
        {
            if (string.IsNullOrWhiteSpace(query)) return new List<ScriptureVerse>();

            var words = query.Split(new[] { ' ', '\t', '\n', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return new List<ScriptureVerse>();

            // ── 1. Try to parse a scripture reference (e.g. "John 3", "John 3:16", "1 Cor 13:4") ──
            var refResults = TrySearchByReference(query, translation);
            if (refResults.Count > 0) return refResults;

            // ── 2. Full-text keyword search with scoring ──
            using var cmd = DatabaseService.Sqlite.CreateCommand();

            // Build CASE expression: score 100 for exact phrase, 50 for all-words, 1 per any-word hit
            var scoreParts = new List<string>();

            // Exact phrase (highest priority)
            scoreParts.Add($"CASE WHEN Text LIKE @phrase COLLATE NOCASE THEN 100 ELSE 0 END");
            cmd.Parameters.AddWithValue("@phrase", $"%{query.Trim()}%");

            // All-words match
            var allWordsClauses = words.Select((w, i) => $"Text LIKE @w{i} COLLATE NOCASE").ToList();
            string allWordsExpr = string.Join(" AND ", allWordsClauses);
            scoreParts.Add($"CASE WHEN ({allWordsExpr}) THEN 50 ELSE 0 END");
            for (int i = 0; i < words.Length; i++)
                cmd.Parameters.AddWithValue($"@w{i}", $"%{words[i]}%");

            // Per-word bonus (each matching word adds 1)
            for (int i = 0; i < words.Length; i++)
                scoreParts.Add($"CASE WHEN Text LIKE @w{i} COLLATE NOCASE THEN 1 ELSE 0 END");

            string scoreExpr = string.Join(" + ", scoreParts);

            // WHERE: at least one word must match
            string anyWordWhere = string.Join(" OR ", words.Select((_, i) => $"Text LIKE @w{i} COLLATE NOCASE"));

            // Canonical book-order sort via AllBooks position
            // We embed it as a CASE in ORDER BY so we don't need a join
            var bookOrderCase = new System.Text.StringBuilder("CASE Book ");
            for (int i = 0; i < AllBooks.Count; i++)
                bookOrderCase.Append($"WHEN '{AllBooks[i].Replace("'", "''")}' THEN {i} ");
            bookOrderCase.Append("ELSE 99 END");

            cmd.CommandText = $"""
                SELECT Id, Book, Chapter, Verse, Text, Translation,
                       ({scoreExpr}) AS Score
                FROM   ScriptureVerses
                WHERE  Translation = @translation
                  AND  ({anyWordWhere})
                ORDER  BY Score DESC, {bookOrderCase}, Chapter, Verse
                LIMIT  @limit
                """;

            cmd.Parameters.AddWithValue("@translation", translation);
            cmd.Parameters.AddWithValue("@limit", limit);

            return ReadVerses(cmd);
        }

        /// <summary>
        /// Attempts to interpret <paramref name="query"/> as a scripture reference
        /// (book, "book chapter", or "book chapter:verse") and returns the matching verses.
        /// Returns an empty list if the query doesn't look like a reference.
        /// </summary>
        private static List<ScriptureVerse> TrySearchByReference(string query, string translation)
        {
            // Patterns: "John", "John 3", "John 3:16", "1 Corinthians 13", "1 Cor 13:4-13"
            var m = System.Text.RegularExpressions.Regex.Match(
                query.Trim(),
                @"^(?<book>(?:\d\s*)?[A-Za-z][A-Za-z\s]*)(?:\s+(?<ch>\d+)(?::(?<vs>\d+)(?:-(?<ve>\d+))?)?)?$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);

            if (!m.Success) return new List<ScriptureVerse>();

            string bookInput = m.Groups["book"].Value.Trim();
            string chStr     = m.Groups["ch"].Value;
            string vsStr     = m.Groups["vs"].Value;
            string veStr     = m.Groups["ve"].Value;

            // Match book name (prefix match)
            string? matchedBook = AllBooks
                .FirstOrDefault(b => b.Replace(" ", "").StartsWith(
                    bookInput.Replace(" ", ""), StringComparison.OrdinalIgnoreCase));

            if (matchedBook == null) return new List<ScriptureVerse>();

            // Book only → return first chapter
            if (string.IsNullOrEmpty(chStr))
            {
                var chapters = GetChapters(matchedBook);
                if (chapters.Count == 0) return new List<ScriptureVerse>();
                return GetChapter(matchedBook, chapters[0], translation);
            }

            if (!int.TryParse(chStr, out int chapter)) return new List<ScriptureVerse>();

            // Book + chapter only → return whole chapter
            if (string.IsNullOrEmpty(vsStr))
                return GetChapter(matchedBook, chapter, translation);

            // Book + chapter + verse(s)
            int.TryParse(vsStr, out int startVerse);
            int endVerse = int.TryParse(veStr, out int ve) ? ve : startVerse;

            return GetVerses(matchedBook, chapter, startVerse, endVerse, translation);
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
