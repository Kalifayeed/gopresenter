using GoPresenter.Data;
using GoPresenter.Models;
using LiteDB;

namespace GoPresenter.Repositories
{
    /// <summary>
    /// All LiteDB CRUD operations for the "themes" collection.
    /// Uses FindAll().Where() for LINQ safety with LiteDB.
    /// </summary>
    public static class ThemeRepository
    {
        // ── Collection accessor ───────────────────────────────────────────────

        private static ILiteCollection<ThemeDocument> Col()
            => DatabaseService.LiteDb.GetCollection<ThemeDocument>("themes");

        // ── Read ──────────────────────────────────────────────────────────────

        /// <summary>Returns all themes ordered: default first, then by name.</summary>
        public static List<Theme> GetAll()
            => Col().FindAll()
                    .OrderByDescending(t => t.IsDefault)
                    .ThenBy(t => t.Name)
                    .Select(Map)
                    .ToList();

        /// <summary>Returns a single theme by its string ObjectId, or null.</summary>
        public static Theme? GetById(string id)
        {
            var oid = new ObjectId(id);
            var doc = Col().FindAll().FirstOrDefault(d => d.Id == oid);
            return doc is null ? null : Map(doc);
        }

        /// <summary>Inserts a new theme. Sets <see cref="Theme.Id"/> on the supplied instance.</summary>
        public static void Insert(Theme t)
        {
            var doc = ToDoc(t);
            doc.Id = ObjectId.NewObjectId();
            Col().Insert(doc);
            t.Id = doc.Id.ToString();

            if (t.IsDefault)
                ClearOtherDefaults(t.Id);
        }

        /// <summary>Persists changes to an existing theme.</summary>
        public static void Update(Theme t)
        {
            var doc = ToDoc(t);
            doc.Id = new ObjectId(t.Id);
            Col().Update(doc);

            if (t.IsDefault)
                ClearOtherDefaults(t.Id);
        }

        /// <summary>Permanently deletes a theme by id.</summary>
        public static void Delete(string id)
            => Col().Delete(new ObjectId(id));

        /// <summary>Returns the default theme, or the first theme, or null if the collection is empty.</summary>
        public static Theme? GetDefault()
        {
            var all = Col().FindAll().ToList();
            var def = all.FirstOrDefault(d => d.IsDefault) ?? all.FirstOrDefault();
            return def is null ? null : Map(def);
        }

        // ── Helpers ───────────────────────────────────────────────────────────

        /// <summary>Clears IsDefault on every theme except the one with <paramref name="keepId"/>.</summary>
        private static void ClearOtherDefaults(string keepId)
        {
            var others = Col().FindAll()
                              .Where(d => d.IsDefault && d.Id.ToString() != keepId)
                              .ToList();

            foreach (var d in others)
            {
                d.IsDefault = false;
                Col().Update(d);
            }
        }

        private static Theme Map(ThemeDocument d) => new Theme
        {
            Id                  = d.Id.ToString(),
            Name                = d.Name,
            BackgroundColor     = d.BackgroundColor,
            BackgroundImagePath = d.BackgroundImagePath,
            FontFamily          = d.FontFamily,
            FontSize            = d.FontSize,
            FontColor           = d.FontColor,
            IsDefault           = d.IsDefault,
        };

        private static ThemeDocument ToDoc(Theme t) => new ThemeDocument
        {
            Name                = t.Name,
            BackgroundColor     = t.BackgroundColor,
            BackgroundImagePath = t.BackgroundImagePath,
            FontFamily          = t.FontFamily,
            FontSize            = t.FontSize,
            FontColor           = t.FontColor,
            IsDefault           = t.IsDefault,
        };
    }
}
