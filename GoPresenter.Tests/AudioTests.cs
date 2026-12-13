using GoPresenter.Helpers;
using Xunit;

namespace GoPresenter.Tests;

[Collection("DesktopMedia")]
public class AudioTests
{
    [Fact]
    public void NativePlayerAcceptsTonePresetsAndVolumeInBothDirections()
    {
        using var player = new MusicPlayer();
        foreach (string tone in new[] { "Flat", "Speech", "Warm", "Flat" }) player.SetTone(tone);
        player.Volume = 35;
        Assert.Equal(35, player.Volume);
        player.Volume = 150;
        Assert.Equal(100, player.Volume);
        player.BoostEnabled = true;
        player.Volume = 150;
        Assert.Equal(150, player.Volume);
        player.Volume = 300;
        Assert.Equal(MusicPlayer.MaximumVolume, player.Volume);
        player.Volume = -1;
        Assert.Equal(0, player.Volume);
    }
}
