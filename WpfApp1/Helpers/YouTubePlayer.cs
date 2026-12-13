using System;
using System.Collections.Generic;

namespace GoPresenter.Helpers
{
    internal static class YouTubePlayer
    {
        public const string VirtualHostName = "gopresenter.local";
        public const string PlayerPageName = "YouTubePlayer.html";

        /// <summary>
        /// Resolves a link to something a WebView2 can load: the custom YouTube player page for
        /// YouTube links, or the original address for any other web video.
        /// </summary>
        public static Uri CreatePlaybackUri(string source, bool autoPlay, bool muted, double startSeconds = -1)
            => TryCreatePlayerUri(source, autoPlay, muted, out var playerUri, startSeconds)
                ? playerUri!
                : new Uri(source, UriKind.Absolute);

        public static bool IsYouTubeLink(string source)
            => Uri.TryCreate(source, UriKind.Absolute, out var uri) && IsYouTubeHost(uri.Host);

        public static bool TryCreatePlayerUri(string source, bool autoPlay, bool muted, out Uri? playerUri, double startSeconds = -1)
        {
            playerUri = null;

            if (!Uri.TryCreate(source, UriKind.Absolute, out var sourceUri) || !IsYouTubeHost(sourceUri.Host))
                return false;

            var videoId = GetVideoId(sourceUri);
            var playlistId = GetQueryParameter(sourceUri, "list");

            if (string.IsNullOrWhiteSpace(videoId) && string.IsNullOrWhiteSpace(playlistId))
                return false;

            var parameters = new List<string>
            {
                $"autoplay={(autoPlay ? "1" : "0")}",
                $"muted={(muted ? "1" : "0")}",
                $"preview={(muted ? "1" : "0")}"
            };

            if (!string.IsNullOrWhiteSpace(videoId))
                parameters.Add($"video={Uri.EscapeDataString(videoId)}");

            if (!string.IsNullOrWhiteSpace(playlistId))
                parameters.Add($"list={Uri.EscapeDataString(playlistId)}");

            var index = GetQueryParameter(sourceUri, "index");
            if (!string.IsNullOrWhiteSpace(index))
                parameters.Add($"index={Uri.EscapeDataString(index)}");

            if (startSeconds > 0)
                parameters.Add($"start={(int)Math.Floor(startSeconds)}");

            playerUri = new Uri($"https://{VirtualHostName}/{PlayerPageName}?{string.Join("&", parameters)}");
            return true;
        }

        private static bool IsYouTubeHost(string host)
            => host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase)
               || host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase)
               || host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase)
               || host.Equals("youtube-nocookie.com", StringComparison.OrdinalIgnoreCase)
               || host.EndsWith(".youtube-nocookie.com", StringComparison.OrdinalIgnoreCase);

        private static string? GetVideoId(Uri uri)
        {
            if (uri.Host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase))
                return uri.AbsolutePath.Trim('/');

            var segments = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length >= 2 && (segments[0].Equals("embed", StringComparison.OrdinalIgnoreCase)
                                      || segments[0].Equals("shorts", StringComparison.OrdinalIgnoreCase)
                                      || segments[0].Equals("live", StringComparison.OrdinalIgnoreCase)))
                return segments[1];

            return GetQueryParameter(uri, "v");
        }

        private static string? GetQueryParameter(Uri uri, string key)
        {
            foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var separatorIndex = pair.IndexOf('=');
                var encodedKey = separatorIndex >= 0 ? pair[..separatorIndex] : pair;
                if (!Uri.UnescapeDataString(encodedKey).Equals(key, StringComparison.OrdinalIgnoreCase))
                    continue;

                var encodedValue = separatorIndex >= 0 ? pair[(separatorIndex + 1)..] : string.Empty;
                return Uri.UnescapeDataString(encodedValue.Replace('+', ' '));
            }

            return null;
        }
    }
}
