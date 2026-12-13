using System.IO;

namespace GoPresenter.Models
{
    /// <summary>
    /// Lightweight view model for a media file entry stored in LiteDB.
    /// </summary>
    public class MediaItem
    {
        /// <summary>LiteDB ObjectId serialised to string.</summary>
        public string   Id            = string.Empty;
        public string   FilePath      = string.Empty;
        /// <summary>Optional user-friendly label; falls back to <see cref="FileName"/>.</summary>
        public string   DisplayName   = string.Empty;
        /// <summary>video | image | audio | feed | link</summary>
        public string   MediaType     = "video";
        public long     FileSizeBytes;
        public DateTime AddedAt       = DateTime.UtcNow;

        // ── Computed ──────────────────────────────────────────────────────────

        /// <summary>The bare filename including extension.</summary>
        public string FileName => Path.GetFileName(FilePath);

        /// <summary>Display label: DisplayName if set, otherwise FileName.</summary>
        public string Label => string.IsNullOrWhiteSpace(DisplayName) ? FileName : DisplayName;

        /// <summary>Human-readable file size (B / KB / MB / GB).</summary>
        public string FileSizeDisplay
        {
            get
            {
                if (FileSizeBytes < 1024)
                    return $"{FileSizeBytes} B";
                if (FileSizeBytes < 1024 * 1024)
                    return $"{FileSizeBytes / 1024.0:F1} KB";
                if (FileSizeBytes < 1024L * 1024 * 1024)
                    return $"{FileSizeBytes / (1024.0 * 1024):F1} MB";
                return $"{FileSizeBytes / (1024.0 * 1024 * 1024):F2} GB";
            }
        }

        /// <summary>
        /// Grid thumbnail: the image itself, a presentation's first exported slide, or the
        /// Windows thumbnail of a video. Null for feeds and audio. Slow — bind with IsAsync.
        /// </summary>
        public System.Windows.Media.ImageSource? Thumbnail => MediaType switch
        {
            "image"        => GoPresenter.Helpers.Thumbnails.Load(FilePath),
            "presentation" => GoPresenter.Helpers.Thumbnails.Load(GoPresenter.Helpers.SlideCache.GetFirstSlide(FilePath) ?? FilePath),
            "video"        => GoPresenter.Helpers.Thumbnails.Load(FilePath),
            "link"         => null,
            _              => null
        };

        /// <summary>Emoji icon representing the media type.</summary>
        public string TypeIcon => MediaType switch
        {
            "image" => "\U0001F5BC",
            "audio" => "\U0001F3B5",
            "presentation" => "\U0001F4CA",
            "feed" => "\U0001F4F7",
            "link" => "\U0001F517",
            _       => "\U0001F3AC"
        };

        // ── Static helpers ────────────────────────────────────────────────────

        private static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase)
            { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp", ".tiff" };

        private static readonly HashSet<string> AudioExts = new(StringComparer.OrdinalIgnoreCase)
            { ".mp3", ".wav", ".ogg", ".flac", ".aac", ".m4a" };

        private static readonly HashSet<string> PresentationExts = new(StringComparer.OrdinalIgnoreCase)
            { ".ppt", ".pptx" };

        /// <summary>
        /// Infers media type from the file extension.
        /// Returns "image", "audio", "presentation", or "video".
        /// </summary>
        public static string DetectType(string filePath)
        {
            var ext = Path.GetExtension(filePath);
            if (ImageExts.Contains(ext)) return "image";
            if (AudioExts.Contains(ext)) return "audio";
            if (PresentationExts.Contains(ext)) return "presentation";
            return "video";
        }
    }
}
