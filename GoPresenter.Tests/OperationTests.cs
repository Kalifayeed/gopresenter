using System.IO;
using GoPresenter.Helpers;
using GoPresenter.Models;
using Xunit;

namespace GoPresenter.Tests;

public class OperationTests
{
    [Theory]
    [InlineData(10, 18, 8, 1, 1, false)]
    [InlineData(10, 10, 8, 1, 1, false)]
    [InlineData(10, 10, 8, 3, 1, false)]
    [InlineData(10, 10, 8, 2, 2, false)]
    [InlineData(10, 60, 1, 1, 1, true)]
    [InlineData(60, 10, 1, 1, 1, true)]
    [InlineData(10, 11, 8, 2, 2, true)]
    [InlineData(10, 18, 8, 1, 3, false)]
    public void PlaybackObservationsDistinguishSeekFromDelayedOrBufferingUpdates(
        double previous, double current, double elapsed, int previousState, int state, bool expected)
    {
        Assert.Equal(expected, PlaybackObservation.IsSeek(previous, current, elapsed, previousState, state));
    }

    [Fact]
    public void StaleTileCannotControlNewLiveSource()
    {
        var coordinator = new PlaybackCoordinator();
        var commands = new List<PlaybackCommand>();
        coordinator.CommandRequested += commands.Add;
        coordinator.Activate("video-a");
        Assert.True(coordinator.Synchronize("video-a", 12.75, false));
        coordinator.Activate("video-b");
        Assert.False(coordinator.Synchronize("video-a", 55, true));
        Assert.False(coordinator.Synchronize("video-b", double.NaN, true));
        Assert.False(coordinator.Synchronize("video-b", double.PositiveInfinity, true));
        Assert.False(coordinator.Synchronize("video-b", -1, true));
        Assert.Single(commands);
        Assert.Equal(12.75, commands[0].PositionSeconds);
        Assert.False(commands[0].Play);
        coordinator.Activate(null);
        Assert.False(coordinator.Synchronize("video-b", 0, true));
    }

    [Theory]
    [InlineData("Password=verysecret;Username=someone;Host=private-server")]
    [InlineData("failed https://user:verysecret@example.com/path?token=verysecret")]
    [InlineData("Token: verysecret")]
    [InlineData("postgresql://user:verysecret@private-server/db")]
    public void LogsRemoveCredentials(string input)
    {
        string sanitized = AppLog.Redact(input);
        Assert.DoesNotContain("verysecret", sanitized);
        Assert.DoesNotContain("private-server", sanitized);
    }

    [Fact]
    public void MusicScanFindsMixedFormatsInSubfoldersAndSupportsCancellation()
    {
        string folder = Path.Combine(Path.GetTempPath(), "GoPresenter-music-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(folder, "Album"));
        try
        {
            File.WriteAllText(Path.Combine(folder, "one.MP3"), "sample");
            File.WriteAllText(Path.Combine(folder, "Album", "two.flac"), "sample");
            File.WriteAllText(Path.Combine(folder, "Album", "three.mp4"), "sample");
            File.WriteAllText(Path.Combine(folder, "notes.txt"), "not music");
            Assert.Equal(3, MusicLibrary.Scan(folder).Count);
            Assert.Throws<OperationCanceledException>(() => MusicLibrary.Scan(folder, new CancellationToken(true)));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void PreflightFlagsMissingFilesAndRejectsUnsafeLinkSchemes()
    {
        var results = MediaPreflight.Inspect([
            new MediaItem { FilePath = "javascript:alert(1)", MediaType = "link", DisplayName = "invalid" },
            new MediaItem { FilePath = "https://www.youtube.com/watch?v=example", MediaType = "link", DisplayName = "online" },
            new MediaItem { FilePath = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".mp4"), MediaType = "video", DisplayName = "missing" }
        ]);
        Assert.All(results, result => Assert.True(result.NeedsAttention));
        Assert.Contains("Invalid", results[0].Result);
        Assert.Contains("rehearse", results[1].Result);
        Assert.Contains("missing", results[2].Result);
    }
}
