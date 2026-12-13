using System.IO;
using System.Text;
using GoPresenter.Helpers;
using Xunit;

namespace GoPresenter.Tests;

[Collection("DesktopMedia")]
public class MusicRoutingTests
{
    [Fact]
    public void DefaultLevelDoesNotBoostAndDisablingBoostClampsImmediately()
    {
        using var player = new MusicPlayer();
        Assert.Equal(100, player.Volume);
        player.Volume = 180;
        Assert.Equal(100, player.Volume);
        player.BoostEnabled = true;
        player.Volume = 180;
        Assert.Equal(180, player.Volume);
        player.BoostEnabled = false;
        Assert.Equal(100, player.Volume);
    }

    [Theory]
    [InlineData("", "headphones", false)]
    [InlineData("speakers", "", false)]
    [InlineData("DEVICE", "device", false)]
    [InlineData("speakers", "headphones", true)]
    public void PrivateCueRequiresTwoExplicitDifferentOutputs(string music, string cue, bool expected) =>
        Assert.Equal(expected, MusicAudioDevices.CanCue(music, cue));

    [Fact]
    public void FadesStayWithinTheirEndpointsAndReachTheTarget()
    {
        Assert.Equal(0, MusicPlayer.FadeGain(0, 1, -1));
        Assert.Equal(1, MusicPlayer.FadeGain(0, 1, 2));
        Assert.Equal(0.5, MusicPlayer.FadeGain(1, 0, 0.5));
    }

