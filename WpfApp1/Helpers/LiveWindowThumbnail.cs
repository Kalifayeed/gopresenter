using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace GoPresenter.Helpers;

/// <summary>Displays a live region of an existing window using the Windows compositor.</summary>
internal sealed class LiveWindowThumbnail : IDisposable
{
    private IntPtr _thumbnail;
    private readonly IntPtr _source;
    private readonly IntPtr _destination;
    private readonly FrameworkElement _region;
    private NativeRect _lastCrop, _lastDestination;
    private bool _visible;
    internal bool IsVisible => _visible;
    internal NativeRect SourceBounds => _lastCrop;
    internal NativeRect DestinationBounds => _lastDestination;

    public LiveWindowThumbnail(Window source, Window destination, FrameworkElement region)
    {
        _source = new WindowInteropHelper(source).Handle;
        _destination = new WindowInteropHelper(destination).EnsureHandle();
        _region = region;
        Marshal.ThrowExceptionForHR(DwmRegisterThumbnail(_destination, _source, out _thumbnail));
    }

    public bool Update(bool fill)
    {
        if (_thumbnail == IntPtr.Zero) return false;
        if (!_region.IsVisible || PresentationSource.FromVisual(_region) == null ||
            _region.RenderSize.Width < 1 || _region.RenderSize.Height < 1)
        {
            Blank();
            return false;
        }
        var origin = new NativePoint();
        if (!ClientToScreen(_source, ref origin) || !GetClientRect(_source, out var client) ||
            !GetClientRect(_destination, out var target))
        {
            Blank();
            return false;
        }
        double width = _region.ActualWidth, height = _region.ActualHeight;
        var first = _region.PointToScreen(new Point());
        var last = _region.PointToScreen(new Point(width, height));
        var crop = new NativeRect(
            Math.Max(client.Left, (int)Math.Ceiling(first.X) - origin.X),
            Math.Max(client.Top, (int)Math.Ceiling(first.Y) - origin.Y),
            Math.Min(client.Right, (int)Math.Floor(last.X) - origin.X),
            Math.Min(client.Bottom, (int)Math.Floor(last.Y) - origin.Y));
        if (crop.Width <= 0 || crop.Height <= 0 || target.Width <= 0 || target.Height <= 0)
        {
            Blank();
            return false;
        }

        var fitted = fill ? target : Fit(crop.Width, crop.Height, target.Width, target.Height);
        if (_visible && crop == _lastCrop && fitted == _lastDestination) return true;
        var parameters = new ThumbnailProperties
        {
            Flags = 0x1F, // Destination, source, opacity, visibility and client-area selection.
            Destination = fitted,
            Source = crop, Opacity = 255, Visible = true, SourceClientAreaOnly = true
        };
        if (DwmUpdateThumbnailProperties(_thumbnail, ref parameters) < 0)
        {
            Blank();
            return false;
        }
        _lastCrop = crop;
        _lastDestination = fitted;
        _visible = true;
        return true;
    }

    private void Blank()
    {
        if (!_visible) return;
        var parameters = new ThumbnailProperties { Flags = 0x08, Visible = false };
        if (DwmUpdateThumbnailProperties(_thumbnail, ref parameters) >= 0)
            _visible = false;
        else
            Dispose(); // Release any old image if the compositor cannot hide it.
    }

    internal static NativeRect Fit(int sourceWidth, int sourceHeight, int width, int height)
    {
        double scale = Math.Min((double)width / sourceWidth, (double)height / sourceHeight);
        int fittedWidth = Math.Clamp((int)Math.Round(sourceWidth * scale), 1, width);
        int fittedHeight = Math.Clamp((int)Math.Round(sourceHeight * scale), 1, height);
        int left = (width - fittedWidth) / 2;
        int top = (height - fittedHeight) / 2;
        return new(left, top, left + fittedWidth, top + fittedHeight);
    }

    public void Dispose()
    {
        if (_thumbnail == IntPtr.Zero) return;
        DwmUnregisterThumbnail(_thumbnail);
        _thumbnail = IntPtr.Zero;
        _visible = false;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct NativeRect(int Left, int Top, int Right, int Bottom)
    {
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ThumbnailProperties
    {
        public uint Flags;
        public NativeRect Destination, Source;
        public byte Opacity;
        [MarshalAs(UnmanagedType.Bool)] public bool Visible;
        [MarshalAs(UnmanagedType.Bool)] public bool SourceClientAreaOnly;
    }

    [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(IntPtr destination, IntPtr source, out IntPtr thumbnail);
    [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(IntPtr thumbnail, ref ThumbnailProperties properties);
    [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(IntPtr thumbnail);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetClientRect(IntPtr window, out NativeRect rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ClientToScreen(IntPtr window, ref NativePoint point);
}
