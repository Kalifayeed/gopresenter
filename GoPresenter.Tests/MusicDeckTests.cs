using System.IO;
using System.Text;
using GoPresenter.Helpers;
using Xunit;

namespace GoPresenter.Tests;

public class MusicQueueTests
{
    [Fact]
    public void M3uRoundTripKeepsOrderDuplicatesAndUnicodeAndReadsRelativePaths()
    {
        string root = Path.Combine(Path.GetTempPath(), "playlist-" + Guid.NewGuid()); Directory.CreateDirectory(root);
        try {
            string song = Path.Combine(root,"Worship 日本語.wav"); File.WriteAllBytes(song, new byte[1]);
            string playlist = Path.Combine(root,"test.m3u8");
            MusicPlaylistFile.Write(playlist,new[]{song,song}); Assert.Equal(new[]{song,song},MusicPlaylistFile.Read(playlist));
            File.WriteAllText(playlist,"#EXTM3U\n#comment\nWorship 日本語.wav\nmissing.mp3\n");
            Assert.Equal(new[]{song},MusicPlaylistFile.Read(playlist));
        } finally { Directory.Delete(root,true); }
    }
    [Fact]
    public void RepeatModesAndExplicitNextHavePredictableBoundaries()
    {
        var queue = new MusicQueue(3) { Repeat = MusicRepeatMode.Off };
        queue.Commit(2); Assert.Null(queue.PeekNext());
        queue.Repeat = MusicRepeatMode.All; Assert.Equal(0, queue.PeekNext());
        queue.Invalidate(); queue.Repeat = MusicRepeatMode.One;
        Assert.Equal(2, queue.PeekNext());
        queue.QueueNext(1); Assert.Equal(1, queue.PeekNext());
        queue.Commit(1); Assert.Equal(1, queue.PeekNext());
        Assert.Equal(2, queue.PeekNext(manual: true));
    }
    [Fact]
    public void ShuffleReservesStableNextAndExhaustsTheCycleWithoutRepeats()
    {
        var queue = new MusicQueue(5, new Random(7)) { Repeat = MusicRepeatMode.Off, Shuffle = true };
        queue.Commit(0); var played = new List<int> { 0 };
        while (queue.PeekNext() is int next)
        {
            Assert.Equal(next, queue.PeekNext());
            played.Add(next); queue.Commit(next);
        }
        Assert.Equal(5, played.Count); Assert.Equal(5, played.Distinct().Count());
        queue.Repeat = MusicRepeatMode.All;
        Assert.NotEqual(queue.Current, queue.PeekNext());
    }
    [Fact]
    public void AddingTracksKeepsCurrentReservationAndHistorySupportsPrevious()
    {
        var queue = new MusicQueue(3) { Repeat = MusicRepeatMode.Off };
        queue.Commit(0); Assert.Equal(1, queue.PeekNext());
        queue.Extend(4); Assert.Equal(1, queue.PeekNext());
        queue.Commit(1); queue.Commit(2);
        int previous = queue.Previous(); Assert.Equal(1, previous); queue.Commit(previous, false);
        Assert.Equal(0, queue.Previous());
        queue.QueueNext(3); queue.MarkFailed(3); Assert.NotEqual(3, queue.PeekNext());
    }
}

