using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GoPresenter.Views;

internal sealed class StartupWindow : Window
{
    public StartupWindow()
    {
        Title = "GoPresenter — Starting";
        Width = 420;
        Height = 170;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(BackgroundProperty, "Console.Header");
        var panel = new StackPanel { Margin = new Thickness(28, 20, 28, 20) };
        panel.Children.Add(new TextBlock
        {
            Text = "GoPresenter", FontSize = 26, FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Opening your library…", FontSize = 14,
            Foreground = Brushes.LightGray, Margin = new Thickness(0, 8, 0, 12)
        });
        panel.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 4 });
        Content = panel;
    }
}
