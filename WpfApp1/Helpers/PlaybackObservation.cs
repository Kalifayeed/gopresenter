namespace GoPresenter.Helpers;

internal static class PlaybackObservation
{
    public static bool IsSeek(double previous, double current, double elapsedSeconds, int previousState, int state)
    {
        if (previousState != state || state is not (1 or 2) ||
            !double.IsFinite(previous) || !double.IsFinite(current) || !double.IsFinite(elapsedSeconds))
            return false;
        if (state == 1 && elapsedSeconds > 3)
            return false;
        double expected = previous + (state == 1 ? Math.Max(0, elapsedSeconds) : 0);
        return Math.Abs(current - expected) > (state == 1 ? 3 : 0.25);
    }
}
