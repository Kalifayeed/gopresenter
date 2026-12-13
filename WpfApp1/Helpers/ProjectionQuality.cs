using System.Runtime.InteropServices;

namespace GoPresenter.Helpers;

internal static class ProjectionQuality
{
    public static (int Width, int Height) ClientPixels(IntPtr handle)
    {
        return handle != IntPtr.Zero && GetClientRect(handle, out var bounds)
            ? (bounds.Right - bounds.Left, bounds.Bottom - bounds.Top) : (0, 0);
    }

    public static bool MatchesNativeSize(int sourceWidth, int sourceHeight, int targetWidth, int targetHeight) =>
        sourceWidth > 0 && sourceHeight > 0 && targetWidth > 0 && targetHeight > 0 &&
        Math.Abs(sourceWidth - targetWidth) <= 1 && Math.Abs(sourceHeight - targetHeight) <= 1;

    public static string Describe(int sourceWidth, int sourceHeight, int targetWidth, int targetHeight)
    {
        if (targetWidth <= 0 || targetHeight <= 0) return "Projection surface is not available until an audience screen is shown.";
        string output = $"Projection surface: {targetWidth}×{targetHeight} pixels.";
        if (sourceWidth <= 0 || sourceHeight <= 0) return output + " Source resolution not reported.";
        double scale = Math.Min((double)targetWidth / sourceWidth, (double)targetHeight / sourceHeight);
        return $"Source: {sourceWidth}×{sourceHeight} pixels. " + output +
            (scale > 1.01 ? " Source is enlarged; a higher-resolution original is needed for more detail." : " No upscaling is applied.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr handle, out Bounds bounds);
}
