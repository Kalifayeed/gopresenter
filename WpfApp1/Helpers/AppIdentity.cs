using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
namespace GoPresenter.Helpers;

internal static class AppIdentity
{
    private static BitmapFrame? _icon;
    public static void Apply(Window window)
    {
        _icon ??= BitmapFrame.Create(new Uri("pack://application:,,,/GoPresenter;component/app_icon.ico"));
        window.Icon = _icon;
    }
    public static void Initialize()
    {
        SetCurrentProcessExplicitAppUserModelID("GoPresenter.Portable");
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender,_) =>
            {
                if (sender is not Window window) return;
                Apply(window);
                ConsoleAppearance.ApplyWindowCaption(window);
            }));
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)] private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
}
