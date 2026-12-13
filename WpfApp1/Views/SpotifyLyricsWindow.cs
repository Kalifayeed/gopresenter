using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Input;
using GoPresenter.Helpers;

namespace GoPresenter.Views;

internal sealed class SpotifyLyricsWindow : Window
{
    private LiveWindowThumbnail? _thumbnail;
    private bool _fill;
    internal bool IsMirroring => _thumbnail?.IsVisible == true;
    internal LiveWindowThumbnail? Mirror => _thumbnail;
    internal bool IsClosed { get; private set; }

    public SpotifyLyricsWindow()
    {
        Title = "Spotify Lyrics";
        ShowInTaskbar = false;
        ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -10000;
        Top = -10000;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Black;
        Cursor = Cursors.None;
        ForceCursor = true;
    }

    public void Attach(Window source, FrameworkElement player) =>
        _thumbnail = new LiveWindowThumbnail(source, this, player);

    public bool Present(Rect bounds)
    {
        if (!IsVisible)
        {
            Topmost = true;
            DisplayService.PlaceFullScreen(this, bounds);
            Show();
        }
        DisplayService.PlaceFullScreen(this, bounds);
        RefreshRegion();
        return DisplayService.IsAt(this, bounds) && IsMirroring;
    }

    public void SetFill(bool fill)
    {
        if (_fill == fill) return;
        _fill = fill;
        RefreshRegion();
    }

    public void RefreshRegion()
    {
        if (IsVisible) _thumbnail?.Update(_fill);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle)?.AddHook(KeepOperatorFocus);
    }

    private static IntPtr KeepOperatorFocus(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_MOUSEACTIVATE = 0x0021;
        const int MA_NOACTIVATEANDEAT = 4;
        if (message != WM_MOUSEACTIVATE) return IntPtr.Zero;
        handled = true;
        return new IntPtr(MA_NOACTIVATEANDEAT);
    }

    protected override void OnClosed(EventArgs e)
    {
        IsClosed = true;
        _thumbnail?.Dispose();
        base.OnClosed(e);
    }
}
