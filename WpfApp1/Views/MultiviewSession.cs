using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows.Threading;
using GoPresenter.Helpers;
using GoPresenter.Models;

namespace GoPresenter.Views;

internal sealed class MultiviewSession
{
    private sealed record PendingCommand(PreviewMessage Message, TaskCompletionSource Completion);
    private readonly Dispatcher _operatorDispatcher;
    private readonly TaskCompletionSource _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<PreviewMessage>> _requests = new();
    private readonly SemaphoreSlim _writeGate = new(1);
    private readonly Channel<PendingCommand> _commands = Channel.CreateUnbounded<PendingCommand>(new UnboundedChannelOptions { SingleReader = true });
    private readonly NamedPipeServerStream _pipe;
    private StreamWriter? _writer;
    private long _requestId;
    private int _closing;
    private int _closed;

    public event Action<MediaItem, double, bool>? LiveRequested;
    public event Action<MediaItem, double, bool>? LivePlaybackSyncRequested;
    public event Action? Closed;
    public event Action? VideoAudioRequested;
    public event Action? SpotifyRequested;
    public event Action<Exception>? Failed;

    public MultiviewSession(IReadOnlyList<MediaItem> links, Dispatcher operatorDispatcher, IntPtr owner = default, string? executable = null)
    {
        _operatorDispatcher = operatorDispatcher;
        string pipeName = "GoPresenter-previews-" + Guid.NewGuid().ToString("N");
        _pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        _ = ConnectAsync(links.ToList(), owner);
        _ = DrainCommandsAsync();
        try
        {
            var start = new ProcessStartInfo(executable ?? Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            start.ArgumentList.Add("--preview-host");
            start.ArgumentList.Add(pipeName);
            var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start previews.");
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) => { process.Dispose(); _pipe.Dispose(); SignalClosed(); };
        }
        catch (Exception exception)
        {
            _connected.TrySetException(exception);
            _pipe.Dispose();
            OnOperator(() => Failed?.Invoke(exception));
            SignalClosed();
        }
    }

    private async Task ConnectAsync(List<MediaItem> links, IntPtr owner)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            await _pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
            _writer = new StreamWriter(_pipe, leaveOpen: true) { AutoFlush = true };
            await WriteAsync(new PreviewMessage { Kind = "init", Items = links, Owner = owner.ToInt64() }).ConfigureAwait(false);
            _connected.TrySetResult();
            using var reader = new StreamReader(_pipe, leaveOpen: true);
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                var message = JsonSerializer.Deserialize<PreviewMessage>(line, PreviewProtocol.Options);
                if (message == null) continue;
                if (message.Kind == "state" && _requests.TryRemove(message.RequestId, out var request))
                    request.TrySetResult(message);
                else if (message.Kind == "live" && message.Item != null)
                    OnOperator(() => LiveRequested?.Invoke(message.Item, message.Position, message.Paused));
                else if (message.Kind == "sync" && message.Item != null)
                    OnOperator(() => LivePlaybackSyncRequested?.Invoke(message.Item, message.Position, !message.Paused));
                else if(message.Kind=="video-audio") OnOperator(()=>VideoAudioRequested?.Invoke());
                else if (message.Kind == "spotify-command") OnOperator(() => SpotifyRequested?.Invoke());
                else if (message.Kind == "error")
                    OnOperator(() => Failed?.Invoke(new InvalidOperationException(message.Text)));
                else if (message.Kind == "closed")
                    SignalClosed();
            }
        }
        catch (Exception exception)
        {
            _connected.TrySetException(exception);
            if (Volatile.Read(ref _closing) == 0 && Volatile.Read(ref _closed) == 0)
            {
                AppLog.Write("multiview", "Preview process connection failed.", exception);
                OnOperator(() => Failed?.Invoke(exception));
            }
        }
        finally
        {
            foreach (var request in _requests.Values) request.TrySetCanceled();
            _requests.Clear();
            _commands.Writer.TryComplete();
            _pipe.Dispose();
            SignalClosed();
        }
    }

    private void OnOperator(Action action)
    {
        if (!_operatorDispatcher.HasShutdownStarted)
            _operatorDispatcher.BeginInvoke(action, DispatcherPriority.Input);
    }

    private void SignalClosed()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0) OnOperator(() => Closed?.Invoke());
    }

    private async Task WriteAsync(PreviewMessage message)
    {
        await _writeGate.WaitAsync().ConfigureAwait(false);
        try { await _writer!.WriteLineAsync(JsonSerializer.Serialize(message, PreviewProtocol.Options)).ConfigureAwait(false); }
        finally { _writeGate.Release(); }
    }

    private Task SendAsync(PreviewMessage message)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_commands.Writer.TryWrite(new PendingCommand(message, completion)))
            completion.TrySetException(new IOException("Preview helper is closed."));
        return completion.Task;
    }

    private async Task DrainCommandsAsync()
    {
        try
        {
            await _connected.Task.ConfigureAwait(false);
            await foreach (var command in _commands.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                try
                {
                    await WriteAsync(command.Message).ConfigureAwait(false);
                    command.Completion.TrySetResult();
                }
                catch (Exception exception) { command.Completion.TrySetException(exception); throw; }
            }
        }
        catch (Exception exception)
        {
            while (_commands.Reader.TryRead(out var pending)) pending.Completion.TrySetException(exception);
        }
    }

    private async void Post(PreviewMessage message)
    {
        try { await SendAsync(message).ConfigureAwait(false); }
        catch (Exception exception)
        {
            if (Volatile.Read(ref _closing) == 0) AppLog.Write("multiview", "Preview command failed.", exception);
        }
    }

    public void BringToFront() => Post(new PreviewMessage { Kind = "show" });
    public void RefreshLibrary(IReadOnlyList<MediaItem> links) => Post(new PreviewMessage { Kind = "library", Items = links.ToList() });
    public void QueueItem(MediaItem item) => Post(new PreviewMessage { Kind = "queue", Item = item });
    public void RemoveItem(MediaItem item) => Post(new PreviewMessage { Kind = "remove", Item = item });
    public void SetLive(string? path) => Post(new PreviewMessage { Kind = "live-state", Text = path });
    public void SetSpotifyState(bool live, bool ready) =>
        Post(new PreviewMessage { Kind = "spotify-state", Available = ready, Paused = !live });
    public void SetTransitionPending(string label) => Post(new PreviewMessage { Kind = "pending", Text = label });
    public void ReportTransitionFailure(string message) => Post(new PreviewMessage { Kind = "failure", Text = message });
    public void Close()
    {
        if (Interlocked.Exchange(ref _closing, 1) == 0) Post(new PreviewMessage { Kind = "close" });
    }

    public async Task<(double Position, bool Paused)?> GetPlaybackStateAsync(string path, CancellationToken cancellation)
    {
        long id = Interlocked.Increment(ref _requestId);
        var request = new TaskCompletionSource<PreviewMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _requests[id] = request;
        try
        {
            await SendAsync(new PreviewMessage { Kind = "get-state", Text = path, RequestId = id }).WaitAsync(cancellation);
            var result = await request.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellation);
            return result.Available ? (result.Position, result.Paused) : null;
        }
        finally { _requests.TryRemove(id, out _); }
    }

    internal Task ConfigureProbeAsync() => SendAsync(new PreviewMessage { Kind = "probe-layout" });
}
