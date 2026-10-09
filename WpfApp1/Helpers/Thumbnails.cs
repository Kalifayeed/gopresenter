using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GoPresenter.Helpers
{
    /// <summary>
    /// Small, frozen thumbnails for the library grids. Safe to call from a background thread
    /// (the grids bind with IsAsync), and cached until the file on disk changes.
    /// </summary>
    public static class Thumbnails
    {
        private const int Width = 320;

        private static readonly ConcurrentDictionary<string, (DateTime stamp, ImageSource? image)> _cache =
            new(StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase)
            { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp", ".tiff", ".tif" };

        /// <summary>Decodes an image file at thumbnail size, or asks Windows for the file's thumbnail.</summary>
        public static ImageSource? Load(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;

            DateTime stamp;
            try { stamp = File.GetLastWriteTimeUtc(path); }
            catch { return null; }

            if (_cache.TryGetValue(path, out var hit) && hit.stamp == stamp) return hit.image;

            var image = ImageExts.Contains(Path.GetExtension(path)) ? DecodeImage(path) : null;
            image ??= ShellThumbnail(path);
            _cache[path] = (stamp, image);
            return image;
        }

        private static ImageSource? DecodeImage(string path)
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption      = BitmapCacheOption.OnLoad;   // release the file handle
                bmp.CreateOptions    = BitmapCreateOptions.IgnoreColorProfile;
                bmp.DecodePixelWidth = Width;
                bmp.UriSource        = new Uri(path, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        // ── Windows shell thumbnails (video frames, Office documents) ─────────

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig]
            int GetImage(SIZE size, int flags, out IntPtr phbm);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE { public int cx, cy; public SIZE(int x, int y) { cx = x; cy = y; } }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SHCreateItemFromParsingName(string path, IntPtr pbc,
            [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IShellItemImageFactory factory);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        private const int SIIGBF_THUMBNAILONLY = 0x08;   // no generic file-type icons
        private const int SIIGBF_BIGGERSIZEOK  = 0x01;

        private static ImageSource? ShellThumbnail(string path)
        {
            IShellItemImageFactory? factory = null;
            IntPtr hbm = IntPtr.Zero;
            try
            {
                SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out factory);
                if (factory.GetImage(new SIZE(Width, Width), SIIGBF_THUMBNAILONLY | SIIGBF_BIGGERSIZEOK, out hbm) != 0
                    || hbm == IntPtr.Zero)
                    return null;

                var source = Imaging.CreateBitmapSourceFromHBitmap(hbm, IntPtr.Zero, Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (hbm != IntPtr.Zero) DeleteObject(hbm);
                if (factory != null) Marshal.ReleaseComObject(factory);
            }
        }
    }
}
