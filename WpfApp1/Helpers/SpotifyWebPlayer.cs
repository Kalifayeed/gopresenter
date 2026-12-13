using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace GoPresenter.Helpers;

internal sealed record SpotifyMediaSupport(bool Widevine, bool PlayReady)
{
    public bool ProtectedAudioAvailable => Widevine || PlayReady;
}

internal static class SpotifyWebPlayer
{
    public const string Home = "https://open.spotify.com/";
    public const string Download = "https://www.spotify.com/download/windows/";

    public static bool IsSpotifyPage(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        (uri.Host == "spotify.com" || uri.Host.EndsWith(".spotify.com", StringComparison.OrdinalIgnoreCase));

    // Probe only browser capabilities from a blank secure origin. Spotify runs unmodified.
    public static async Task<SpotifyMediaSupport> CheckMediaAsync(CoreWebView2 web)
    {
        const string script = """
            (async () => {
                const supports = async (name, robustness) => {
                    try {
                        const audio = {contentType: 'audio/mp4; codecs="mp4a.40.2"'};
                        if (robustness) audio.robustness = robustness;
                        await navigator.requestMediaKeySystemAccess(name, [{initDataTypes: ['cenc'], audioCapabilities: [audio]}]);
                        return true;
                    } catch { return false; }
                };
                const result = {widevine: await supports('com.widevine.alpha', ''),
                    playReady: await supports('com.microsoft.playready', '') ||
                        await supports('com.microsoft.playready.recommendation', '2000')};
                chrome.webview.postMessage(result);
            })();
            """;
        var result = new TaskCompletionSource<SpotifyMediaSupport>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (e.Source != "https://spotify-check.gopresenter.invalid/") return;
            using var data = JsonDocument.Parse(e.WebMessageAsJson);
            result.TrySetResult(new(data.RootElement.GetProperty("widevine").GetBoolean(),
                data.RootElement.GetProperty("playReady").GetBoolean()));
        }

        void ServeCheck(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes("<!doctype html><meta charset=utf-8><script>" + script + "</script>");
            e.Response = web.Environment.CreateWebResourceResponse(
                new System.IO.MemoryStream(bytes), 200, "OK", "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
        }

        const string origin = "https://spotify-check.gopresenter.invalid/";
        web.AddWebResourceRequestedFilter(origin, CoreWebView2WebResourceContext.Document);
        web.WebResourceRequested += ServeCheck;
        web.WebMessageReceived += OnMessage;
        try
        {
            web.Navigate(origin);
            return await result.Task.WaitAsync(TimeSpan.FromSeconds(12));
        }
        finally
        {
            web.WebMessageReceived -= OnMessage;
            web.WebResourceRequested -= ServeCheck;
            web.RemoveWebResourceRequestedFilter(origin, CoreWebView2WebResourceContext.Document);
        }
    }
}
