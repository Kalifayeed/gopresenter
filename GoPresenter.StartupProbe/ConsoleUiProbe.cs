using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GoPresenter;
using GoPresenter.Data;
using GoPresenter.Helpers;
using GoPresenter.Models;
using GoPresenter.Repositories;
using GoPresenter.Views;

internal static class ConsoleUiProbe
{
    public static int Run(string path, bool interactive)
    {
        Directory.CreateDirectory(path);
        DatabaseService.InitializeForUiProbe(Path.Combine(path, "database"));
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/GoPresenter;component/Themes/LibraryResources.xaml", UriKind.Relative) });
        AppIdentity.Initialize();
        if (SongRepository.GetAll().Count == 0)
        {
            SongRepository.Insert(new Song { Title = "Morning Light", Artist = "Sample library", Lyrics = "Morning light fills the room\nA new day begins" });
            SongRepository.Insert(new Song { Title = "All Things New", Artist = "Sample library", Lyrics = "All things new\nWith hope for tomorrow" });
        }
        var window = new MainWindow(new OutputWindow(), null, true) { Width = 1210, Height = 680 };
        app.MainWindow = window;
        int result = 0;
        window.ContentRendered += async (_, _) =>
        {
            try
            {
                if (!interactive)
                {
                    foreach (var section in new[] { "Songs", "Scripture", "Announcements", "Media", "Presentations", "Themes" })
                    {
                        window.NavigateToSection(section);
                        window.UpdateLayout();
                        Console.WriteLine($"Opened {section}");
                    }
                    window.NavigateToSection("Songs");
                    await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    SaveVisual((FrameworkElement)window.Content, Path.Combine(path, "Classic-operator-console.png"));
                    foreach (var workArea in new[] { (1366,768), (1920,1080), (2560,1440), (3840,2160) })
                    foreach (int scale in new[] { 100, 125, 150, 200 })
                    {
                        // Simulate the available logical viewport at the given display scaling.
                        await CheckLayout(window, workArea, scale);
                        Console.WriteLine($"Layout {workArea.Item1}x{workArea.Item2} at {scale}%");
                    }
                    using var music = new MusicSession();
                    music.SetPlaylist(["Morning instrumental.wav", "Evening worship.flac", "Piano interlude.mp3"]);
                    var timer = Stopwatch.StartNew();
                    var deck = new MusicDeckWindow(music, () => null, () => { }, read: _ => null, save: (_, _) => { })
                    {
                        Owner = window, Width = 1210, Height = 765, ShowActivated = false,
                        SpotifyProfileForProbe = Path.Combine(path, "spotify-profile")
                    };
                    var ready = new TaskCompletionSource();
                    deck.ContentRendered += (_, _) => ready.TrySetResult();
                    deck.Show();
                    try
                    {
                        await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
                        Console.WriteLine($"Music deck first frame {timer.ElapsedMilliseconds} ms");
                        SaveVisual((FrameworkElement)deck.Content, Path.Combine(path, "Classic-music-deck.png"), deck.Background);
                        var tabs = ((Grid)deck.Content).Children.OfType<TabControl>().Single();
                        var spotify = tabs.Items.OfType<TabItem>().Single(tab => Equals(tab.Header, "Spotify"));
                        if (spotify.Content != null) throw new InvalidOperationException("Spotify initialized before opening its tab.");
                        tabs.SelectedItem = spotify;
                        await deck.Dispatcher.InvokeAsync(deck.UpdateLayout, DispatcherPriority.ApplicationIdle);
                        if (spotify.Content is not SpotifyWebView view ||
                            view.FindName("Player") is not Microsoft.Web.WebView2.Wpf.WebView2 ||
                            view.FindName("OpenInBrowser") is not Button { IsVisible: true } ||
                            view.FindName("UseOutput") is not Button { IsVisible: true } ||
                            view.FindName("ClientId") != null)
                            throw new InvalidOperationException("The Spotify tab did not display its embedded player and fallback controls.");
                        Console.WriteLine("Spotify Web Player initialized on demand with browser and audio controls.");
                    }
                    finally { deck.Close(); }
                }
            }
            catch (Exception exception) { Console.Error.WriteLine(exception); result = 1; }
            finally { if (!interactive) window.Close(); }
        };
        window.Show();
        app.Run();
        DatabaseService.Shutdown();
        return result;
    }

    private static async Task CheckLayout(MainWindow window, (int Width, int Height) viewport, int scale)
    {
        double factor = scale / 100.0;
        window.Width = viewport.Width / factor;
        window.Height = viewport.Height / factor;
        await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
        var content = (FrameworkElement)window.Content;
        var size = content.RenderSize;
        foreach (var name in new[] { "BtnBlackout", "GlobalPreviewContainer", "GlobalLiveContainer" })
        {
            var element = (FrameworkElement?)content.FindName(name);
            if (element == null || element.ActualWidth <= 0 || element.ActualHeight <= 0)
                throw new InvalidOperationException($"{name} has no usable area at {viewport} and {scale}%.");
            var bounds = element.TransformToAncestor(content).TransformBounds(new Rect(element.RenderSize));
            if (bounds.Right > size.Width + 1 || bounds.Bottom > size.Height + 1)
                throw new InvalidOperationException($"{name} exceeds {viewport} at {scale}%.");
        }
    }

    private static void SaveVisual(FrameworkElement content, string target, Brush? background = null)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        if (background != null)
        {
            var canvas = new DrawingVisual();
            using (var drawing = canvas.RenderOpen()) drawing.DrawRectangle(background, null, new Rect(content.RenderSize));
            bitmap.Render(canvas);
        }
        bitmap.Render(content);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(target);
        png.Save(file);
    }
}
