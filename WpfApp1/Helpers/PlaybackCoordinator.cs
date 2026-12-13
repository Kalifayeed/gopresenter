namespace GoPresenter.Helpers;

public sealed record PlaybackCommand(string Source, double PositionSeconds, bool Play);

public sealed class PlaybackCoordinator
{
    public string? ActiveSource { get; private set; }
    public event Action<PlaybackCommand>? CommandRequested;

    public void Activate(string? source) => ActiveSource = source;

    public bool Synchronize(string source, double positionSeconds, bool play)
    {
        if (ActiveSource == null || !string.Equals(source, ActiveSource, StringComparison.Ordinal) ||
            !double.IsFinite(positionSeconds) || positionSeconds < 0) return false;
        CommandRequested?.Invoke(new PlaybackCommand(source, positionSeconds, play));
        return true;
    }
}
