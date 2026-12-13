using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using GoPresenter.Helpers;
using GoPresenter.Models;

namespace GoPresenter.Views;

internal static class PreviewProtocol
{
    public static readonly JsonSerializerOptions Options = new() { IncludeFields = true, IgnoreReadOnlyProperties = true };
}

internal sealed class PreviewMessage
{
    public string Kind { get; set; } = "";
    public long RequestId { get; set; }
    public long Owner { get; set; }
    public MediaItem? Item { get; set; }
    public List<MediaItem>? Items { get; set; }
    public string? Text { get; set; }
    public double Position { get; set; }
    public bool Paused { get; set; }
    public bool Available { get; set; }
}

internal static class MultiviewProcessHost
{
    public static async Task RunAsync(Application application, string pipeName)
    {
        MultiviewWindow? window = null;
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var gate = new SemaphoreSlim(1);
        try
        {
            await pipe.ConnectAsync(20000);
            using var reader = new StreamReader(pipe, leaveOpen: true);
            using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            async Task SendAsync(PreviewMessage message)
            {
                try
                {
                    await gate.WaitAsync();
                    try { await writer.WriteLineAsync(JsonSerializer.Serialize(message, PreviewProtocol.Options)); }
                    finally { gate.Release(); }
                }
                catch (IOException) { application.Shutdown(); }
            }
            application.DispatcherUnhandledException += (_, args) =>
            {
                AppLog.Write("multiview", "Preview process error.", args.Exception);
                args.Handled = true;
                _ = SendAsync(new PreviewMessage { Kind = "error", Text = "Preview playback encountered an error." });
            };
            while (await reader.ReadLineAsync() is { } line)
            {
                var message = JsonSerializer.Deserialize<PreviewMessage>(line, PreviewProtocol.Options);
                if (message == null) continue;
                if (message.Kind == "init")
                {
                    window = new MultiviewWindow(message.Items ?? []);
                    if (message.Owner != 0) new WindowInteropHelper(window).Owner = new IntPtr(message.Owner);
                    window.LiveRequested += (item, position, paused) => _ = SendAsync(new PreviewMessage { Kind = "live", Item = item, Position = position, Paused = paused });
                    window.VideoAudioRequested += ()=> _ = SendAsync(new PreviewMessage { Kind="video-audio" });
                    window.SpotifyRequested += () => _ = SendAsync(new PreviewMessage { Kind = "spotify-command" });
                    window.LivePlaybackSyncRequested += (item, position, play) => _ = SendAsync(new PreviewMessage { Kind = "sync", Item = item, Position = position, Paused = !play });
                    window.Closed += async (_, _) =>
                    {
                        await SendAsync(new PreviewMessage { Kind = "closed" });
                        application.Shutdown();
                    };
                    continue;
                }
                if (window == null) continue;
                switch (message.Kind)
                {
                    case "show": window.BringToFront(); break;
                    case "library":
                        if (!window.IsUsingManualQueue && !window.MatchesLinks(message.Items ?? [])) window.Reload(message.Items ?? []);
                        break;
                    case "queue": if (message.Item != null) window.QueueItem(message.Item); break;
                    case "remove": if (message.Item != null) window.RemoveItem(message.Item); break;
                    case "live-state": window.SetLive(message.Text); break;
                    case "spotify-state": window.SetSpotifyState(!message.Paused, message.Available); break;
                    case "pending": window.SetTransitionPending(message.Text ?? ""); break;
                    case "failure": window.ReportTransitionFailure(message.Text ?? ""); break;
                    case "get-state":
                        var state = window.GetPlaybackState(message.Text ?? "");
                        await SendAsync(new PreviewMessage { Kind = "state", RequestId = message.RequestId, Available = state.HasValue, Position = state?.Position ?? 0, Paused = state?.Paused ?? true });
                        break;
                    case "probe-layout":
                        window.MinWidth = 0; window.MinHeight = 0; window.Width = 720; window.Height = 440;
                        window.ShowActivated = false; window.ShowInTaskbar = false; window.Show();
                        break;
                    case "close":
                        await SendAsync(new PreviewMessage { Kind = "closed" });
                        window.Close(); return;
                }
            }
        }
        catch (Exception exception) { AppLog.Write("multiview", "Preview host stopped.", exception); }
        finally
        {
            window?.Close();
            application.Shutdown();
        }
    }
}
