namespace GoPresenter.Models
{
    /// <summary>
    /// Represents a church announcement stored in the SQLite Announcements table.
    /// </summary>
    public class Announcement
    {
        public int     Id        { get; set; }
        public string  Title     { get; set; } = string.Empty;
        public string  Body      { get; set; } = string.Empty;

        /// <summary>Stored as ISO text e.g. "2026-01-15". Null means no start restriction.</summary>
        public string? StartDate { get; set; }

        /// <summary>Stored as ISO text e.g. "2026-01-15". Null means no end restriction.</summary>
        public string? EndDate   { get; set; }

        public bool    IsActive  { get; set; } = true;
        public string? ImagePath { get; set; }

        // ── Derived helpers ───────────────────────────────────────────────────

        /// <summary>Human-readable active/inactive label for list display.</summary>
        public string StatusLabel => IsActive ? "Active" : "Inactive";

        /// <summary>Grid thumbnail of a picture announcement; null for text ones. Bind with IsAsync.</summary>
        public System.Windows.Media.ImageSource? Thumbnail => GoPresenter.Helpers.Thumbnails.Load(ImagePath);

        /// <summary>
        /// Describes the date range in a friendly format:
        /// • Both dates  → "StartDate – EndDate"
        /// • Start only  → "From StartDate"
        /// • End only    → "Until EndDate"
        /// • Neither     → empty string
        /// </summary>
        public string DateRangeDisplay
        {
            get
            {
                bool hasStart = !string.IsNullOrWhiteSpace(StartDate);
                bool hasEnd   = !string.IsNullOrWhiteSpace(EndDate);

                if (hasStart && hasEnd)   return $"{StartDate} – {EndDate}";
                if (hasStart)             return $"From {StartDate}";
                if (hasEnd)               return $"Until {EndDate}";
                return string.Empty;
            }
        }

        public override string ToString() => Title;
    }
}
