using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GoPresenter.Repositories;

namespace GoPresenter.Helpers
{
    public static class BlackScreenService
    {
        public const string ModeSolidColor = "SolidColor";
        public const string ModeImage = "Image";

        public static event Action? SettingsChanged;

        public static string GetMode()
        {
            var mode = SettingsRepository.GetValue("BlackScreenMode");
            if (!string.IsNullOrEmpty(mode))
            {
                return mode;
            }

            // Fallback: If an image path is set and valid, default to Image mode
            var imgPath = SettingsRepository.GetValue("BlackScreenImagePath");
            if (!string.IsNullOrWhiteSpace(imgPath) && File.Exists(imgPath))
            {
                return ModeImage;
            }

            return ModeSolidColor;
        }

        public static string? GetImagePath()
        {
            var path = SettingsRepository.GetValue("BlackScreenImagePath");
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                return path;
            }
            return null;
        }

        public static Stretch GetStretch()
        {
            var stretchStr = SettingsRepository.GetValue("BlackScreenStretch");
            if (!string.IsNullOrEmpty(stretchStr) && Enum.TryParse<Stretch>(stretchStr, true, out var stretch))
            {
                return stretch;
            }
            return Stretch.UniformToFill;
        }

        public static void SaveConfig(string mode, string? imagePath, Stretch stretch)
        {
            SettingsRepository.SetValue("BlackScreenMode", mode);
            SettingsRepository.SetValue("BlackScreenImagePath", imagePath ?? string.Empty);
            SettingsRepository.SetValue("BlackScreenStretch", stretch.ToString());
            SettingsChanged?.Invoke();
        }

        public static string SaveUploadedImage(string sourceFilePath)
        {
            if (!File.Exists(sourceFilePath))
            {
                throw new FileNotFoundException("Source image file not found.", sourceFilePath);
            }

            string targetDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "GoPresenter",
                "BlackScreen");

            Directory.CreateDirectory(targetDir);

            string ext = Path.GetExtension(sourceFilePath);
            if (string.IsNullOrEmpty(ext)) ext = ".png";

            string destFileName = $"blackout_logo_{DateTime.UtcNow.Ticks}{ext}";
            string destFilePath = Path.Combine(targetDir, destFileName);

            // Copy file to app storage to ensure persistence
            File.Copy(sourceFilePath, destFilePath, overwrite: true);

            return destFilePath;
        }

        public static void ClearImage()
        {
            SaveConfig(ModeSolidColor, string.Empty, Stretch.UniformToFill);
        }

        public static BitmapImage? GetBlackoutImageSource()
        {
            var mode = GetMode();
            if (mode != ModeImage) return null;

            var path = GetImagePath();
            if (string.IsNullOrWhiteSpace(path)) return null;

            return LoadImageFromFile(path);
        }

        public static BitmapImage? LoadImageFromFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return null;
            }

            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch
            {
                return null;
            }
        }
    }
}
