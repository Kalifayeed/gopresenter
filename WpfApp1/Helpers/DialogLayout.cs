using System.Windows;
using System.Windows.Interop;

namespace GoPresenter.Helpers
{
    /// <summary>
    /// Keeps editor dialogs usable on small or highly scaled screens (e.g. a 1366×768 laptop, or 1080p at
    /// 150 %): a dialog is never taller or wider than the work area of the screen it opens on and never
    /// hangs off its edges. Dialogs put their fields in a scrolling area with the action buttons in a fixed
    /// footer, so Save / Add is always reachable without dragging the window.
    /// </summary>
    public static class DialogLayout
    {
        public static void KeepOnScreen(Window dialog)
        {
            dialog.SourceInitialized += (_, _) =>
            {
                var area = WorkArea(dialog);
                dialog.MaxHeight = area.Height;
                dialog.MaxWidth  = area.Width;
            };
            dialog.Loaded += (_, _) => Clamp(dialog);
        }

        private static void Clamp(Window dialog)
        {
            var area = WorkArea(dialog);
            if (dialog.ActualHeight > area.Height) dialog.Height = area.Height;
            if (dialog.ActualWidth  > area.Width)  dialog.Width  = area.Width;

            double width  = Math.Min(dialog.ActualWidth,  area.Width);
            double height = Math.Min(dialog.ActualHeight, area.Height);
            dialog.Left = Math.Max(area.Left, Math.Min(dialog.Left, area.Right  - width));
            dialog.Top  = Math.Max(area.Top,  Math.Min(dialog.Top,  area.Bottom - height));
        }

        /// <summary>Work area (taskbar excluded) of the screen showing the dialog's owner, in WPF units.</summary>
        private static Rect WorkArea(Window dialog)
        {
            var anchor = dialog.Owner ?? dialog;
            var hwnd = new WindowInteropHelper(anchor).Handle;
            if (hwnd == IntPtr.Zero) return SystemParameters.WorkArea;
            return WpfScreenHelper.Screen.FromHandle(hwnd).WpfWorkingArea;
        }
    }
}
