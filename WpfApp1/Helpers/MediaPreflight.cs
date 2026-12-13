using System.IO;
using GoPresenter.Models;

namespace GoPresenter.Helpers;

public sealed record MediaCheck(string Label, string Result, bool NeedsAttention);

public static class MediaPreflight
{
    public static IReadOnlyList<MediaCheck> Inspect(IEnumerable<MediaItem> items, CancellationToken cancellationToken = default)
    {
        var results = new List<MediaCheck>();
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (item.MediaType == "link")
                {
                    bool valid = Uri.TryCreate(item.FilePath, UriKind.Absolute, out var address) &&
                        (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp);
                    results.Add(new(item.Label, valid ? "Online source: rehearse playback before service" : "Invalid video address", true));
                }
                else if (item.MediaType == "feed")
                    results.Add(new(item.Label, "Live input: check the connected device", true));
                else if (!File.Exists(item.FilePath))
                    results.Add(new(item.Label, "File missing: relink or remove this library entry", true));
                else
                {
                    using var file = File.Open(item.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    results.Add(new(item.Label, file.Length > 0 ? "File readable" : "Empty file", file.Length == 0));
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                results.Add(new(item.Label, "File cannot be read", true));
            }
        }
        return results;
    }
}
