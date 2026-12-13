using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace GoPresenter.Helpers
{
    /// <summary>
    /// Shared WebView2 setup for every embedded player (preview, multiview and the live output).
    /// One environment/user-data folder is reused so the browser process is shared and the
    /// autoplay policy is relaxed — an unmuted YouTube embed otherwise stays paused until the
    /// operator clicks inside the audience window.
    /// </summary>
    internal static class WebViewRuntime
    {
        [ThreadStatic]
        private static Task<CoreWebView2Environment>? _environmentTask;

        public static Task<CoreWebView2Environment> GetEnvironmentAsync()
        {
            return _environmentTask ??= CreateEnvironmentAsync();
        }

        private static Task<CoreWebView2Environment> CreateEnvironmentAsync()
        {
            var options = new CoreWebView2EnvironmentOptions
            {
                // Allow the live player to start with sound without a click on the audience screen.
                AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required"
            };

            string userData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GoPresenter", "WebView2");
            return CoreWebView2Environment.CreateAsync(null, userData, options);
        }

        /// <summary>
        /// Applies the settings shared by all players and maps the virtual host that serves
        /// <c>YouTubePlayer.html</c>. Safe to call more than once for the same CoreWebView2.
        /// </summary>
        public static void Configure(CoreWebView2 webView)
        {
            VideoAudioRouting.Attach(webView);
            try
            {
                webView.Settings.AreDefaultContextMenusEnabled = false;
                webView.Settings.IsStatusBarEnabled = false;
                webView.Settings.AreDevToolsEnabled = false;
            }
            catch
            {
                // Settings are best-effort; playback must not fail if one is unavailable.
            }

            var assetsDirectory = Path.Combine(AppContext.BaseDirectory, "Assets");
            if (Directory.Exists(assetsDirectory))
            {
                webView.SetVirtualHostNameToFolderMapping(
                    YouTubePlayer.VirtualHostName,
                    assetsDirectory,
                    CoreWebView2HostResourceAccessKind.DenyCors);
            }
        }
    }
}
