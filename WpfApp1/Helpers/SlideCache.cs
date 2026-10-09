using System.IO;

namespace GoPresenter.Helpers
{
    /// <summary>
    /// Where a presentation's exported slide images live. The folder is keyed by the file's path
    /// and last write time, so an edited presentation is exported again.
    /// </summary>
    public static class SlideCache
    {
        public static readonly string RootFolder = Path.Combine(Path.GetTempPath(), "GoPresenter_Slides");

        public static string GetFolder(string pptPath)
        {
            // string.GetHashCode() is randomised per process in .NET, so it can't key a disk
            // cache. Use a stable hash of the path + last write time, which also invalidates
            // the cache when the presentation is edited.
            string cacheKey = $"{Path.GetFullPath(pptPath).ToLowerInvariant()}|{File.GetLastWriteTimeUtc(pptPath).Ticks}";
            string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(cacheKey)))[..16];
            return Path.Combine(RootFolder, Path.GetFileNameWithoutExtension(pptPath) + "_" + hash);
        }

        /// <summary>The first exported slide, or null if the presentation hasn't been opened yet.</summary>
        public static string? GetFirstSlide(string pptPath)
        {
            try
            {
                if (!File.Exists(pptPath)) return null;
                var first = Path.Combine(GetFolder(pptPath), "slide_1.jpg");
                return File.Exists(first) ? first : null;
            }
            catch
            {
                return null;
            }
        }
    }
}
