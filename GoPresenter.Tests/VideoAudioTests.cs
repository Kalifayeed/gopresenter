using System.IO;
using System.Windows;
using System.Windows.Threading;
using GoPresenter.Helpers;
using LibVLCSharp.WPF;
using NAudio.CoreAudioApi;
using Xunit;
namespace GoPresenter.Tests;

[Collection("DesktopMedia")]
public sealed class VideoAudioTests
{
    [AudioEndpointFact(AudioEndpointFactAttribute.Requirement.NamedVideo)]
    public void NamedVideoOutputUsesItsDeviceAndKeepsSeekPauseAndDefaultSwitchWorking()
    {
        Exception? failure=null;
        var thread=new Thread(()=> {
            var dispatcher=Dispatcher.CurrentDispatcher;
            dispatcher.BeginInvoke(async()=> {
                OutputWindow? window=null;
                try {
                    var device=SelectProbeOutput();
                    VideoAudioRouting.UseForProbe(device);
                    // Frequent keyframes make the seek fixture independent of VLC's keyframe fallback.
                    string file=Path.Combine(AppContext.BaseDirectory,"TestData","blue-seek-silent.mp4");
                    window=new OutputWindow { Width=160,Height=90,Left=-10000,Top=-10000,ShowActivated=false,ShowInTaskbar=false };
                    window.SetPlaybackMuted(true);window.Show();
                    var ready=new TaskCompletionSource<bool>();window.WaitForMediaReady(file,false,v=>ready.TrySetResult(v));window.PlayVideo(file,0,false);
                    Assert.True(await ready.Task.WaitAsync(TimeSpan.FromSeconds(20)));
                    var player=((VideoView)window.FindName("VlcVideoView")).MediaPlayer;
                    Assert.NotNull(player);Assert.True(player!.IsPlaying);
                    Assert.True(MusicAudioDevices.Same(device.DirectSoundId,player.OutputDevice));
                    var startWait = System.Diagnostics.Stopwatch.StartNew();
                    while (window.PlaybackSeconds < 0.25 && startWait.Elapsed < TimeSpan.FromSeconds(5))
                        await Task.Delay(40);
                    Assert.True(window.PlaybackSeconds >= 0.25, $"Routed video clock did not advance on {device.Name}.");
                    window.SyncLocalPlayback(3,false);
                    // The routed seek resolves asynchronously after native VLC reports the new position.
                    var seekWait = System.Diagnostics.Stopwatch.StartNew();
                    while ((player.IsPlaying || window.PlaybackSeconds is < 2.5 or > 3.5) &&
                           seekWait.Elapsed < TimeSpan.FromSeconds(5))
                        await Task.Delay(40);
                    Assert.False(player.IsPlaying);Assert.InRange(window.PlaybackSeconds,2.5,3.5);
                    window.ResumeVideo();
                    var resumeWait = System.Diagnostics.Stopwatch.StartNew();
                    while (!player.IsPlaying && resumeWait.Elapsed < TimeSpan.FromSeconds(5))
                        await Task.Delay(40);
                    Assert.True(player.IsPlaying, "Routed playback did not resume after seeking.");
                    VideoAudioRouting.UseForProbe(new("","Follow Windows default",""));window.PlayVideo(file,0,true);
                    Assert.False(player.IsPlaying);
                } catch(Exception ex) { failure=ex; }
                finally { window?.CloseForShutdown();VideoAudioRouting.UseForProbe(new("","Follow Windows default",""));dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            });
            Dispatcher.Run();
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(40)), "The routed video scenario timed out.");
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static VideoAudioDevice SelectProbeOutput()
    {
        using var enumerator = new MMDeviceEnumerator();
        var devices = VideoAudioRouting.Enumerate().Where(device => Guid.TryParse(device.DirectSoundId, out _));
        // Device enumeration order is unspecified. Prefer a PCM speaker or headphone endpoint
        // over a digital passthrough endpoint for the muted MP4 seek fixture.
        return devices.OrderByDescending(device =>
        {
            using var endpoint = enumerator.GetDevice(device.Id);
            var property = endpoint.Properties[PropertyKeys.PKEY_AudioEndpoint_FormFactor];
            int form = Convert.ToInt32(property?.Value);
            return form is 1 or 3 or 5;
        }).First();
    }
}