    [Fact]
    public void TestToneHasBoundedSamplesAndSmoothSilentEndpoints()
    {
        string path = MusicPlayer.CreateTestTone();
        try
        {
            using var reader = new BinaryReader(File.OpenRead(path));
            Assert.Equal("RIFF", Encoding.ASCII.GetString(reader.ReadBytes(4)));
            reader.BaseStream.Position = 24;
            Assert.Equal(48000, reader.ReadInt32());
            reader.BaseStream.Position = 44;
            var samples = new List<short>();
            while (reader.BaseStream.Position < reader.BaseStream.Length) samples.Add(reader.ReadInt16());
            Assert.Equal(48000, samples.Count);
            Assert.Equal(0, samples[0]); Assert.Equal(0, samples[^1]);
            Assert.InRange(samples.Max(v => Math.Abs((int)v)), 3000, 3277);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void MissingNamedOutputCannotStartAndNeverFallsBackToDefault()
    {
        using var player = new MusicPlayer(() => [new("", "Windows default")]);
        string id = Guid.NewGuid().ToString("B");
        player.SelectOutput(id, "Disconnected headphones");
        Assert.True(player.OutputBlocked);
        Assert.Equal(id, player.OutputId);
        player.RefreshOutputs();
        Assert.False(player.IsPlaying);
        Assert.Contains("disconnected", player.OutputStatus, StringComparison.OrdinalIgnoreCase);
        Assert.Throws<ArgumentException>(() => player.SelectOutput("not-an-id", "bad device"));
    }

    [AudioEndpointFact(AudioEndpointFactAttribute.Requirement.NamedMusic)]
    public void NamedRouteIsVerifiedAndDisconnectionRequiresExplicitResume()
    {
        var devices = MusicAudioDevices.Enumerate();
        // A hardware test is meaningful only when Windows exposes a named output.
        var device = devices.FirstOrDefault(d => d.Id.Length > 0);
        Assert.NotNull(device);
        IReadOnlyList<MusicAudioDevice> available = devices;
        using var player = new MusicPlayer(() => Volatile.Read(ref available)) { FadeSeconds = 0.05 };
        string path = Silence();
        try
        {
            player.SelectOutput(device.Id, device.Name);
            player.SetPlaylist([path]); player.PlayAt(0);
            Assert.True(SpinWait.SpinUntil(() => player.OutputStatus.StartsWith("Playing"), TimeSpan.FromSeconds(12)), player.OutputStatus);
            Assert.True(MusicAudioDevices.Same(device.Id, player.ReportedOutputId));
            Volatile.Write(ref available, new MusicAudioDevice[] { new("", "Windows default") });
            player.RefreshOutputs();
            Assert.True(SpinWait.SpinUntil(() => !player.IsPlaying, TimeSpan.FromSeconds(3)));
            Assert.True(player.OutputBlocked);
            Volatile.Write(ref available, devices);
            player.RefreshOutputs();
            Assert.True(player.OutputBlocked);
            Assert.False(player.IsPlaying);
            player.Toggle();
            Assert.True(SpinWait.SpinUntil(() => player.OutputStatus.StartsWith("Playing"), TimeSpan.FromSeconds(10)), player.OutputStatus);
            Assert.False(player.OutputBlocked);
            player.Stop();
        }
        finally { player.Stop(); File.Delete(path); }
    }

    [AudioEndpointFact(AudioEndpointFactAttribute.Requirement.DefaultAndNamedMusic)]
    public void RoutingAndReplayGainChangesRetainPlaybackAndNewPlayCancelsFadeStop()
    {
        var devices = MusicAudioDevices.Enumerate();
        var device = devices.First(d => d.Id.Length > 0);
        using var player = new MusicPlayer { FadeSeconds = 0.15 };
        string path = Silence();
        try
        {
            player.SetPlaylist([path]); player.PlayAt(0, 2);
            Assert.True(SpinWait.SpinUntil(() => player.Position.TotalSeconds >= 2 && player.IsPlaying, TimeSpan.FromSeconds(12)));
            double before = player.Position.TotalSeconds;
            player.SelectOutput(device.Id, device.Name);
            Assert.True(SpinWait.SpinUntil(() => player.OutputStatus.StartsWith("Playing"), TimeSpan.FromSeconds(12)), player.OutputStatus);
            Assert.InRange(player.Position.TotalSeconds, before - 0.5, before + 4);
            player.SetReplayGain(true);
            Assert.True(SpinWait.SpinUntil(() => player.OutputStatus.StartsWith("Playing"), TimeSpan.FromSeconds(12)), player.OutputStatus);
            Assert.True(player.ReplayGainEnabled);
            player.Toggle();
            Assert.True(SpinWait.SpinUntil(() => !player.IsPlaying, TimeSpan.FromSeconds(3)));
            player.SelectOutput("", "Windows default");
            Assert.True(SpinWait.SpinUntil(() => player.OutputStatus.StartsWith("Paused"), TimeSpan.FromSeconds(12)), player.OutputStatus);
            Assert.False(player.IsPlaying);
            player.Toggle();
            Assert.True(SpinWait.SpinUntil(() => player.OutputStatus.StartsWith("Playing"), TimeSpan.FromSeconds(10)));
            player.FadeOutAndStop(); player.PlayAt(0, 1);
            Assert.True(SpinWait.SpinUntil(() => player.OutputStatus.StartsWith("Playing"), TimeSpan.FromSeconds(10)));
            Thread.Sleep(400);
            Assert.True(player.IsPlaying);
            player.FadeOutAndStop();
            Assert.True(SpinWait.SpinUntil(() => player.OutputStatus.StartsWith("Stopped"), TimeSpan.FromSeconds(3)));
        }
        finally { player.Stop(); File.Delete(path); }
    }

    private static string Silence()
    {
        string path = Path.Combine(Path.GetTempPath(), "GoPresenter-routing-test-" + Guid.NewGuid().ToString("N") + ".wav");
        using var writer = new BinaryWriter(File.Create(path));
        const int bytes = 48000 * 2 * 15;
        writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + bytes);
        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16);
        writer.Write((short)1); writer.Write((short)1); writer.Write(48000); writer.Write(96000);
        writer.Write((short)2); writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(bytes); writer.Write(new byte[bytes]);
        return path;
    }
}
