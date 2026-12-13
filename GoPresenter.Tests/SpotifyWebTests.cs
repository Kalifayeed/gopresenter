using GoPresenter.Helpers;
using Xunit;

namespace GoPresenter.Tests;

public sealed class SpotifyWebTests
{
    [Theory]
    [InlineData("https://open.spotify.com/", true)]
    [InlineData("https://accounts.spotify.com/en/login", true)]
    [InlineData("https://spotify.com/", true)]
    [InlineData("http://open.spotify.com/", false)]
    [InlineData("https://spotify.com.example.org/", false)]
    [InlineData("https://otherspotify.com/", false)]
    [InlineData("https://example.org@open.spotify.com/", false)]
    [InlineData("https://open.spotify.com:8080/", false)]
    public void EmbeddedBrowserAllowsOnlyOfficialSpotifyPages(string address, bool expected) =>
        Assert.Equal(expected, SpotifyWebPlayer.IsSpotifyPage(new Uri(address)));

    [Fact]
    public void SpotifyRouteMatchesDeviceIdentityAndPolicy()
    {
        VideoAudioDevice[] endpoints =
        [
            new("", "Follow Windows default", ""),
            new("{0.0.0.00000000}.{a}", "Headphones", "{ABC}"),
            new("{0.0.0.00000000}.{b}", "Headphones", "{DEF}")
        ];
        var output = SpotifyWindowsOutput.ResolveOutput("{def}", endpoints);
        Assert.Equal(endpoints[2], output);
        Assert.Equal(endpoints[0], SpotifyWindowsOutput.ResolveOutput("", endpoints));
        Assert.Throws<InvalidOperationException>(() => SpotifyWindowsOutput.ResolveOutput("{999}", endpoints));
        Assert.True(SpotifyWindowsOutput.MatchesPolicy(@"\\?\SWD#MMDEVAPI#" + output.Id + "#{e6327cad-dcec-4949-ae8a-991e976a79d2}", output.Id));
        Assert.False(SpotifyWindowsOutput.MatchesPolicy(output.Id + "suffix", output.Id));
        Assert.True(SpotifyWindowsOutput.MatchesPolicy(null, ""));
        Assert.False(SpotifyWindowsOutput.MatchesPolicy(output.Id, ""));
    }
}
