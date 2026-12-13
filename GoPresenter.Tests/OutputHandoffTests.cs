using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using GoPresenter.Helpers;
using Xunit;

namespace GoPresenter.Tests;

[Collection("DesktopMedia")]
public class OutputHandoffTests
{
    [AudioEndpointFact]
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

    [Fact]
    public void NativeHandoffRevealsIncomingAndKeepsOutgoingReadyForReuse()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var bounds = new Rect(-10000, -10000, 320, 160);
                var outgoing = new Window { ShowActivated = false, ShowInTaskbar = false, Topmost = true, WindowStyle = WindowStyle.None };
                var incoming = new Window { ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
                try
                {
                    outgoing.Show();
                    DisplayService.PlaceFullScreen(outgoing, bounds);
                    LiveOutputTransition.PlaceBehind(incoming, outgoing, bounds);
                    Assert.True(DisplayService.IsAt(incoming, bounds));
                    Assert.Equal(0, WindowRegionType(outgoing));

                    using var cancellation = new CancellationTokenSource();
                    cancellation.Cancel();
                    Assert.Throws<OperationCanceledException>(() =>
                    {
                        LiveOutputTransition.RevealAsync(outgoing, incoming, cancellation.Token).GetAwaiter().GetResult();
                    });
                    Assert.Equal(0, WindowRegionType(outgoing));

                    LiveOutputTransition.RevealAsync(outgoing, incoming, CancellationToken.None).GetAwaiter().GetResult();
                    Assert.Equal(1, WindowRegionType(outgoing)); // NULLREGION, so only incoming is drawn
                    Assert.Equal(0, WindowRegionType(incoming));

                    LiveOutputTransition.PlaceBehind(outgoing, incoming, bounds);
                    Assert.Equal(0, WindowRegionType(outgoing));
                    Assert.True(DisplayService.IsAt(outgoing, bounds));
                }
                finally
                {
                    incoming.Close();
                    outgoing.Close();
                }
            }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "Native handoff did not finish.");
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static int WindowRegionType(Window window)
    {
        var region = CreateRectRgn(0, 0, 0, 0);
        Assert.NotEqual(IntPtr.Zero, region);
        try { return GetWindowRgn(new WindowInteropHelper(window).Handle, region); }
        finally { DeleteObject(region); }
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowRgn(IntPtr window, IntPtr region);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr handle);

    private static async Task WaitForClockAsync(OutputWindow output, double start)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (output.PlaybackSeconds <= start + 0.1 && elapsed.Elapsed < TimeSpan.FromSeconds(2))
            await Task.Delay(40);
    }
}
