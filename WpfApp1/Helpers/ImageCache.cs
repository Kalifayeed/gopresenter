using System.Collections.Generic;
using System.IO;
using System.Windows.Media.Imaging;

namespace GoPresenter.Helpers
{
    /// <summary>
    /// Small cache of decoded, frozen background images.
    ///
    /// Background images (themes, per-item backgrounds) are re-applied on every slide
    /// change. Decoding a full-resolution photo each time causes visible lag and keeps
    /// the file locked, so images are decoded once (OnLoad) and reused until the file
    /// on disk changes.
    /// </summary>
    public static class ImageCache
    {
        private const int MaxEntries = 24;

        private static readonly Dictionary<string, (DateTime stamp, BitmapImage image)> _cache =
            new(StringComparer.OrdinalIgnoreCase);
        private static readonly LinkedList<string> _lru = new();

        /// <summary>
        /// Returns a frozen image for <paramref name="path"/>, or null if the file is
        /// missing or cannot be decoded.
        /// </summary>
        public static BitmapImage? Load(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;

            DateTime stamp;
            try { stamp = File.GetLastWriteTimeUtc(path); }
            catch { return null; }

            if (_cache.TryGetValue(path, out var hit) && hit.stamp == stamp)
            {
                _lru.Remove(path);
                _lru.AddFirst(path);
                return hit.image;
            }

            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption   = BitmapCacheOption.OnLoad;   // read fully, release the file handle
                bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                bmp.UriSource     = new Uri(path, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();

                _cache[path] = (stamp, bmp);
                _lru.Remove(path);
                _lru.AddFirst(path);
                while (_lru.Count > MaxEntries)
                {
                    var last = _lru.Last!.Value;
                    _lru.RemoveLast();
                    _cache.Remove(last);
                }
                return bmp;
            }
            catch
            {
                return null;
            }
        }
    }
}
