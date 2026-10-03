using System.Text.RegularExpressions;

namespace GoPresenter.Helpers
{
    /// <summary>Clean-up helpers for lyrics typed or pasted into the song editor.</summary>
    public static class LyricsTools
    {
        /// <summary>Slides longer than this are flagged in the editor and split by <see cref="SplitLongSlides"/>.</summary>
        public const int MaxLinesPerSlide = 4;

        // "Verse 1", "Chorus", "[Bridge]", "(Pre-Chorus 2)", "CHORUS x2", "Verse 2:" — a line holding only a section label.
        private static readonly Regex SectionLabel = new(
            @"^\s*[\[\(]?\s*(verse|chorus|pre[\s-]?chorus|bridge|intro|outro|tag|refrain|ending|interlude|hook|vamp|instrumental)" +
            @"(\s*\d+)?\s*[\]\)]?\s*:?\s*([x×]\s*\d+)?\s*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex BlankLines = new(@"\n[ \t]*\n(?:[ \t]*\n)*", RegexOptions.Compiled);

        /// <summary>Splits lyrics into slides on blank lines (lines holding only spaces count as blank).</summary>
        public static List<string> SplitSlides(string? lyrics)
        {
            if (string.IsNullOrWhiteSpace(lyrics)) return new List<string>();
            return BlankLines.Split(Normalize(lyrics))
                .Select(s => s.Trim())
                .Where(s => s.Length > 0)
                .ToList();
        }

        public static int LineCount(string slide) => slide.Split('\n').Length;

        /// <summary>
        /// Removes section-label lines (a label always starts a new slide, so it becomes a slide break),
        /// tabs and trailing spaces, and leaves exactly one blank line between slides.
        /// </summary>
        public static string Tidy(string? lyrics)
        {
            if (string.IsNullOrWhiteSpace(lyrics)) return string.Empty;

            var lines = Normalize(lyrics).Split('\n')
                .Select(l => l.Replace('\t', ' ').TrimEnd())
                .Select(l => SectionLabel.IsMatch(l) ? string.Empty : l);

            return JoinSlides(SplitSlides(string.Join("\n", lines)));
        }

        /// <summary>
        /// Splits every slide longer than <see cref="MaxLinesPerSlide"/> lines into the fewest evenly sized
        /// slides (6 lines → 3 + 3, 9 → 3 + 3 + 3, 5 → 3 + 2) instead of leaving a one-line remainder.
        /// </summary>
        public static string SplitLongSlides(string? lyrics)
        {
            var result = new List<string>();
            foreach (var slide in SplitSlides(lyrics))
            {
                var lines = slide.Split('\n');
                int parts = (int)Math.Ceiling(lines.Length / (double)MaxLinesPerSlide);
                if (parts <= 1) { result.Add(slide); continue; }

                int start = 0;
                for (int p = 0; p < parts; p++)
                {
                    int size = (int)Math.Ceiling((lines.Length - start) / (double)(parts - p));
                    result.Add(string.Join("\n", lines.Skip(start).Take(size)));
                    start += size;
                }
            }
            return JoinSlides(result);
        }

        private static string JoinSlides(IEnumerable<string> slides) =>
            string.Join("\r\n\r\n", slides.Select(s => s.Replace("\n", "\r\n")));

        private static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');
    }
}
