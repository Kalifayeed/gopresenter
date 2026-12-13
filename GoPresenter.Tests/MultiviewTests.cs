using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GoPresenter.Models;
using GoPresenter.Views;
using Xunit;

namespace GoPresenter.Tests;

[Collection("DesktopMedia")]
public class MultiviewTests
{
    [Fact]
    public void SpotifyControlWorksWithAnEmptyVideoLibrary()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var window = new MultiviewWindow([]);
                try
                {
                    var button = (Button)window.FindName("SpotifyLiveButton");
                    Assert.Equal("Open Spotify", button.Content);
                    window.SetSpotifyState(false, true);
                    Assert.Equal("Spotify Lyrics · Go Live", button.Content);
                    window.SetSpotifyState(true, true);
                Assert.Equal("Stop TV lyrics", button.Content);
                    bool requested = false;
                    window.SpotifyRequested += () => requested = true;
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.True(requested);
                }
                finally { window.Close(); }
            }
            catch (Exception exception) { failure = exception; }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "Spotify Multiview check timed out.");
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void LoadingAnotherPreviewAndChangingQueuePreservesExistingPlayers()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            MultiviewWindow? window = null;
            try
            {
                var items = Enumerable.Range(1, 4).Select(index => new MediaItem
                {
                    Id = index.ToString(), FilePath = $"C:/missing-preview-{index}.mp4",
                    DisplayName = $"Preview {index}", MediaType = "video"
                }).ToList();
                window = new MultiviewWindow(items) { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
                ((CheckBox)window.FindName("EconomyMode")).IsChecked = true;
                window.Show();
                var grid = (Grid)window.FindName("TilesGrid");
                var original = grid.Children.OfType<Border>().Take(4).ToList();
                var players = original.Select(border => Descendants(border).OfType<MediaElement>().Single()).ToList();
                foreach (var border in original)
                {
                    Buttons(border).Single(button => button.Content?.ToString() == "▶").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.All(original, retained => Assert.Contains(retained, grid.Children.OfType<Border>()));
                }
                var extra = new MediaItem { Id = "extra", FilePath = "C:/missing-extra.mp4", DisplayName = "Extra", MediaType = "video" };
                window.QueueItem(extra);
                window.Opacity = 0;
                Assert.All(original, retained => Assert.Contains(retained, grid.Children.OfType<Border>()));
                window.RemoveItem(extra);
                Assert.All(original, retained => Assert.Contains(retained, grid.Children.OfType<Border>()));
                Assert.Equal(players, original.Select(border => Descendants(border).OfType<MediaElement>().Single()));
            }
            catch (Exception exception) { failure = exception; }
            finally { window?.Close(); }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Independent preview scenario timed out.");
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        yield return parent;
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
            foreach (var nested in Descendants(child)) yield return nested;
    }

    [Fact]
    public void GoLiveButtonKeepsContrastingColorsWhenDisabledAndLive()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            MultiviewWindow? window = null;
            try
            {
                var item = new MediaItem { Id = "one", FilePath = "C:/does-not-exist.mp4", DisplayName = "First preview", MediaType = "video" };
                window = new MultiviewWindow([item]) { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
                window.Show();
                var button = Buttons(window).Single(value => value.Content?.ToString()?.Contains("Go Live") == true);
                Assert.False(button.IsEnabled);
                Assert.Equal(Color.FromRgb(0xB9, 0x1C, 0x1C), ((SolidColorBrush)button.Background).Color);
                Assert.Equal(Colors.White, ((SolidColorBrush)button.Foreground).Color);
                Assert.NotNull(button.Template.FindName("Surface", button));

                window.SetLive(item.FilePath);
                Assert.Equal(Color.FromRgb(0x15, 0x80, 0x3D), ((SolidColorBrush)button.Background).Color);
                Assert.Equal(Colors.White, ((SolidColorBrush)button.Foreground).Color);

                window.SetLive(null);
                Assert.Equal(Color.FromRgb(0xB9, 0x1C, 0x1C), ((SolidColorBrush)button.Background).Color);
            }
            catch (Exception exception) { failure = exception; }
            finally { window?.Close(); }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Multiview did not finish the color scenario.");
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void UnloadRequeueAndDeleteUpdateTheVisibleTiles()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            MultiviewWindow? window = null;
            try
            {
                var first = new MediaItem { Id = "one", FilePath = "C:/does-not-exist-one.mp4", DisplayName = "First preview", MediaType = "video" };
                var second = new MediaItem { Id = "two", FilePath = "C:/does-not-exist-two.mp4", DisplayName = "Second preview", MediaType = "video" };
                window = new MultiviewWindow([first, second]) { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
                window.Show();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Assert.Contains("First preview", VisibleText(window));
                window.UnloadAll();
                Assert.DoesNotContain("First preview", VisibleText(window));
                window.QueueItem(first);
                window.Opacity = 0;
                Assert.Contains("First preview", VisibleText(window));
                window.QueueItem(second);
                window.Opacity = 0;
                Assert.Contains("Second preview", VisibleText(window));
                window.RemoveItem(first);
                Assert.DoesNotContain("First preview", VisibleText(window));
                Assert.Contains("Second preview", VisibleText(window));
            }
            catch (Exception exception) { failure = exception; }
            finally { window?.Close(); }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Multiview did not finish the unload/queue scenario.");
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static string VisibleText(DependencyObject parent)
    {
        var text = new List<string>();
        if (parent is TextBlock block) text.Add(block.Text);
        foreach (var child in LogicalTreeHelper.GetChildren(parent))
            if (child is DependencyObject dependency) text.Add(VisibleText(dependency));
        return string.Join("\n", text);
    }

    private static IEnumerable<Button> Buttons(DependencyObject parent)
    {
        if (parent is Button button) yield return button;
        foreach (var child in LogicalTreeHelper.GetChildren(parent))
            if (child is DependencyObject dependency)
                foreach (var nested in Buttons(dependency))
                    yield return nested;
    }
}
