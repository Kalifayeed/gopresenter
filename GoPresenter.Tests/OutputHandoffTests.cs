using System.IO;
using System.Text;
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
                string sample = Path.Combine(Path.GetTempPath(), $"GoPresenter-handoff-{Guid.NewGuid():N}.wav");
                try
                {
                    using (var writer = new BinaryWriter(File.Create(sample)))
                    {
                        writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(160036);
                        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16);
                        writer.Write((short)1); writer.Write((short)1); writer.Write(8000); writer.Write(16000);
                        writer.Write((short)2); writer.Write((short)16);
                        writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(160000); writer.Write(new byte[160000]);
                    }
                    outgoing = new OutputWindow { Width = 64, Height = 64, Left = -10000, Top = -10000, ShowActivated = false };
                    outgoing.SetPlaybackMuted(true);
                    outgoing.Show();
                    var firstReady = new TaskCompletionSource<bool>();
                    outgoing.WaitForMediaReady(sample, false, value => firstReady.TrySetResult(value));
                    outgoing.PlayVideo(sample, 0, false);
                    Assert.True(await firstReady.Task.WaitAsync(TimeSpan.FromSeconds(10)));
                    double beforeLoad = outgoing.PlaybackSeconds;

                    incoming = new OutputWindow();
                    incoming.SetPlaybackMuted(true);
                    LiveOutputTransition.PlaceBehind(incoming, outgoing, new Rect(-10000, -10000, 64, 64));
                    var secondReady = new TaskCompletionSource<bool>();
                    incoming.WaitForMediaReady(sample, false, value => secondReady.TrySetResult(value));
                    incoming.PlayVideo(sample, 0, false);
                    Assert.True(await secondReady.Task.WaitAsync(TimeSpan.FromSeconds(10)));
                    Assert.True(outgoing.PlaybackSeconds > beforeLoad + 0.1, "Outgoing playback stopped during loading.");
                    double beforeWipe = outgoing.PlaybackSeconds;
                    await LiveOutputTransition.RevealAsync(outgoing, incoming, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
                    await Task.Delay(150);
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
                    File.Delete(sample);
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
}
