using System.Windows;
using System.Windows.Media;
using System.Windows.Interop;
using System.Runtime.InteropServices;

namespace GoPresenter.Helpers;

internal static class ConsoleAppearance
{
    public static readonly int[] ScaleOptions = [75, 85, 100, 110, 125, 150, 200];
    public static int ScalePercent { get; private set; } = 100;
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.RegisterAttached(
        "IsActive", typeof(bool), typeof(ConsoleAppearance), new FrameworkPropertyMetadata(false));
    public static bool GetIsActive(DependencyObject element) => (bool)element.GetValue(IsActiveProperty);
    public static void SetIsActive(DependencyObject element, bool value) => element.SetValue(IsActiveProperty, value);

    public static readonly DependencyProperty ButtonRadiusProperty = DependencyProperty.RegisterAttached(
        "ButtonRadius", typeof(CornerRadius), typeof(ConsoleAppearance), new FrameworkPropertyMetadata(new CornerRadius(6)));
    public static CornerRadius GetButtonRadius(DependencyObject element) => (CornerRadius)element.GetValue(ButtonRadiusProperty);
    public static void SetButtonRadius(DependencyObject element, CornerRadius value) => element.SetValue(ButtonRadiusProperty, value);

    public static ResourceDictionary CreateResources() => new()
    {
        Source = new Uri("/GoPresenter;component/Themes/ConsoleControls.xaml", UriKind.Relative)
    };

    public static void ApplyWindowCaption(Window window)
    {
        if (window is OutputWindow or ConfidenceWindow or IdentifyWindow) return;
        ApplyScale(window);
        if (SystemParameters.HighContrast) return;
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        int navy = 0x783B19;
        int ice = 0xFFF6F1;
        DwmSetWindowAttribute(handle, 35, ref navy, sizeof(int));
        DwmSetWindowAttribute(handle, 36, ref ice, sizeof(int));
    }

    public static void SetScale(int percent)
    {
        ScalePercent = ScaleOptions.Contains(percent) ? percent : 100;
        foreach (Window window in Application.Current.Windows)
            if (window is not (OutputWindow or ConfidenceWindow or IdentifyWindow)) ApplyScale(window);
    }

    private static void ApplyScale(Window window)
    {
        if (window.Content is FrameworkElement content)
            content.LayoutTransform = ScalePercent == 100
                ? Transform.Identity : new ScaleTransform(ScalePercent / 100.0, ScalePercent / 100.0);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
