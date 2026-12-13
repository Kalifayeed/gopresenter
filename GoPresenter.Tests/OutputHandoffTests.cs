using System.IO;
using System.Windows;
using System.Windows.Threading;
using GoPresenter.Helpers;
using Xunit;

namespace GoPresenter.Tests;

[Collection("DesktopMedia")]
public class OutputHandoffTests
{
    [Fact]
    public void OutgoingPlaybackContinuesWhileIncomingLoadsAndReveals()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.BeginInvoke(async () =>
            {
                OutputWindow? outgoing = null;
                OutputWindow? incoming = null;
                string sample = Path.Combine(AppContext.BaseDirectory, "TestData", "blue-video-only.mp4");
                try
                {
                    VideoAudioRouting.UseForProbe(new("", "Follow Windows default", ""));
                    outgoing = new OutputWindow { Width = 64, Height = 64, Left = -10000, Top = -10000, ShowActivated = false };
                    outgoing.SetPlaybackMuted(true);
                    outgoing.Show();
                    var firstReady = new TaskCompletionSource<bool>();
                    outgoing.WaitForMediaReady(sample, false, value => firstReady.TrySetResult(value));
                    outgoing.PlayVideo(sample, 0, false);
                    Assert.True(await firstReady.Task.WaitAsync(TimeSpan.FromSeconds(10)), "The outgoing video did not become ready.");
                    double beforeLoad = outgoing.PlaybackSeconds;

                    incoming = new OutputWindow();
                    incoming.SetPlaybackMuted(true);
                    LiveOutputTransition.PlaceBehind(incoming, outgoing, new Rect(-10000, -10000, 64, 64));
                    var secondReady = new TaskCompletionSource<bool>();
                    incoming.WaitForMediaReady(sample, false, value => secondReady.TrySetResult(value));
                    incoming.PlayVideo(sample, 0, false);
                    Assert.True(await secondReady.Task.WaitAsync(TimeSpan.FromSeconds(10)), "The incoming video did not become ready.");
                    await WaitForClockAsync(outgoing, beforeLoad);
                    Assert.True(outgoing.PlaybackSeconds > beforeLoad + 0.1, "Outgoing playback stopped during loading.");
                    double beforeWipe = outgoing.PlaybackSeconds;
                    await LiveOutputTransition.RevealAsync(outgoing, incoming, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
                    await WaitForClockAsync(outgoing, beforeWipe);
                    Assert.True(outgoing.PlaybackSeconds > beforeWipe + 0.1, "Outgoing playback froze during the reveal.");

                    LiveOutputTransition.PlaceBehind(outgoing, incoming, new Rect(-10000, -10000, 64, 64));
                    outgoing.PauseForStandby();
                    Assert.False(outgoing.IsVisible);
                    Assert.Null(((Microsoft.Web.WebView2.Wpf.WebView2)outgoing.FindName("WebView")).CoreWebView2);
                    LiveOutputTransition.PlaceBehind(outgoing, incoming, new Rect(-10000, -10000, 64, 64));
                    var reusedReady = new TaskCompletionSource<bool>();
                    outgoing.WaitForMediaReady(sample, false, value => reusedReady.TrySetResult(value));
                    outgoing.PlayVideo(sample, 1, false);
                    Assert.True(await reusedReady.Task.WaitAsync(TimeSpan.FromSeconds(10)));
                    Assert.True(outgoing.PlaybackSeconds >= 1);
                    LiveOutputTransition.Reset(incoming);
                    LiveOutputTransition.Reset(outgoing);
                    using var cancellation = new CancellationTokenSource();
                    cancellation.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LiveOutputTransition.RevealAsync(outgoing, incoming, cancellation.Token));
                }
                catch (Exception exception) { failure = exception; }
                finally
                {
                    outgoing?.CloseForShutdown();
                    incoming?.CloseForShutdown();
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            });
            Dispatcher.Run();
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(35)), "Output handoff scenario timed out.");
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static async Task WaitForClockAsync(OutputWindow output, double start)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (output.PlaybackSeconds <= start + 0.1 && elapsed.Elapsed < TimeSpan.FromSeconds(2))
            await Task.Delay(40);
    }
}
