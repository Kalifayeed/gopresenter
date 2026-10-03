namespace GoPresenter.Models
{
    /// <summary>
    /// Represents a song stored in the SQLite Songs table.
    /// </summary>
    public class Song
    {
        public int    Id        { get; set; }
        public string Title     { get; set; } = string.Empty;
        public string Artist    { get; set; } = string.Empty;
        /// <summary>
        /// Full lyrics text. Slides are separated by a blank line (double newline).
        /// </summary>
        public string Lyrics    { get; set; } = string.Empty;
        public string Tags      { get; set; } = string.Empty;
        public string CreatedAt { get; set; } = string.Empty;
        public string UpdatedAt { get; set; } = string.Empty;

        // ── Derived helpers ───────────────────────────────────────────────────

        /// <summary>
        /// Splits the lyrics into individual slides (paragraphs). A line holding only spaces also counts as
        /// a blank line, so two sections never merge into one oversized slide.
        /// </summary>
        public IReadOnlyList<string> GetSlides() => GoPresenter.Helpers.LyricsTools.SplitSlides(Lyrics);

        public string GetReferenceText()
        {
            var parts = new System.Collections.Generic.List<string>();
            if (!string.IsNullOrWhiteSpace(Title)) parts.Add(Title);
            if (!string.IsNullOrWhiteSpace(Artist)) parts.Add(Artist);
            if (!string.IsNullOrWhiteSpace(Tags)) parts.Add($"[{Tags}]");
            
            if (parts.Count == 0) return string.Empty;
            return "— " + string.Join(" • ", parts);
        }

        public override string ToString() => Title;
    }
}
