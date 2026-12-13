using System;
using System.IO;

namespace GoPresenter.Helpers
{
    /// <summary>
    /// Minimal append-only log for the audience-screen video path. The output window lives on a
    /// second monitor, so when a link shows up blank there is nothing on the operator screen to
    /// inspect. This records what the app decided to do and what WebView2 reported.
    /// The file is capped; diagnostics must never affect playback.
    /// </summary>
    internal static class OutputDiagnostics
    {
        private static readonly object Gate = new();
        private const long MaxBytes = 256 * 1024;

        private static readonly string LogPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "GoPresenter", "output.log");

        public static void Write(string message)
        {
            AppLog.Write("output", message);
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                    var file = new FileInfo(LogPath);
                    if (file.Exists && file.Length > MaxBytes)
                        File.Delete(LogPath);

                    File.AppendAllText(LogPath,
                        $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {AppLog.Redact(message)}{Environment.NewLine}");
                }
            }
            catch
            {
                // Logging must never break playback.
            }
        }
    }
}