[Collection("DesktopMedia")]
public class MusicDeckTests
{
    [AudioEndpointFact]
    public void ShortIncomingTrackCapsLongCrossfadeInsteadOfEndingBeforePromotion()
    {
        string a = Silence(6), b = Silence(2);
        using var session = new MusicSession { Repeat = MusicRepeatMode.Off, CrossfadeSeconds = 15 };
        try
        {
            session.SetPlaylist([a, b]); session.PlayAt(0);
            Wait(() => session.CurrentIndex == 1 && session.IsPlaying, 10, "Short incoming track was not promoted while playing");
            Assert.InRange(session.Position.TotalSeconds, 0.5, 1.8);
        }
        finally { session.Stop(); File.Delete(a); File.Delete(b); }
    }
    [AudioEndpointFact]
    public void AutomaticOverlapCanPauseResumeAndPromoteWithoutExternalNextHandler()
    {
        string a = Silence(6), b = Silence(6);
        using var session = new MusicSession { Repeat = MusicRepeatMode.Off, CrossfadeSeconds = 1 };
        try
        {
            session.SetPlaylist([a, b]); session.PlayAt(0);
            Wait(() => session.IsMixing && session.MixProgress > 0.1, 10, "Automatic crossfade did not start: " + session.NextStatus);
            Assert.Equal(0, session.CurrentIndex); Assert.Equal(b, session.NextTrack);
            session.Toggle(); Wait(() => !session.IsPlaying, 3, "Both decks must pause");
            double progress = session.MixProgress; Thread.Sleep(200);
            Assert.InRange(session.MixProgress, progress - 0.01, progress + 0.01);
            session.Toggle(); Wait(() => session.CurrentIndex == 1 && session.IsPlaying, 5, "Incoming deck was not promoted");
            Assert.Null(session.NextTrack);
            session.Stop(); Thread.Sleep(150); Assert.False(session.IsPlaying); Assert.False(session.IsMixing);
        }
        finally { session.Stop(); File.Delete(a); File.Delete(b); }
    }
    [AudioEndpointFact]
    public void AutoNextOffStopsAtEndAndManualNextStillWorks()
    {
        string a = Silence(2), b = Silence(4);
        using var session = new MusicSession { AutoAdvance = false, CrossfadeSeconds = 1, Repeat = MusicRepeatMode.Off };
        try
        {
            session.SetPlaylist([a, b]); session.PlayAt(0);
            Wait(() => session.IsPlaying, 6, "First track did not start");
            Wait(() => !session.IsPlaying, 6, "Auto-next off must end playback");
            Assert.Equal(0, session.CurrentIndex);
            session.Next(); Wait(() => session.CurrentIndex == 1 && session.IsPlaying, 5, "Manual next failed");
        }
        finally { session.Stop(); File.Delete(a); File.Delete(b); }
    }
    [AudioEndpointFact]
    public void QueuedNextOverridesOrderAndStopCancelsBothDecks()
    {
        string a = Silence(8), b = Silence(8), c = Silence(8);
        using var session = new MusicSession { CrossfadeSeconds = 1, AutoAdvance = false };
        try
        {
            session.SetPlaylist([a, b]); session.PlayAt(0);
            Wait(() => session.IsPlaying, 6, "Music did not start");
            session.AddTracks([c]); Assert.Equal(0, session.CurrentIndex); Assert.True(session.IsPlaying);
            session.QueueNext(2); Assert.Equal(c, session.NextTrack); session.Next();
            Wait(() => session.IsMixing, 5, "Manual crossfade did not start");
            session.Stop(); Thread.Sleep(1500);
            Assert.False(session.IsPlaying); Assert.False(session.IsMixing); Assert.Equal(0, session.CurrentIndex);
        }
        finally { session.Stop(); File.Delete(a); File.Delete(b); File.Delete(c); }
    }
    [AudioEndpointFact(AudioEndpointFactAttribute.Requirement.NamedMusic)]
    public void DeviceLossDuringMixPausesWithoutAutomaticReconnectResume()
    {
        var devices = MusicAudioDevices.Enumerate(); var device = devices.First(d => d.Id.Length > 0);
        IReadOnlyList<MusicAudioDevice> available = devices;
        using var session = new MusicSession(() => new MusicPlayer(() => Volatile.Read(ref available))) { CrossfadeSeconds = 2, AutoAdvance = false };
        string a = Silence(8), b = Silence(8);
        try
        {
            session.SelectOutput(device.Id, device.Name); session.SetPlaylist([a, b]); session.PlayAt(0);
            Wait(() => session.IsPlaying, 6, "Music did not start"); session.Next();
            Wait(() => session.IsMixing, 5, "Mix did not start");
            Volatile.Write(ref available, new MusicAudioDevice[] { new("", "Windows default") });
            session.RefreshOutputs(); Wait(() => !session.IsPlaying, 3, "Device loss did not pause music");
            Assert.True(session.OutputBlocked);
            Volatile.Write(ref available, devices); session.RefreshOutputs(); Thread.Sleep(200);
            Assert.False(session.IsPlaying); Assert.True(session.OutputBlocked);
        }
        finally { session.Stop(); File.Delete(a); File.Delete(b); }
    }
    [AudioEndpointFact]
    public void QueueEditsPreserveActivePlaybackAndRemapTheNextTrack()
    {
        using var session = new MusicSession { AutoAdvance = false, Repeat = MusicRepeatMode.Off };
        string a = Silence(12), b = Silence(12), c = Silence(12);
        try {
            session.SetPlaylist(new[]{a,b}); session.PlayAt(0);
            Wait(()=>session.Position.TotalSeconds > 1, 6,"Playback did not advance");
            var before = session.Position;
            session.EditPlaylist(new[]{c,a,b},1);
            Assert.Equal(a,session.CurrentTrack); Assert.Equal(1,session.CurrentIndex); Assert.Equal(b,session.NextTrack);
            Assert.True(session.IsPlaying); Assert.True(session.Position >= before-TimeSpan.FromMilliseconds(200));
            session.EditPlaylist(new[]{a,c},0); Assert.Equal(c,session.NextTrack);
            Assert.Throws<InvalidOperationException>(()=>session.EditPlaylist(new[]{c},0));
            Assert.Equal(a,session.CurrentTrack); Assert.True(session.IsPlaying);
        } finally { session.Stop(); File.Delete(a);File.Delete(b);File.Delete(c); }
    }
    private static void Wait(Func<bool> predicate, int seconds, string message) =>
        Assert.True(SpinWait.SpinUntil(predicate, TimeSpan.FromSeconds(seconds)), message);
    private static string Silence(int seconds)
    {
        string path = Path.Combine(Path.GetTempPath(), "GoPresenter-deck-test-" + Guid.NewGuid().ToString("N") + ".wav");
        int bytes = 48000 * 2 * seconds;
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + bytes);
        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16);
        writer.Write((short)1); writer.Write((short)1); writer.Write(48000); writer.Write(96000); writer.Write((short)2); writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(bytes); writer.Write(new byte[bytes]); return path;
    }
}
