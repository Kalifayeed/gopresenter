using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GoPresenter;
using GoPresenter.Helpers;
using GoPresenter.Models;
using GoPresenter.Views;
using System.IO;

internal static class PerformanceProbe
{
    public static int Run(string path, bool isolated = true, string? executable = null)
    {
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        string mediaFolder = Path.Combine(Path.GetTempPath(), "GoPresenter-stress-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(mediaFolder);
        var items = new List<MediaItem>();
        for (int index = 0; index < 6; index++)
        {
            string copy = Path.Combine(mediaFolder, $"preview-{index}.mp4");
            File.Copy(path, copy);
            items.Add(new MediaItem { Id = index.ToString(), FilePath = copy, MediaType = "video", DisplayName = "Probe " + index });
        }
        var previews = isolated ? new MultiviewSession(items, Dispatcher.CurrentDispatcher,
            executable: executable ?? Path.Combine(AppContext.BaseDirectory, "GoPresenter.exe")) : null;
        var shared = isolated ? null : new MultiviewWindow(items);
        var control = new Window
        {
            Title = "GoPresenter performance probe", Width = 720, Height = 440,
            ShowActivated = false, ShowInTaskbar = false,
            Content = new TextBox { Text = "Operator controls remain responsive while six previews play.", Margin = new Thickness(20) }
        };
        var outgoing = new OutputWindow { Width = 480, Height = 270, Left = 20, Top = 20 };
        var incoming = new OutputWindow();
        var delays = new List<double>();
        var heartbeat = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
        long previous = Stopwatch.GetTimestamp();
        heartbeat.Tick += (_, _) =>
        {
            long now = Stopwatch.GetTimestamp();
            delays.Add(Math.Max(0, Stopwatch.GetElapsedTime(previous, now).TotalMilliseconds - 50));
            previous = now;
        };
        int result = 0;
        control.Loaded += async (_, _) =>
        {
            try
            {
                void ShowPreviews(MultiviewWindow window)
                {
                    window.MinWidth = 0; window.MinHeight = 0; window.Width = 720; window.Height = 440;
                    window.ShowActivated = false; window.ShowInTaskbar = false; window.Show();
                }
                if (previews != null) await previews.ConfigureProbeAsync();
                else ShowPreviews(shared!);
                await Task.Delay(1800);
                outgoing.SetPlaybackMuted(true);
                outgoing.Show();
                var ready = new TaskCompletionSource<bool>();
                outgoing.WaitForMediaReady(items[0].FilePath, false, value => ready.TrySetResult(value));
                outgoing.PlayVideo(items[0].FilePath, 0, false);
                if (!await ready.Task.WaitAsync(TimeSpan.FromSeconds(12))) throw new InvalidOperationException("Initial playback failed.");
                previous = Stopwatch.GetTimestamp();
                heartbeat.Start();
                for (int iteration = 0; iteration < 5; iteration++)
                {
                    var stageTimer = Stopwatch.StartNew();
                    incoming.SetPlaybackMuted(true);
                    LiveOutputTransition.PlaceBehind(incoming, outgoing, new Rect(20, 20, 480, 270));
                    double placement = stageTimer.Elapsed.TotalMilliseconds;
                    var prepared = new TaskCompletionSource<bool>();
                    string next = items[iteration + 1].FilePath;
                    incoming.WaitForMediaReady(next, false, value => prepared.TrySetResult(value));
                    incoming.PlayVideo(next, 0, false);
                    if (!await prepared.Task.WaitAsync(TimeSpan.FromSeconds(12))) throw new InvalidOperationException("Standby playback failed.");
                    double preparedAt = stageTimer.Elapsed.TotalMilliseconds;
                    await LiveOutputTransition.RevealAsync(outgoing, incoming, CancellationToken.None);
                    double revealedAt = stageTimer.Elapsed.TotalMilliseconds;
                    LiveOutputTransition.PlaceBehind(outgoing, incoming, new Rect(20, 20, 480, 270));
                    outgoing.PauseForStandby();
                    (outgoing, incoming) = (incoming, outgoing);
                    Console.WriteLine($"Handoff {iteration + 1}: placement={placement:F0} ms; prepare={preparedAt - placement:F0} ms; fade={revealedAt - preparedAt:F0} ms; recycle={stageTimer.Elapsed.TotalMilliseconds - revealedAt:F0} ms.");
                    await Task.Delay(250);
                }
                var ordered = delays.Order().ToList();
                int advancing = 0;
                foreach (var item in items)
                {
                    var state = previews != null ? await previews.GetPlaybackStateAsync(item.FilePath, CancellationToken.None) : shared!.GetPlaybackState(item.FilePath);
                    if (state is { Position: > 0, Paused: false }) advancing++;
                }
                Console.WriteLine($"Independently advancing previews={advancing}/6.");
                Console.WriteLine($"Six moving previews; five handoffs; UI heartbeat samples={ordered.Count}; p95 lateness={ordered[(int)((ordered.Count - 1) * 0.95)]:F1} ms; maximum lateness={ordered[^1]:F1} ms.");
            }
            catch (Exception exception) { Console.Error.WriteLine(exception); result = 1; }
            finally
            {
                heartbeat.Stop();
                var closed = new TaskCompletionSource();
                if (previews != null)
                {
                    previews.Closed += () => closed.TrySetResult();
                    previews.Close();
                }
                else { shared!.Close(); closed.TrySetResult(); }
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
                outgoing.CloseForShutdown();
                incoming.CloseForShutdown();
                control.Close();
                if (Path.GetDirectoryName(Path.GetFullPath(mediaFolder)) == Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar))
                    try { Directory.Delete(mediaFolder, true); } catch (IOException) { }
                application.Shutdown();
            }
        };
        control.Show();
        application.Run();
        return result;
    }
}
