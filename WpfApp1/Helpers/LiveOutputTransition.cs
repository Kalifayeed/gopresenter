using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace GoPresenter.Helpers;

internal static class LiveOutputTransition
{
    public static void PlaceBehind(Window incoming, Window outgoing, Rect bounds)
    {
        DisplayService.PlaceFullScreen(incoming, bounds);
        var handle = new WindowInteropHelper(incoming).EnsureHandle();
        HideSurface(handle);
        incoming.Topmost = true;
        incoming.Show();
        DisplayService.PlaceFullScreen(incoming, bounds);
        if (!SetWindowPos(handle, new WindowInteropHelper(outgoing).Handle, 0, 0, 0, 0, 0x0013))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        Reset(incoming);
    }

    public static void Reset(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle != IntPtr.Zero) SetWindowRgn(handle, IntPtr.Zero, true);
    }

    public static Task RevealAsync(Window outgoing, Window incoming, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        // Incoming playback is ready behind the outgoing player. Reveal the native
        // surface without an intermediate full-screen blend. Some cast receivers
        // report HDMI, so this applies regardless of reported connector type.
        if (!incoming.IsVisible)
            throw new InvalidOperationException("The incoming output is not visible.");
        HideSurface(new WindowInteropHelper(outgoing).Handle);
        OutputDiagnostics.Write("Direct native-surface handoff; animated compositor transition disabled for casting compatibility.");
        return Task.CompletedTask;
    }

    private static void HideSurface(IntPtr handle)
    {
        var region = CreateRectRgn(0, 0, 0, 0);
        if (region == IntPtr.Zero || SetWindowRgn(handle, region, false) == 0)
        {
            if (region != IntPtr.Zero) DeleteObject(region);
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowRgn(IntPtr handle, IntPtr region, bool redraw);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr handle, IntPtr after, int left, int top, int width, int height, uint flags);
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);
}
