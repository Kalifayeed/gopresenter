using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace GoPresenter.Helpers
{
    /// <summary>A connected display, in physical pixels.</summary>
    /// <param name="Number">1-based number shown to the user and on the Identify overlay.</param>
    /// <param name="DeviceName">GDI name such as \\.\DISPLAY2 — can change when cables are re-plugged.</param>
    /// <param name="DevicePath">Stable per monitor + port; empty when Windows does not report it.</param>
    public sealed record DisplayInfo(
        int Number, string DeviceName, string DevicePath, string FriendlyName,
        bool IsPrimary, Rect PixelBounds, Rect PixelWorkArea, uint OutputTechnology = uint.MaxValue, double RefreshRate = 0)
    {
        public bool IsWireless => OutputTechnology == 15;
        public string Connection => OutputTechnology switch
        {
            15 => "Wireless (Miracast)", 5 => "HDMI", 4 => "DVI", 10 or 11 or 18 => "DisplayPort",
            0x80000000 => "Built-in", _ => "Display connection"
        };
        public string Label =>
            $"Screen {Number} — {FriendlyName} ({PixelBounds.Width:0}×{PixelBounds.Height:0}){(IsPrimary ? " · Main display" : "")}";
    }

    /// <summary>
    /// Enumerates displays and places windows on them in physical pixels.
    /// The app is Per-Monitor-V2 DPI aware, so WPF Left/Top/Width/Height are interpreted with the DPI of
    /// whichever monitor a window currently sits on; with mixed scaling (e.g. laptop at 150 %, projector at
    /// 100 %) that puts windows in the wrong place. Win32 placement in pixels avoids the problem.
    /// </summary>
    public static class DisplayService
    {
        // ── Enumeration ───────────────────────────────────────────────────────

        public static List<DisplayInfo> GetDisplays()
        {
            var monitors = new List<(string device, bool primary, Rect bounds, Rect work)>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr _, ref RECT _, IntPtr _) =>
            {
                var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                if (GetMonitorInfo(hMonitor, ref info))
                    monitors.Add((info.szDevice, (info.dwFlags & MONITORINFOF_PRIMARY) != 0,
                                  info.rcMonitor.ToRect(), info.rcWork.ToRect()));
                return true;
            }, IntPtr.Zero);

            var names = GetMonitorNames();
            return monitors.Select((m, i) =>
            {
                names.TryGetValue(m.device, out var n);
                return new DisplayInfo(i + 1, m.device, n.path ?? "",
                    string.IsNullOrWhiteSpace(n.friendly) ? "Display" : n.friendly,
                    m.primary, m.bounds, m.work, n.technology, n.refresh);
            }).ToList();
        }

        /// <summary>
        /// Finds a saved display. A saved device path is authoritative: if that monitor is gone we must not
        /// fall back to whatever now carries the old \\.\DISPLAYn name (it may be a different screen).
        /// </summary>
        public static DisplayInfo? Find(IReadOnlyList<DisplayInfo> displays, string? deviceName, string? devicePath)
        {
            if (!string.IsNullOrEmpty(devicePath))
                return displays.FirstOrDefault(d => string.Equals(d.DevicePath, devicePath, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(deviceName))
                return displays.FirstOrDefault(d => d.DeviceName == deviceName);
            return null;
        }

        // ── Placement ─────────────────────────────────────────────────────────

        /// <summary>Makes <paramref name="window"/> cover <paramref name="pixelBounds"/> exactly, without activating it.</summary>
        public static void PlaceFullScreen(Window window, Rect pixelBounds)
        {
            var hwnd = new WindowInteropHelper(window).EnsureHandle();
            // The first move may cross into a monitor with another DPI, and Windows then resizes the window
            // by the DPI ratio; the second call restores the exact size. Skipped when already in place.
            for (int i = 0; i < 2 && !IsAt(hwnd, pixelBounds); i++)
                SetWindowPos(hwnd, IntPtr.Zero,
                    (int)pixelBounds.X, (int)pixelBounds.Y, (int)pixelBounds.Width, (int)pixelBounds.Height,
                    SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        }

        public static bool IsAt(Window window, Rect pixelBounds)
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            return hwnd != IntPtr.Zero && IsAt(hwnd, pixelBounds);
        }

        internal static Rect GetWindowBounds(Window window)
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            return hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var bounds) ? bounds.ToRect() : Rect.Empty;
        }

        /// <summary>
        /// Moves a normal (framed) window onto <paramref name="display"/>, centred in its work area.
        /// Does nothing when the window is already on that display, so the operator's own placement is kept.
        /// </summary>
        public static void MoveToDisplay(Window window, DisplayInfo display, bool force = false)
        {
            var hwnd = new WindowInteropHelper(window).EnsureHandle();
            if (!GetWindowRect(hwnd, out var current)) return;
            var center = new Point((current.Left + current.Right) / 2.0, (current.Top + current.Bottom) / 2.0);
            if (!force && display.PixelBounds.Contains(center)) return;

            bool wasMaximized = window.WindowState == WindowState.Maximized;
            if (wasMaximized) window.WindowState = WindowState.Normal;

            var work = display.PixelWorkArea;
            // Step onto the target first so a DPI change resizes the window before it is centred.
            SetWindowPos(hwnd, IntPtr.Zero, (int)work.X, (int)work.Y, 0, 0,
                SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
            if (GetWindowRect(hwnd, out var moved))
            {
                int width  = Math.Min(moved.Right - moved.Left, (int)work.Width);
                int height = Math.Min(moved.Bottom - moved.Top, (int)work.Height);
                SetWindowPos(hwnd, IntPtr.Zero,
                    (int)(work.X + (work.Width - width) / 2), (int)(work.Y + (work.Height - height) / 2),
                    width, height, SWP_NOZORDER | SWP_NOACTIVATE);
            }

            if (wasMaximized) window.WindowState = WindowState.Maximized;
        }

        private static bool IsAt(IntPtr hwnd, Rect b) =>
            GetWindowRect(hwnd, out var r) &&
            r.Left == (int)b.X && r.Top == (int)b.Y &&
            r.Right - r.Left == (int)b.Width && r.Bottom - r.Top == (int)b.Height;

        // ── Monitor names (DisplayConfig API) ─────────────────────────────────

        /// <summary>Maps \\.\DISPLAYn → (monitor friendly name, stable device path).</summary>
        private static Dictionary<string, (string? friendly, string? path, uint technology, double refresh)> GetMonitorNames()
        {
            var result = new Dictionary<string, (string?, string?, uint, double)>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint pathCount, out uint modeCount) != 0)
                    return result;
                var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
                var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
                if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0)
                    return result;

                for (int i = 0; i < pathCount; i++)
                {
                    var source = new DISPLAYCONFIG_SOURCE_DEVICE_NAME();
                    source.header.type      = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
                    source.header.size      = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>();
                    source.header.adapterId = paths[i].sourceInfo.adapterId;
                    source.header.id        = paths[i].sourceInfo.id;
                    if (DisplayConfigGetDeviceInfo(ref source) != 0) continue;

                    var target = new DISPLAYCONFIG_TARGET_DEVICE_NAME();
                    target.header.type      = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME;
                    target.header.size      = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>();
                    target.header.adapterId = paths[i].targetInfo.adapterId;
                    target.header.id        = paths[i].targetInfo.id;
                    if (DisplayConfigGetDeviceInfo(ref target) != 0) continue;

                    // Laptop panels usually report no name.
                    var friendly = target.monitorFriendlyDeviceName;
                    if (string.IsNullOrWhiteSpace(friendly) && IsBuiltIn(target.outputTechnology))
                        friendly = "Built-in display";

                    // Cloned outputs share a source; keep the first monitor's identity.
                    var rate = paths[i].targetInfo.refreshRateDenominator;
                    double refresh = rate == 0 ? 0 : (double)paths[i].targetInfo.refreshRateNumerator / rate;
                    result.TryAdd(source.viewGdiDeviceName, (friendly, target.monitorDevicePath, target.outputTechnology, refresh));
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Display] Could not read monitor names: {ex.Message}");
            }
            return result;
        }

        // DISPLAYCONFIG_OUTPUT_TECHNOLOGY: INTERNAL, DISPLAYPORT_EMBEDDED, UDI_EMBEDDED
        private static bool IsBuiltIn(uint outputTechnology) =>
            outputTechnology is 0x80000000 or 11 or 13;

        // ── Win32 ─────────────────────────────────────────────────────────────

        private const uint SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_NOOWNERZORDER = 0x0200;
        private const uint MONITORINFOF_PRIMARY = 1;
        private const uint QDC_ONLY_ACTIVE_PATHS = 2;
        private const uint DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME = 1;
        private const uint DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
            public Rect ToRect() => new(Left, Top, Right - Left, Bottom - Top);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID { public uint LowPart; public int HighPart; }

        [StructLayout(LayoutKind.Sequential)]
        private struct DISPLAYCONFIG_PATH_SOURCE_INFO
        {
            public LUID adapterId;
            public uint id, modeInfoIdx, statusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DISPLAYCONFIG_PATH_TARGET_INFO
        {
            public LUID adapterId;
            public uint id, modeInfoIdx, outputTechnology, rotation, scaling;
            public uint refreshRateNumerator, refreshRateDenominator;
            public uint scanLineOrdering;
            public int targetAvailable;
            public uint statusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DISPLAYCONFIG_PATH_INFO
        {
            public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
            public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
            public uint flags;
        }

        // Only its size matters here: 4 + 4 + 8 (LUID) + 48-byte union.
        [StructLayout(LayoutKind.Explicit, Size = 64)]
        private struct DISPLAYCONFIG_MODE_INFO { [FieldOffset(0)] public uint infoType; }

        [StructLayout(LayoutKind.Sequential)]
        private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
        {
            public uint type, size;
            public LUID adapterId;
            public uint id;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
        {
            public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
        {
            public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
            public uint flags, outputTechnology;
            public ushort edidManufactureId, edidProductCodeId;
            public uint connectorInstance;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]  public string monitorFriendlyDeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string monitorDevicePath;
        }

        private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data);

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX info);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll")]
        private static extern int GetDisplayConfigBufferSizes(uint flags, out uint pathCount, out uint modeCount);

        [DllImport("user32.dll")]
        private static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] DISPLAYCONFIG_PATH_INFO[] paths,
            ref uint modeCount, [Out] DISPLAYCONFIG_MODE_INFO[] modes, IntPtr topologyId);

        [DllImport("user32.dll")]
        private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME request);

        [DllImport("user32.dll")]
        private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME request);
    }
}
