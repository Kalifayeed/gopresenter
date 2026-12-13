using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using LibVLCSharp.Shared;

namespace GoPresenter.Helpers
{
    /// <summary>
    /// Initializes LibVLC for both the audience output and the background music player.
    ///
    /// In the portable single-file build the native libvlc files are embedded in the exe and
    /// extracted to %TEMP%\.net\GoPresenter\&lt;bundle&gt;\ at startup. LibVLCSharp's default
    /// lookup only checks next to the exe, so the extracted directory is resolved explicitly.
    /// </summary>
    internal static class VlcRuntime
    {
        private static readonly object Gate = new();
        private static bool _initialized;

        public static LibVLC CreateInstance(params string[] options)
        {
            EnsureInitialized();
            return new LibVLC(new[] { "--aout=directsound" }.Concat(options).ToArray());
        }

        public static void EnsureInitialized()
        {
            lock (Gate)
            {
                if (_initialized)
                    return;

                string? directory = ResolveLibVlcDirectory();

                try
                {
                    Core.Initialize(directory);
                    _initialized = true;
                    OutputDiagnostics.Write(
                        $"LibVLC initialized from {directory ?? "default search path"}");
                }
                catch (Exception ex)
                {
                    OutputDiagnostics.Write($"LibVLC initialization failed: {ex.Message}");
                    throw;
                }
            }
        }

        private static string? ResolveLibVlcDirectory()
        {
            var assets = Path.Combine(AppContext.BaseDirectory, "Assets", "libvlc", "win-x64");
            if (File.Exists(Path.Combine(assets, "libvlc.dll")))
                return assets;

            // Normal build / development run: libvlc sits beside the app.
            var local = Path.Combine(AppContext.BaseDirectory, "libvlc", "win-x64");
            if (File.Exists(Path.Combine(local, "libvlc.dll")))
                return local;

            // Single-file portable: find the extraction root from a native module that the
            // runtime has already loaded from %TEMP%\.net\GoPresenter\<bundle>\.
            var fromModules = FindLoadedModuleRoot();
            if (fromModules != null)
                return fromModules;

            return FindNewestExtractionRoot();
        }

        private static string? FindLoadedModuleRoot()
        {
            try
            {
                foreach (ProcessModule module in Process.GetCurrentProcess().Modules)
                {
                    string? file = module.FileName;
                    if (string.IsNullOrEmpty(file))
                        continue;

                    string? root = Path.GetDirectoryName(file);
                    if (root == null)
                        continue;

                    var candidate = Path.Combine(root, "libvlc", "win-x64");
                    if (File.Exists(Path.Combine(candidate, "libvlc.dll")))
                        return candidate;
                }
            }
            catch
            {
                // Some modules can be inaccessible; fall back to the folder scan.
            }

            return null;
        }

        private static string? FindNewestExtractionRoot()
        {
            try
            {
                var baseDir = Path.Combine(
                    Path.GetTempPath(), ".net", Process.GetCurrentProcess().ProcessName);

                if (!Directory.Exists(baseDir))
                    return null;

                return Directory.EnumerateDirectories(baseDir)
                    .Select(dir => Path.Combine(dir, "libvlc", "win-x64"))
                    .Where(dir => File.Exists(Path.Combine(dir, "libvlc.dll")))
                    .OrderByDescending(Directory.GetLastWriteTimeUtc)
                    .FirstOrDefault();
            }
            catch
            {
                return null;
            }
        }
    }
}
