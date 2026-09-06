namespace GoPresenter.Models
{
    /// <summary>
    /// A single Bible verse stored in the ScriptureVerses table.
    /// </summary>
    public class ScriptureVerse
    {
        public int    Id          { get; set; }
        public string Book        { get; set; } = string.Empty;
        public int    Chapter     { get; set; }
        public int    Verse       { get; set; }
        public string Text        { get; set; } = string.Empty;
        public string Translation { get; set; } = "KJV";

        /// <summary>Human-readable reference, e.g. "John 3:16".</summary>
        public string Reference => $"{Book} {Chapter}:{Verse}";

        private string WrapText(string text, int maxLineLength = 55)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var sb = new System.Text.StringBuilder();
            var currentLine = "";

            foreach (var word in words)
            {
                if (currentLine.Length + word.Length > maxLineLength)
                {
                    sb.AppendLine(currentLine.TrimEnd());
                    currentLine = "";
                }
                currentLine += word + " ";
            }
            if (!string.IsNullOrWhiteSpace(currentLine))
                sb.AppendLine(currentLine.TrimEnd());
                
            return sb.ToString().TrimEnd();
        }

        /// <summary>Wrapped text without citation.</summary>
        public string MainText => WrapText(Text);

        /// <summary>Citation text.</summary>
        public string ReferenceText => $"— {Reference} ({Translation})";

        /// <summary>Full citation + text for display / output.</summary>
        public string FullText => $"{MainText}\n\n{ReferenceText}";

        public override string ToString() => Reference;
    }

    /// <summary>
    /// A passage (contiguous range of verses) assembled from individual <see cref="ScriptureVerse"/> rows.
    /// </summary>
    public class ScripturePassage
    {
        public string Book        { get; set; } = string.Empty;
        public int    Chapter     { get; set; }
        public int    StartVerse  { get; set; }
        public int    EndVerse    { get; set; }
        public string Translation { get; set; } = "KJV";

        /// <summary>
        /// The specific verse number that was selected (highlighted) in the slide list when
        /// this passage was added to the schedule. Zero means no specific verse remembered —
        /// fall back to the first verse.
        /// </summary>
        public int SelectedVerseNumber { get; set; } = 0;

        public List<ScriptureVerse> Verses { get; set; } = new();

        public string Reference =>
            StartVerse == EndVerse
                ? $"{Book} {Chapter}:{StartVerse}"
                : $"{Book} {Chapter}:{StartVerse}-{EndVerse}";

        /// <summary>Combined text of all verses numbered inline.</summary>
        public string FullText
        {
            get
            {
                var lines = Verses.Select(v => $"[{v.Verse}] {v.Text}");
                return string.Join(" ", lines) + $"\n\n— {Reference} ({Translation})";
            }
        }

        /// <summary>Verses formatted as individual slides (one verse per slide).</summary>
        public List<string> ToSlides()
            => Verses
               .Select(v => $"{v.Text}\n\n{Book} {Chapter}:{v.Verse} ({Translation})")
               .ToList();
    }
}
