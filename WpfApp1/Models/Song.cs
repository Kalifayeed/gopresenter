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

        // ── Remote sync ───────────────────────────────────────────────────────

        /// <summary>Id of this song in the remote content service; empty until first pushed.</summary>
        public string RemoteId  { get; set; } = string.Empty;
        /// <summary>Change-tracking state, one of <see cref="SongStatus"/>.</summary>
        public string Status    { get; set; } = SongStatus.New;
        /// <summary>
        /// Empty = shared with every branch of the organization. Set to a branch's remote id to keep
        /// the song private to that one branch (e.g. a branch-specific translation or arrangement).
        /// </summary>
        public string BranchId  { get; set; } = string.Empty;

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
            if (!string.IsNullOrEmpty(BranchId)) parts.Add("Branch Only");

            if (parts.Count == 0) return string.Empty;
            return "— " + string.Join(" • ", parts);
        }

        public override string ToString() => Title;
    }

    /// <summary>
    /// Sync states for <see cref="Song.Status"/>. Anything other than <see cref="Synced"/>
    /// is a local change still waiting to be pushed to the remote content service.
    /// </summary>
    public static class SongStatus
    {
        /// <summary>Matches the remote copy.</summary>
        public const string Synced   = "synced";
        /// <summary>Created locally, never pushed.</summary>
        public const string New      = "new";
        /// <summary>Pushed before, edited locally since.</summary>
        public const string Modified = "modified";
        /// <summary>Deleted locally; kept (hidden) until the deletion is pushed so other branches learn of it.</summary>
        public const string Deleted  = "deleted";
    }
}
