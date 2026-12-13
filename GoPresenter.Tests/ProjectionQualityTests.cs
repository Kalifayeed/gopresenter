using System.Text.Json;
using GoPresenter.Helpers;
using GoPresenter.Models;
using GoPresenter.Views;
using Xunit;

namespace GoPresenter.Tests;

public class ProjectionQualityTests
{
    [Theory]
    [InlineData(1920, 1080, 1920, 1080, true)]
    [InlineData(1280, 720, 1920, 1080, false)]
    [InlineData(1920, 1080, 3840, 2160, false)]
    [InlineData(3840, 2160, 1920, 1080, false)]
    [InlineData(0, 0, 1920, 1080, false)]
    public void TransitionsNeverResampleMismatchedProjectionSurfaces(int sourceWidth, int sourceHeight, int width, int height, bool expected)
    {
        Assert.Equal(expected, ProjectionQuality.MatchesNativeSize(sourceWidth, sourceHeight, width, height));
    }

    [Fact]
    public void QualityReportExplainsUpscalingWithoutClaimingToRestoreDetail()
    {
        Assert.Contains("enlarged", ProjectionQuality.Describe(1280, 720, 1920, 1080));
        Assert.Contains("No upscaling", ProjectionQuality.Describe(1920, 1080, 1920, 1080));
        Assert.Contains("not available", ProjectionQuality.Describe(1920, 1080, 0, 0));
    }

    [Fact]
    public void PreviewProtocolPreservesMediaDataWithoutSerializingThumbnails()
    {
        var message = new PreviewMessage
        {
            Kind = "live", Position = 42.75, Paused = true,
            Item = new MediaItem { Id = "one", FilePath = "C:/missing.mp4", MediaType = "video", DisplayName = "First" }
        };
        string json = JsonSerializer.Serialize(message, PreviewProtocol.Options);
        Assert.DoesNotContain("Thumbnail", json);
        var restored = JsonSerializer.Deserialize<PreviewMessage>(json, PreviewProtocol.Options)!;
        Assert.Equal("C:/missing.mp4", restored.Item!.FilePath);
        Assert.Equal("First", restored.Item.DisplayName);
        Assert.Equal(42.75, restored.Position);
        Assert.True(restored.Paused);
    }
}
