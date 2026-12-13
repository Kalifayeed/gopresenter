using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using GoPresenter.Helpers;
using GoPresenter.Views;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal static class SpotifyBrowserProbe
{
    private const string ScrollProbeUrl = "https://open.spotify.com/gopresenter-scroll-probe";
    private const string ScrollProbePage = """
        <!doctype html><meta charset="utf-8"><title>Spotify scroll test</title>
        <style>
          html { scrollbar-width: none; }
          body { margin: 0; font: bold 32px sans-serif; color: white; background: #9f2145; }
          nav, footer { height: 28px; font-size: 16px; }
          nav:hover, footer:hover { background: #a122ff; }
          #main-view { position: absolute; inset: 28px 0; background: #9f2145; z-index: -1; }
          .expanded-player { height: calc(100vh - 56px); }
          [style*="--lyrics-color-background"] { height: 100%; overflow-y: auto; }
          section { height: 100%; display: grid; place-items: center; background: #192f45; }
          section:hover { background: #ffc400; }
          section:nth-child(2) { background: #20604e; }
          section:nth-child(3) { background: #67454e; }
        </style>
        <nav>Operator search</nav>
        <main id="main-view" aria-hidden="true"></main>
        <div class="expanded-player"><div style="--lyrics-color-background: #192f45">
          <section data-testid="lyrics-line-variant">Line one</section><section data-testid="lyrics-line-variant">Line two</section>
          <section data-testid="lyrics-line-variant">Line three</section>
        </div></div>
        <footer>Operator playback controls</footer>
        <script>
          let line = 0;
          setInterval(() => {
            if (!document.querySelector('[data-testid^="lyrics-line"]')) return;
            line = (line + 1) % 3;
            document.querySelectorAll('section')[line].scrollIntoView({behavior: 'smooth'});
          }, 2200);
        </script>
        """;

    public static int Run(string profile, bool visible = false, bool checkWebsite = true)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(ConsoleAppearance.CreateResources());
        using var browser = new WebView2();
        var window = new Window { Content = browser, Width = 640, Height = 480, ShowActivated = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
        window.Loaded += async (_, _) =>
        {
            int exit = 1;
            try
            {
                var environment = await CoreWebView2Environment.CreateAsync(null, Path.GetFullPath(profile));
                await browser.EnsureCoreWebView2Async(environment);
                var web = browser.CoreWebView2;
                if (checkWebsite)
                {
                    var support = await SpotifyWebPlayer.CheckMediaAsync(web);
                    Console.WriteLine($"Protected audio support: Widevine={support.Widevine}, PlayReady={support.PlayReady}");
                }
                using var music = new MusicSession();
                var work = DisplayService.GetDisplays().First(d => d.IsPrimary).PixelWorkArea;
                var deck = new MusicDeckWindow(music, () => null, () => { }, read: _ => null, save: (_, _) => { })
                {
                    SpotifyProfileForProbe = Path.Combine(profile, "tab"),
                    ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -10000, Top = -10000, Width = 760, Height = 520,
                    Title = "GoPresenter Spotify projection test deck"
                };
                deck.Show();
                if (visible)
                {
                    deck.ShowInTaskbar = true;
                    DisplayService.PlaceFullScreen(deck, new Rect(work.X, work.Y + 45, 760, 560));
                }
                try
                {
                    deck.OpenSpotifyTab();
                    var tabs = ((Grid)deck.Content).Children.OfType<TabControl>().Single();
                    var tab = (TabItem)tabs.SelectedItem;
                    var panel = (SpotifyWebView)tab.Content;
                    var player = (WebView2)panel.FindName("Player");
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                    if (!checkWebsite) player.CoreWebView2InitializationCompleted += (_, args) =>
                    {
                        if (args.IsSuccess)
                            ServeProbePage(player.CoreWebView2, SpotifyWebPlayer.Home);
                    };
                    while (!player.IsVisible || player.CoreWebView2 is not { } core ||
                           !core.DocumentTitle.Contains("Spotify", StringComparison.OrdinalIgnoreCase))
                        await Task.Delay(100, timeout.Token);
                    web = player.CoreWebView2;
                    if (checkWebsite)
                    {
                        if (!SpotifyWebPlayer.IsSpotifyPage(new Uri(web.Source)))
                            throw new InvalidOperationException("The embedded tab left Spotify.");
                        Console.WriteLine("Embedded Spotify page loaded: " + web.DocumentTitle);
                        string security = await web.ExecuteScriptAsync("({secure: isSecureContext, hasEme: typeof navigator.requestMediaKeySystemAccess === 'function'})");
                        Console.WriteLine("Official page browser: " + security);
                        ServeProbePage(web, ScrollProbeUrl);
                        web.Navigate(ScrollProbeUrl);
                        while (web.DocumentTitle != "Spotify scroll test") await Task.Delay(100, timeout.Token);
                    }
                    var source = web.Source;
                    var originalBounds = DisplayService.GetWindowBounds(deck);
                    var target = visible ? new Rect(work.X + 765, work.Y + 45, 650, 490) : new Rect(-8500, -10000, 1024, 720);
                    if (!deck.ShowSpotifyOnTv(target))
                        throw new InvalidOperationException("Spotify's separate output window did not open.");
                    var lyrics = app.Windows.OfType<SpotifyLyricsWindow>().Single();
                    if (visible) lyrics.ShowInTaskbar = true;
                    await deck.Dispatcher.InvokeAsync(deck.UpdateLayout, DispatcherPriority.ApplicationIdle);
                    if (!ReferenceEquals(player.CoreWebView2, web) || web.Source != source || !player.IsVisible ||
                        !deck.SpotifyOnTv || deck.WindowStyle != WindowStyle.SingleBorderWindow ||
                        !DisplayService.IsAt(deck, originalBounds) || !DisplayService.IsAt(lyrics, target))
                        throw new InvalidOperationException("Go Live displaced the operator window or replaced its player.");

                    var mirror = lyrics.Mirror ?? throw new InvalidOperationException("The TV has no live mirror.");
                    var originalCrop = mirror.SourceBounds;
                    var fullScreen = new LiveWindowThumbnail.NativeRect(0, 0, (int)target.Width, (int)target.Height);
                    var fit = LiveWindowThumbnail.Fit(originalCrop.Width, originalCrop.Height, (int)target.Width, (int)target.Height);
                    var fill = (CheckBox)panel.FindName("FillTv");
                    if (!mirror.IsVisible || fill.IsChecked != false || mirror.DestinationBounds != fit)
                        throw new InvalidOperationException("The default TV view did not preserve the source aspect ratio.");

                    for (int i = 0; i < 4; i++)
                    {
                        await web.ExecuteScriptAsync("""
                            (() => {
                                const page = document.querySelector('.expanded-player');
                                page.style.width = page.style.width ? '' : '38%';
                                page.hidden = !page.hidden;
                                document.querySelector('nav').classList.toggle('hovered');
                            })()
                            """);
                        await Task.Delay(60);
                        lyrics.RefreshRegion();
                        if (!mirror.IsVisible || mirror.SourceBounds != originalCrop || mirror.DestinationBounds != fit)
                            throw new InvalidOperationException("Changes to Spotify's page resized or blanked the TV mirror.");
                    }

                    fill.IsChecked = true;
                    if (mirror.DestinationBounds != fullScreen)
                        throw new InvalidOperationException("The stretch option did not cover the full output.");
                    fill.IsChecked = false;
                    if (mirror.DestinationBounds != fit)
                        throw new InvalidOperationException("The TV did not return to the original proportions.");
                    Console.WriteLine("The default mirror preserved the source proportions while Spotify changed its layout.");

                    if (visible)
                    {
                        Console.WriteLine($"Test deck HWND {new WindowInteropHelper(deck).Handle}, output HWND {new WindowInteropHelper(lyrics).Handle}");
                        await Task.Delay(TimeSpan.FromSeconds(45));
                    }
                    var newTarget = visible ? new Rect(work.X + 780, work.Y + 70, 610, 450) : new Rect(-7400, -10000, 960, 650);
                    if (!deck.ShowSpotifyOnTv(newTarget) || !DisplayService.IsAt(lyrics, newTarget) || !mirror.IsVisible)
                        throw new InvalidOperationException("Spotify did not follow an updated output assignment.");
                    deck.ReturnSpotifyToDeck();
                    if (!ReferenceEquals(player.CoreWebView2, web) || web.Source != source || !player.IsVisible ||
                        deck.SpotifyOnTv || lyrics.IsVisible || mirror.IsVisible || !DisplayService.IsAt(deck, originalBounds))
                        throw new InvalidOperationException("Stopping the TV output disturbed the operator deck.");
                    Console.WriteLine("Spotify output followed updated bounds and closed without replacing the browser control or changing its URL.");
                    exit = 0;
                }
                finally { deck.Close(); }
            }
            catch (Exception exception) { Console.Error.WriteLine(exception); }
            finally { window.Close(); app.Shutdown(exit); }
        };
        return app.Run(window);
    }

    private static void ServeProbePage(CoreWebView2 web, string url)
    {
        web.AddWebResourceRequestedFilter(url, CoreWebView2WebResourceContext.Document);
        web.WebResourceRequested += (_, e) =>
        {
            if (e.Request.Uri == url)
                e.Response = web.Environment.CreateWebResourceResponse(
                    new MemoryStream(Encoding.UTF8.GetBytes(ScrollProbePage)), 200, "OK",
                    "Content-Type: text/html\r\nCache-Control: no-store");
        };
    }
}

