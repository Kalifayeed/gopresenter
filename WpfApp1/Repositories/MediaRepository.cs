using GoPresenter.Data;
using GoPresenter.Models;
using LiteDB;

namespace GoPresenter.Repositories
{
    /// <summary>
    /// CRUD operations for media entries stored in LiteDB ("media" collection).
    /// </summary>
    public static class MediaRepository
    {
        private static ILiteCollection<MediaDocument> Col()
            => DatabaseService.LiteDb.GetCollection<MediaDocument>("media");

        // ── Read ──────────────────────────────────────────────────────────────

        /// <summary>Returns every media item ordered by file path.</summary>
        public static List<MediaItem> GetAll()
            => Col().FindAll()
                    .OrderBy(m => m.FilePath, StringComparer.OrdinalIgnoreCase)
                    .Select(Map)
                    .ToList();

        /// <summary>Returns media items whose Label contains <paramref name="query"/> (case-insensitive).</summary>
        public static List<MediaItem> Search(string query)
            => Col().FindAll()
                    .Where(m =>
                    {
                        var label = string.IsNullOrWhiteSpace(m.DisplayName)
                            ? System.IO.Path.GetFileName(m.FilePath)
                            : m.DisplayName;
                        return label.Contains(query, StringComparison.OrdinalIgnoreCase)
                            || m.FilePath.Contains(query, StringComparison.OrdinalIgnoreCase);
                    })
                    .OrderBy(m => m.FilePath, StringComparer.OrdinalIgnoreCase)
                    .Select(Map)
                    .ToList();

        /// <summary>Returns a single item by its ObjectId string, or null if not found.</summary>
        public static MediaItem? GetById(string id)
        {
            var oid = new ObjectId(id);
            var doc = Col().FindById(oid);
            return doc == null ? null : Map(doc);
        }

        // ── Write ─────────────────────────────────────────────────────────────

        /// <summary>Inserts a new media item and sets its <see cref="MediaItem.Id"/>.</summary>
        public static void Insert(MediaItem item)
        {
            var doc = ToDoc(item);
            Col().Insert(doc);
            item.Id = doc.Id.ToString();
        }

        /// <summary>Updates an existing media document.</summary>
        public static void Update(MediaItem item)
        {
            var doc = ToDoc(item);
            doc.Id = new ObjectId(item.Id);
            Col().Update(doc);
        }

        /// <summary>Permanently deletes a media item by its ObjectId string.</summary>
        public static void Delete(string id)
            => Col().Delete(new ObjectId(id));

        // ── Mapping ───────────────────────────────────────────────────────────

        private static MediaItem Map(MediaDocument d) => new MediaItem
        {
            Id            = d.Id.ToString(),
            FilePath      = d.FilePath,
            DisplayName   = d.DisplayName ?? string.Empty,
            MediaType     = d.MediaType,
            FileSizeBytes = d.FileSizeBytes,
            AddedAt       = d.AddedAt
        };

        private static MediaDocument ToDoc(MediaItem m) => new MediaDocument
        {
            FilePath      = m.FilePath,
            DisplayName   = string.IsNullOrWhiteSpace(m.DisplayName) ? null : m.DisplayName.Trim(),
            MediaType     = m.MediaType,
            FileSizeBytes = m.FileSizeBytes,
            AddedAt       = m.AddedAt
        };
    }
}
