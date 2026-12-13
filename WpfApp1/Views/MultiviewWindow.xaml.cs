using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GoPresenter.Helpers;
using GoPresenter.Models;
using Microsoft.Web.WebView2.Wpf;

namespace GoPresenter.Views
{
    /// <summary>
    /// Plays video links muted in a fixed 3x2 grid — six at a time — and lets the operator
    /// choose which tile is sent to the audience output. Paging moves through the rest of the
    /// link library six links at a time. The live tile is the master clock: its play/pause and
    /// seek controls are mirrored to the audience screen so both stay at the same point.
    /// </summary>
    public partial class MultiviewWindow : Window
    {
        private const int PageSize = 6;
        private static readonly TimeSpan CommandGuard = TimeSpan.FromMilliseconds(1200);
        private static readonly TimeSpan HighlightDuration = TimeSpan.FromSeconds(5);

        private sealed class Tile
        {
            public MediaItem Item = null!;
            public Border Border = null!;
            public WebView2? WebView;
            public MediaElement? LocalView;
            public TextBlock Status = null!;
            public TextBlock Badge = null!;
            public Button LiveButton = null!;
            public Button PlayPauseButton = null!;
            public Slider PositionSlider = null!;
            public TextBlock TimeText = null!;
            public string PlayerUri = string.Empty;
            public bool IsWeb;
            public double Position;
            public double Duration;
            public double LastStatePosition;
            public double ResumePosition = -1;
            public bool ResumePaused;
            public DateTime ResumeCapturedUtc;
            public double PendingSeek = -1;
            public bool PendingPause;
            public bool IsPaused = true;
            public bool HasState;
            public bool IsInitialized;
            public bool IsLoading;
            public bool WebEventsAttached;
            public string? PendingStateJson;
            public bool StateUpdateQueued;
            public long LastStateTimestamp;
            public int LastPlayerState = -1;
            public bool IsDragging;
            public DateTime LastCommandUtc;
        }

        private readonly List<Tile> _tiles = new();
        private List<MediaItem> _links;
        private int _page;
        private int _generation;
        private string? _livePath;
        private string? _highlightPath;
        private string? _resumePath;
        private double _resumePosition = -1;
        private bool _resumePaused;
        private DateTime _resumeCapturedUtc;
        private bool _usingManualQueue;
        private readonly List<string> _activePreviewPaths = new();
        private DispatcherTimer? _highlightTimer;
        private DispatcherTimer? _localTimer;
        private bool _loaded;
        private bool _closing;

        /// <summary>Go Live: item, start position in seconds, and whether it was paused.</summary>
        public event Action<MediaItem, double, bool>? LiveRequested;
        public event Action? VideoAudioRequested;
        private void VideoAudio_Click(object sender,RoutedEventArgs e)=>VideoAudioRequested?.Invoke();
        internal event Action? SpotifyRequested;
        private void SpotifyLive_Click(object sender, RoutedEventArgs e) => SpotifyRequested?.Invoke();
        internal void SetSpotifyState(bool live, bool ready)
        {
            SpotifyLiveButton.Content = live ? "Stop TV lyrics" : ready ? "Spotify Lyrics · Go Live" : "Open Spotify";
            ConsoleAppearance.SetIsActive(SpotifyLiveButton, live);
        }

        /// <summary>Play/pause/seek from the live tile: item, position in seconds and play state.</summary>
        public event Action<MediaItem, double, bool>? LivePlaybackSyncRequested;

        public MultiviewWindow(IReadOnlyList<MediaItem> links)
        {
            _links = links.ToList();
            InitializeComponent();
            Loaded += OnLoaded;
            Closed += OnClosed;
            PreviewKeyDown += OnPreviewKeyDown;

            // MediaElement has no position-changed event; poll local tiles for their clock.
            _localTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            _localTimer.Tick += (_, _) => PollLocalTiles();
            _localTimer.Start();
        }

        private int PageCount => Math.Max(1, (_links.Count + PageSize - 1) / PageSize);

        /// <summary>True after the operator unloads the picker and queues videos individually.</summary>
        public bool IsUsingManualQueue => _usingManualQueue;

        /// <summary>True when the window is already showing exactly this set of links.</summary>
        public bool MatchesLinks(IReadOnlyList<MediaItem> links)
        {
            if (links.Count != _links.Count)
                return false;

            for (int i = 0; i < links.Count; i++)
            {
                if (!string.Equals(links[i].FilePath, _links[i].FilePath, StringComparison.OrdinalIgnoreCase))
                    return false;
                if (!string.Equals(links[i].Label, _links[i].Label, StringComparison.Ordinal))
                    return false;
            }

            return true;
        }

        /// <summary>Replaces the link set (the library changed) and starts again on page one.</summary>
        public void Reload(IReadOnlyList<MediaItem> links)
        {
            if (_closing)
                return;

            _usingManualQueue = false;
            _links = links.ToList();
            _page = 0;

            if (_loaded)
                _ = RenderPageAsync(0);
            else
                UpdatePager();
        }

        /// <summary>
        /// Shows a link immediately (right-click → Queue on Multiview). Jumps to the page that
        /// contains it and highlights its tile; adds it at the end if it was not in the set.
        /// </summary>
        public void QueueItem(MediaItem item)
        {
            if (_closing || !IsPlayable(item))
                return;

            int index = _links.FindIndex(m =>
                string.Equals(m.FilePath, item.FilePath, StringComparison.OrdinalIgnoreCase));
            bool added = index < 0;

            if (index < 0)
            {
                _links.Add(item);
                index = _links.Count - 1;
            }

            _highlightPath = item.FilePath;
            StartHighlightTimer();

            int page = Math.Clamp(index / PageSize, 0, PageCount - 1);
            if (_loaded)
            {
                // Already showing this link's page: only highlight it. Rebuilding the page
                // would reload every player, which is visible and wasteful.
                if (!added && page == _page && _tiles.Count > 0)
                    ApplyHighlight();
                else
                    _ = RenderPageAsync(page);
            }
            else
            {
                _page = page;
                UpdatePager();
            }

            BringToFront();
        }

        /// <summary>
        /// Removes a library entry from the picker immediately. This never stops a video that is
        /// already on the audience output; it only releases the muted Multiview tile.
        /// </summary>
        public void RemoveItem(MediaItem item)
        {
            if (_closing)
                return;

            bool removedLive = IsLive(item);
            int removed = _links.RemoveAll(link =>
                link.Id == item.Id ||
                string.Equals(link.FilePath, item.FilePath, StringComparison.OrdinalIgnoreCase));
            if (removed == 0)
                return;

            if (removedLive)
            {
                _livePath = null;
                _resumePath = null;
                _resumePosition = -1;
            }

            if (string.Equals(_highlightPath, item.FilePath, StringComparison.OrdinalIgnoreCase))
                _highlightPath = null;

            if (_loaded)
                _ = RenderPageAsync(Math.Min(_page, PageCount - 1));
            else
                UpdatePager();
        }

        /// <summary>
        /// Releases every muted player without altering the media library. The operator can use
        /// Queue on Multiview from the main Media view to add back only the needed videos.
        /// </summary>
        public void UnloadAll()
        {
            if (_closing || _links.Count == 0)
                return;

            _usingManualQueue = true;
            _links.Clear();
            _activePreviewPaths.Clear();
            _page = 0;
            _livePath = null;
            _highlightPath = null;
            _resumePath = null;
            _resumePosition = -1;

            if (_loaded)
                _ = RenderPageAsync(0);
            else
                UpdatePager();
        }

        /// <summary>True for links played by the embedded browser rather than a local file.</summary>
        public static bool IsWebItem(MediaItem item) =>
            item.MediaType == "link" &&
            (item.FilePath.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
             || item.FilePath.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

        private static bool IsPlayable(MediaItem item) =>
            IsWebItem(item) ||
            (item.MediaType == "video" && !string.IsNullOrWhiteSpace(item.FilePath));

        /// <summary>
        /// Snapshots the visible live tile before its browser is disposed. The snapshot is kept
        /// until a tile for that link is built again, even if the operator pages away meanwhile.
        /// </summary>
        private void CaptureLiveState()
        {
            if (string.IsNullOrEmpty(_livePath))
            {
                _resumePath = null;
                _resumePosition = -1;
                return;
            }

            var live = _tiles.FirstOrDefault(t => IsLive(t.Item) && t.HasState);
            if (live == null)
                return;

            _resumePath = live.Item.FilePath;
            _resumePosition = live.Position;
            _resumePaused = live.IsPaused;
            _resumeCapturedUtc = DateTime.UtcNow;
        }

        /// <summary>Raises the picker reliably, including right after a context-menu action.</summary>
        public void BringToFront()
        {
            if (_closing)
                return;

            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;

            Show();
            Activate();

            // Activate() can lose to the window that owned a context menu; toggling topmost
            // briefly raises the picker above the main window without leaving it pinned.
            Topmost = true;
            Topmost = false;
            Focus();
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            _loaded = true;
            await RenderPageAsync(_page);
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Left || e.Key == Key.PageUp)
            {
                ShowPage(_page - 1);
                e.Handled = true;
            }
            else if (e.Key == Key.Right || e.Key == Key.PageDown)
            {
                ShowPage(_page + 1);
                e.Handled = true;
            }
        }

        private void BtnPrevPage_Click(object sender, RoutedEventArgs e) => ShowPage(_page - 1);

        private void BtnNextPage_Click(object sender, RoutedEventArgs e) => ShowPage(_page + 1);

        private void BtnUnloadAll_Click(object sender, RoutedEventArgs e) => UnloadAll();

        private void EconomyMode_Click(object sender, RoutedEventArgs args)
        {
            if (_loaded) _ = RenderPageAsync(_page);
        }

        private void ShowPage(int page)
        {
            if (_closing)
                return;

            page = Math.Clamp(page, 0, PageCount - 1);
            if (page == _page && _tiles.Count > 0)
                return;

            _ = RenderPageAsync(page);
        }

        private async Task RenderPageAsync(int page, Tile? requestedTile = null)
        {
            if (_closing)
                return;

            int generation = requestedTile == null ? ++_generation : _generation;

            // Remember where the live tile was before its browser is torn down, so a rebuild
            // (queue, new link set, paging) does not reset it to 0:00.
            if (requestedTile == null)
            {
                CaptureLiveState();
                _page = Math.Clamp(page, 0, PageCount - 1);
                BuildPageVisuals();
                UpdatePager();
                ApplyLive();
                ApplyHighlight();
            }

            if (!_loaded || _closing)
                return;

            foreach (var tile in requestedTile == null ? _tiles.ToList() : new List<Tile> { requestedTile })
            {
                if (generation != _generation || _closing)
                    return;

                if (tile.IsInitialized || tile.IsLoading)
                    continue;

                if (EconomyMode.IsChecked == true && !IsLive(tile.Item) &&
                    !_activePreviewPaths.Contains(tile.Item.FilePath, StringComparer.OrdinalIgnoreCase))
                {
                    tile.Status.Text = "Preview unloaded · press Play to load";
                    tile.IsPaused = true;
                    tile.LiveButton.IsEnabled = false;
                    UpdatePlayPauseVisual(tile);
                    continue;
                }

                if (!tile.IsWeb)
                {
                    tile.IsLoading = true;
                    InitializeLocalTile(tile);
                    await Task.Delay(80);
                    continue;
                }

                tile.Status.Text = "Muted · loading…";
                tile.IsLoading = true;
                var webView = tile.WebView;
                if (webView == null)
                    continue;

                try
                {
                    var environment = await WebViewRuntime.GetEnvironmentAsync();
                    if (!_tiles.Contains(tile) || _closing) return;
                    await webView.EnsureCoreWebView2Async(environment);
                    if (!_tiles.Contains(tile) || _closing)
                        return;

                    if (webView.CoreWebView2 == null)
                    {
                        tile.Status.Text = "Browser unavailable";
                        tile.IsLoading = false;
                        continue;
                    }

                    WebViewRuntime.Configure(webView.CoreWebView2);
                    if (!tile.WebEventsAttached)
                    {
                    webView.CoreWebView2.WebMessageReceived += (_, args) =>
                    {
                        if (!_tiles.Contains(tile) || _closing)
                            return;

                        tile.PendingStateJson = args.WebMessageAsJson;
                        if (tile.StateUpdateQueued) return;
                        tile.StateUpdateQueued = true;
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            tile.StateUpdateQueued = false;
                            if (!_tiles.Contains(tile) || _closing || tile.PendingStateJson == null) return;
                            var json = tile.PendingStateJson;
                            tile.PendingStateJson = null;
                            HandleStateMessage(tile, json);
                        }), DispatcherPriority.Background);
                    };
                    webView.NavigationCompleted += async (_, args) =>
                    {
                        if (!_tiles.Contains(tile) || _closing)
                            return;

                        tile.Status.Text = args.IsSuccess
                            ? (IsLive(tile.Item) ? "LIVE · audience has sound" : "Muted · playing")
                            : "Could not load";
                        if (!args.IsSuccess)
                        {
                            tile.IsLoading = false;
                            tile.IsInitialized = false;
                        }

                        if (!args.IsSuccess || tile.ResumePosition < 0)
                            return;

                        // The player's start parameter positions the page, but seek explicitly
                        // as well (live streams may ignore start). If the tile was playing,
                        // add the rebuild time so it stays level with the continuing audience.
                        double target = tile.ResumePosition;
                        if (!tile.ResumePaused)
                            target += Math.Max(0, (DateTime.UtcNow - tile.ResumeCapturedUtc).TotalSeconds);

                        bool paused = tile.ResumePaused;
                        tile.ResumePosition = -1;

                        try
                        {
                            if (webView.CoreWebView2 == null)
                                return;

                            await webView.CoreWebView2.ExecuteScriptAsync(
                                $"window.goPresenterControl && window.goPresenterControl('seekTo', {ToJavaScriptNumber(target)});");

                            if (paused)
                                await webView.CoreWebView2.ExecuteScriptAsync(
                                    "window.goPresenterControl && window.goPresenterControl('pause');");
                        }
                        catch
                        {
                            // The player may be tearing down; the start parameter already positioned it.
                        }
                    };

                    tile.WebEventsAttached = true;
                    }

                    webView.Visibility = Visibility.Visible;
                    webView.CoreWebView2.Navigate(tile.PlayerUri);
                    tile.IsInitialized = true;
                }
                catch (Exception ex)
                {
                    tile.Status.Text = "Could not load";
                    tile.IsLoading = false;
                    AppLog.Write("multiview", "Preview initialization failed.", ex);
                }

                // Stagger browser creation so six players do not start at once.
                await Task.Delay(100);
            }
        }

        private void InitializeLocalTile(Tile tile)
        {
            tile.Status.Text = "Muted · loading…";

            try
            {
                if (!File.Exists(tile.Item.FilePath))
                {
                    tile.Status.Text = "File not found";
                    tile.IsLoading = false;
                    return;
                }

                var view = tile.LocalView;
                if (view == null)
                    return;

                if (tile.ResumePosition >= 0)
                {
                    tile.PendingSeek = tile.ResumePosition;
                    tile.PendingPause = tile.ResumePaused;
                    tile.ResumePosition = -1;
                }

                view.Visibility = Visibility.Visible;
                view.Source = new Uri(tile.Item.FilePath, UriKind.Absolute);
                view.Play();
                tile.IsInitialized = true;
            }
            catch (Exception ex)
            {
                tile.Status.Text = "Could not play file";
                tile.IsLoading = false;
                System.Diagnostics.Debug.WriteLine($"Multiview local video: {ex.Message}");
            }
        }

        private void OnLocalMediaOpened(Tile tile)
        {
            if (_closing || tile.LocalView == null)
                return;

            var view = tile.LocalView;
            double duration = view.NaturalDuration.HasTimeSpan
                ? view.NaturalDuration.TimeSpan.TotalSeconds
                : 0;

            if (tile.PendingSeek >= 0)
            {
                double target = tile.PendingSeek;
                if (!tile.PendingPause)
                    target += Math.Max(0, (DateTime.UtcNow - tile.ResumeCapturedUtc).TotalSeconds);

                if (duration > 1)
                    target = Math.Min(target, duration - 1);

                try { view.Position = TimeSpan.FromSeconds(Math.Max(0, target)); } catch { }
                tile.PendingSeek = -1;
            }

            if (tile.PendingPause)
            {
                view.Pause();
                tile.IsPaused = true;
                tile.PendingPause = false;
            }
            else
            {
                tile.IsPaused = false;
            }

            tile.Duration = duration;
            tile.HasState = true;
            tile.IsLoading = false;
            UpdatePlayPauseVisual(tile);
            tile.Status.Text = IsLive(tile.Item)
                ? (tile.IsPaused ? "LIVE · audience paused" : "LIVE · audience playing")
                : (tile.IsPaused ? "Muted · paused" : "Muted · playing");

            UpdateLocalTilePosition(tile);
        }

        private void PollLocalTiles()
        {
            if (_closing || !_loaded)
                return;

            foreach (var tile in _tiles.ToList())
            {
                if (!tile.IsWeb && tile.HasState)
                    UpdateLocalTilePosition(tile);
            }
        }

        private static void UpdateLocalTilePosition(Tile tile)
        {
            var view = tile.LocalView;
            if (view == null)
                return;

            double position = Math.Max(0, view.Position.TotalSeconds);
            double duration = view.NaturalDuration.HasTimeSpan
                ? Math.Max(0, view.NaturalDuration.TimeSpan.TotalSeconds)
                : tile.Duration;

            tile.Position = position;
            tile.Duration = duration;
            tile.LastStatePosition = position;

            if (!tile.IsDragging)
            {
                tile.PositionSlider.Maximum = Math.Max(1, duration);
                tile.PositionSlider.Value = Math.Min(position, tile.PositionSlider.Maximum);
            }

            tile.TimeText.Text = $"{FormatTime(position)} / {FormatTime(duration)}";
        }

        private void BuildPageVisuals()
        {
            int first = _page * PageSize;
            var visible = _links.Skip(first).Take(PageSize).ToList();
            foreach (var tile in _tiles.ToList())
            {
                if (visible.Any(item => string.Equals(item.FilePath, tile.Item.FilePath, StringComparison.OrdinalIgnoreCase)))
                    continue;
                DisposeTile(tile);
                _tiles.Remove(tile);
                TilesGrid.Children.Remove(tile.Border);
            }
            foreach (var child in TilesGrid.Children.OfType<FrameworkElement>().ToList())
                if (!_tiles.Any(tile => ReferenceEquals(tile.Border, child)))
                    TilesGrid.Children.Remove(child);

            for (int slot = 0; slot < PageSize; slot++)
            {
                int index = first + slot;
                FrameworkElement cell = index < _links.Count
                    ? _tiles.FirstOrDefault(tile => string.Equals(tile.Item.FilePath, _links[index].FilePath, StringComparison.OrdinalIgnoreCase))?.Border ?? BuildTile(_links[index])
                    : BuildPlaceholder();

                Grid.SetRow(cell, slot / 3);
                Grid.SetColumn(cell, slot % 3);
                if (!TilesGrid.Children.Contains(cell))
                    TilesGrid.Children.Add(cell);
            }
        }

        private Border BuildTile(MediaItem item)
        {
            bool isWeb = IsWebItem(item);
            bool restore = !string.IsNullOrEmpty(_resumePath)
                && string.Equals(item.FilePath, _resumePath, StringComparison.OrdinalIgnoreCase)
                && _resumePosition >= 0;

            double startSeconds = restore ? _resumePosition : -1;
            bool startPaused = restore && _resumePaused;

            Uri playbackUri = new("about:blank");
            if (isWeb)
            {
                try
                {
                    // A rebuilt live tile resumes at the captured position (and paused state)
                    // instead of reloading from 0:00 and drifting away from the audience screen.
                    playbackUri = YouTubePlayer.CreatePlaybackUri(
                        item.FilePath, autoPlay: !startPaused, muted: true, startSeconds);
                }
                catch
                {
                    playbackUri = new Uri("about:blank");
                }
            }

            var tile = new Tile
            {
                Item = item,
                PlayerUri = isWeb ? playbackUri.AbsoluteUri : string.Empty,
                IsPaused = startPaused,
                IsWeb = isWeb
            };

            if (restore)
            {
                tile.ResumePosition = _resumePosition;
                tile.ResumePaused = _resumePaused;
                tile.ResumeCapturedUtc = _resumeCapturedUtc;
                tile.Position = _resumePosition;
                tile.LastStatePosition = _resumePosition;
                tile.LastCommandUtc = DateTime.UtcNow;

                _resumePath = null;
                _resumePosition = -1;
            }

            var border = CreateTileBorder();
            tile.Border = border;

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Header: label + muted/live badge
            var header = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x16, 0x1B, 0x22)),
                Padding = new Thickness(10, 5, 10, 5)
            };
            var headerDock = new DockPanel { LastChildFill = true };

            tile.Badge = new TextBlock
            {
                Text = "MUTED",
                Foreground = new SolidColorBrush(Color.FromRgb(0xA0, 0xAE, 0xC0)),
                FontFamily = new FontFamily("Segoe UI Semibold"),
                FontSize = 10,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            };
            DockPanel.SetDock(tile.Badge, Dock.Right);

            var label = new TextBlock
            {
                Text = item.Label,
                Foreground = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0)),
                FontFamily = new FontFamily("Segoe UI Semibold"),
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = item.FilePath
            };

            headerDock.Children.Add(tile.Badge);
            headerDock.Children.Add(label);
            header.Child = headerDock;
            Grid.SetRow(header, 0);
            grid.Children.Add(header);

            // The muted player: browser for links, MediaElement for local files.
            if (isWeb)
            {
                tile.WebView = new WebView2
                {
                    Visibility = Visibility.Collapsed,
                    MinHeight = 120,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    DefaultBackgroundColor = System.Drawing.Color.Black
                };
                Grid.SetRow(tile.WebView, 1);
                grid.Children.Add(tile.WebView);
            }
            else
            {
                tile.LocalView = new MediaElement
                {
                    LoadedBehavior = MediaState.Manual,
                    UnloadedBehavior = MediaState.Manual,
                    ScrubbingEnabled = true,
                    IsMuted = true,
                    Volume = 0,
                    Stretch = Stretch.Uniform,
                    Visibility = Visibility.Collapsed,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch
                };
                tile.LocalView.MediaOpened += (_, _) => OnLocalMediaOpened(tile);
                tile.LocalView.MediaFailed += (_, _) =>
                {
                    tile.Status.Text = "Could not play file";
                    tile.IsLoading = false;
                    tile.IsInitialized = false;
                };
                tile.LocalView.MediaEnded += (_, _) =>
                {
                    tile.IsPaused = true;
                    UpdatePlayPauseVisual(tile);
                    tile.Status.Text = IsLive(tile.Item)
                        ? "LIVE · audience paused"
                        : "Muted · paused";
                };
                Grid.SetRow(tile.LocalView, 1);
                grid.Children.Add(tile.LocalView);
            }

            // Transport: local to the tile; mirrored to the audience screen when this tile is live
            var transport = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x0F, 0x14, 0x1D)),
                Padding = new Thickness(8, 3, 8, 3)
            };
            var transportDock = new DockPanel { LastChildFill = true };

            tile.PlayPauseButton = new Button
            {
                Content = "▶",
                Width = 26,
                Height = 21,
                Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x29, 0x3B)),
                Foreground = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0)),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                FontSize = 10,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Play or pause this tile (the live tile also controls the audience screen)"
            };
            tile.PlayPauseButton.Click += (_, _) => ToggleTilePlayback(tile);
            UpdatePlayPauseVisual(tile);
            DockPanel.SetDock(tile.PlayPauseButton, Dock.Left);

            tile.TimeText = new TextBlock
            {
                Text = "0:00 / 0:00",
                Foreground = new SolidColorBrush(Color.FromRgb(0x71, 0x80, 0x96)),
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 10,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
                MinWidth = 82,
                TextAlignment = TextAlignment.Right
            };
            DockPanel.SetDock(tile.TimeText, Dock.Right);

            tile.PositionSlider = new Slider
            {
                Minimum = 0,
                Maximum = 100,
                Value = 0,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
                IsMoveToPointEnabled = true,
                ToolTip = "Seek this tile (mirrored to the audience screen when live)"
            };
            tile.PositionSlider.AddHandler(
                Thumb.DragStartedEvent,
                new DragStartedEventHandler((_, _) => tile.IsDragging = true));
            tile.PositionSlider.AddHandler(
                Thumb.DragCompletedEvent,
                new DragCompletedEventHandler((_, _) =>
                {
                    tile.IsDragging = false;
                    SeekTile(tile, tile.PositionSlider.Value);
                }));
            tile.PositionSlider.PreviewMouseLeftButtonUp += (_, _) =>
            {
                // A click on the track moves a WPF Slider without raising Thumb.DragCompleted.
                // Commit it here so clicking any point in a live tile seeks the audience output.
                if (!tile.IsDragging)
                    SeekTile(tile, tile.PositionSlider.Value);
            };

            transportDock.Children.Add(tile.PlayPauseButton);
            transportDock.Children.Add(tile.TimeText);
            transportDock.Children.Add(tile.PositionSlider);
            transport.Child = transportDock;
            Grid.SetRow(transport, 2);
            grid.Children.Add(transport);

            // Footer: status + Go Live
            var footer = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x16, 0x1B, 0x22)),
                Padding = new Thickness(10, 5, 10, 5)
            };
            var footerDock = new DockPanel { LastChildFill = false };

            tile.LiveButton = new Button
            {
                Content = "● Go Live",
                Style = (Style)FindResource("LiveButtonStyle"),
                Background = new SolidColorBrush(Color.FromRgb(0xB9, 0x1C, 0x1C)),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(12, 4, 12, 4),
                FontFamily = new FontFamily("Segoe UI Semibold"),
                FontSize = 11,
                Cursor = Cursors.Hand,
                ToolTip = "Send this video to the audience screen, starting at this tile's position"
            };
            tile.LiveButton.Click += (_, _) =>
            {
                // The tile is the master clock: start the audience screen at the exact point
                // (and paused state) the operator is looking at here.
                tile.LastCommandUtc = DateTime.UtcNow;
                LiveRequested?.Invoke(item, tile.Position, tile.IsPaused);
            };
            AutomationProperties.SetName(tile.LiveButton, "Go live on " + item.Label);
            DockPanel.SetDock(tile.LiveButton, Dock.Right);

            tile.Status = new TextBlock
            {
                Text = "Muted · waiting…",
                Foreground = new SolidColorBrush(Color.FromRgb(0x71, 0x80, 0x96)),
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 10.5,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };

            footerDock.Children.Add(tile.LiveButton);
            footerDock.Children.Add(tile.Status);
            footer.Child = footerDock;
            Grid.SetRow(footer, 3);
            grid.Children.Add(footer);

            border.Child = grid;
            _tiles.Add(tile);
            return border;
        }

        private Border BuildPlaceholder()
        {
            var border = CreateTileBorder();
            border.Background = new SolidColorBrush(Color.FromRgb(0x0F, 0x14, 0x1D));

            var text = new TextBlock
            {
                Text = _links.Count == 0
                    ? "No videos in the library"
                    : "Empty slot\n\nNo more videos on this page",
                Foreground = new SolidColorBrush(Color.FromRgb(0x4A, 0x55, 0x68)),
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 12,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(16)
            };

            border.Child = text;
            return border;
        }

        private static Border CreateTileBorder() => new()
        {
            Background = new SolidColorBrush(Color.FromRgb(0x13, 0x19, 0x29)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x2D, 0x37, 0x48)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(4),
            ClipToBounds = true
        };

        private void HandleStateMessage(Tile tile, string json)
        {
            try
            {
                using var document = JsonDocument.Parse(json);
                var root = document.RootElement;
                if (root.TryGetProperty("kind", out var messageKind) && messageKind.GetString() == "error")
                {
                    tile.HasState = false;
                    tile.IsLoading = false;
                    tile.IsInitialized = false;
                    tile.LiveButton.IsEnabled = false;
                    tile.Status.Text = "Video unavailable · press Play to retry";
                    return;
                }
                if (!root.TryGetProperty("kind", out var kind) ||
                    !string.Equals(kind.GetString(), "state", StringComparison.Ordinal))
                    return;

                double position = root.TryGetProperty("position", out var p) ? p.GetDouble() : 0;
                double duration = root.TryGetProperty("duration", out var d) ? d.GetDouble() : 0;
                int state = root.TryGetProperty("state", out var s) ? s.GetInt32() : -1;

                bool wasPaused = tile.IsPaused;
                double previousPosition = tile.LastStatePosition;
                bool hadState = tile.HasState;
                int previousState = tile.LastPlayerState;
                long timestamp = System.Diagnostics.Stopwatch.GetTimestamp();
                double elapsed = tile.LastStateTimestamp == 0 ? 0 :
                    System.Diagnostics.Stopwatch.GetElapsedTime(tile.LastStateTimestamp, timestamp).TotalSeconds;
                tile.LastStateTimestamp = timestamp;
                tile.LastPlayerState = state;

                tile.HasState = true;
                tile.IsLoading = false;
                tile.Position = position;
                tile.Duration = duration;
                tile.LastStatePosition = position;
                // PAUSED=2, CUED=5, ENDED=0 and UNSTARTED=-1 all mean the tile is not advancing.
                if (state != 3)
                    tile.IsPaused = state == 2 || state == 5 || state == 0 || state == -1;

                if (!tile.IsDragging && duration > 0)
                {
                    tile.PositionSlider.Maximum = Math.Max(1, duration);
                    tile.PositionSlider.Value = Math.Min(position, tile.PositionSlider.Maximum);
                }

                tile.TimeText.Text = $"{FormatTime(position)} / {FormatTime(duration)}";
                UpdatePlayPauseVisual(tile);

                if (IsLive(tile.Item))
                {
                    tile.Status.Text = tile.IsPaused
                        ? "LIVE · audience paused"
                        : "LIVE · audience playing";

                    bool operatorChangedState = hadState && previousState is 1 or 2 && state is 1 or 2 && wasPaused != tile.IsPaused;
                    bool operatorSeeked = hadState && PlaybackObservation.IsSeek(previousPosition, position, elapsed, previousState, state);

                    if (DateTime.UtcNow - tile.LastCommandUtc > CommandGuard &&
                        (operatorChangedState || operatorSeeked))
                    {
                        LivePlaybackSyncRequested?.Invoke(tile.Item, tile.Position, !tile.IsPaused);
                    }
                }
                else
                {
                    tile.Status.Text = tile.IsPaused ? "Muted · paused" : "Muted · playing";
                }
            }
            catch
            {
                // State messages are advisory; a malformed one must never break playback.
            }
        }

        private void ToggleTilePlayback(Tile tile)
        {
            if (!tile.HasState)
            {
                if (tile.IsLoading)
                    return;
                _activePreviewPaths.RemoveAll(path => string.Equals(path, tile.Item.FilePath, StringComparison.OrdinalIgnoreCase));
                _activePreviewPaths.Add(tile.Item.FilePath);
                _ = RenderPageAsync(_page, tile);
                return;
            }
            bool play = tile.IsPaused;
            tile.LastCommandUtc = DateTime.UtcNow;

            if (tile.IsWeb)
                SendTileCommand(tile, play ? "play" : "pause");
            else if (tile.LocalView != null)
            {
                if (play)
                    tile.LocalView.Play();
                else
                    tile.LocalView.Pause();
            }

            tile.IsPaused = !play;
            UpdatePlayPauseVisual(tile);

            tile.Status.Text = IsLive(tile.Item)
                ? (play ? "LIVE · audience playing" : "LIVE · audience paused")
                : (play ? "Muted · playing" : "Muted · paused");

            if (IsLive(tile.Item))
                LivePlaybackSyncRequested?.Invoke(tile.Item, tile.Position, play);
        }

        private void SeekTile(Tile tile, double seconds)
        {
            seconds = Math.Max(0, seconds);
            tile.LastCommandUtc = DateTime.UtcNow;
            tile.Position = seconds;

            if (tile.IsWeb)
            {
                SendTileCommand(tile, "seekTo", seconds);
            }
            else if (tile.LocalView != null)
            {
                try { tile.LocalView.Position = TimeSpan.FromSeconds(seconds); } catch { }
                UpdateLocalTilePosition(tile);
            }

            if (IsLive(tile.Item))
                LivePlaybackSyncRequested?.Invoke(tile.Item, seconds, !tile.IsPaused);
        }

        private static void UpdatePlayPauseVisual(Tile tile)
        {
            if (tile.HasState && tile.LiveButton != null && tile.Badge.Text != "● LIVE")
                tile.LiveButton.IsEnabled = true;
            string content = tile.IsPaused ? "▶" : "⏸";
            if (!Equals(tile.PlayPauseButton.Content, content))
            {
                tile.PlayPauseButton.Content = content;
                AutomationProperties.SetName(tile.PlayPauseButton,
                    (tile.IsPaused ? "Play " : "Pause ") + tile.Item.Label);
            }
        }

        private static void SendTileCommand(Tile tile, string command, double amount = 0)
        {
            try
            {
                tile.WebView?.CoreWebView2?.ExecuteScriptAsync(
                    $"window.goPresenterControl && window.goPresenterControl('{command}', {ToJavaScriptNumber(amount)});");
            }
            catch
            {
                // The tile may be closing; nothing to control any more.
            }
        }

        private static string ToJavaScriptNumber(double value) =>
            double.IsFinite(value)
                ? value.ToString("0.###", CultureInfo.InvariantCulture)
                : "0";

        private static string FormatTime(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0)
                seconds = 0;

            var time = TimeSpan.FromSeconds(seconds);
            return time.TotalHours >= 1
                ? $"{(int)time.TotalHours}:{time.Minutes:D2}:{time.Seconds:D2}"
                : $"{time.Minutes}:{time.Seconds:D2}";
        }

        private void UpdatePager()
        {
            TbSummary.Text = _links.Count == 1
                ? "1 video"
                : $"{_links.Count} videos · {PageSize} per page";

            BtnPrevPage.IsEnabled = _page > 0;
            BtnNextPage.IsEnabled = _page < PageCount - 1;
            TbPage.Text = _page + 1 + " / " + PageCount;
            PagerPanel.Visibility = PageCount > 1 ? Visibility.Visible : Visibility.Collapsed;

            Title = PageCount > 1
                ? $"GoPresenter — Multiview (muted) — page {_page + 1} of {PageCount}"
                : "GoPresenter — Multiview (muted)";
        }

        private bool IsLive(MediaItem item) =>
            !string.IsNullOrEmpty(_livePath)
            && string.Equals(item.FilePath, _livePath, StringComparison.OrdinalIgnoreCase);

        public void SetLive(string? path)
        {
            _livePath = path;

            // The previous live tile is no longer the master clock; do not restore it
            // to a stale position if its page happens to be rebuilt later.
            if (!string.IsNullOrEmpty(_resumePath) &&
                !string.Equals(_resumePath, path, StringComparison.OrdinalIgnoreCase))
            {
                _resumePath = null;
                _resumePosition = -1;
            }

            ApplyLive();
        }

        public void ReportTransitionFailure(string message)
        {
            TbLive.Text = message;
            TbLive.Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
        }

        public (double Position, bool Paused)? GetPlaybackState(string path)
        {
            var tile = _tiles.FirstOrDefault(value => string.Equals(value.Item.FilePath, path, StringComparison.OrdinalIgnoreCase));
            if (tile == null || !tile.HasState) return null;
            return (tile.LocalView?.Position.TotalSeconds ?? tile.Position, tile.IsPaused);
        }

        public void SetTransitionPending(string label)
        {
            TbLive.Text = "Preparing: " + label;
            TbLive.Foreground = new SolidColorBrush(Color.FromRgb(0xF6, 0xAD, 0x55));
        }

        private void ApplyLive()
        {
            TbLive.Foreground = new SolidColorBrush(Color.FromRgb(0x48, 0xBB, 0x78));
            foreach (var tile in _tiles)
            {
                bool isLive = IsLive(tile.Item);

                tile.Badge.Text = isLive ? "● LIVE" : "MUTED";
                tile.Badge.Foreground = new SolidColorBrush(isLive
                    ? Color.FromRgb(0x48, 0xBB, 0x78)
                    : Color.FromRgb(0xA0, 0xAE, 0xC0));

                tile.LiveButton.Content = isLive ? "✓ Live" : "● Go Live";
                tile.LiveButton.Background = new SolidColorBrush(isLive
                    ? Color.FromRgb(0x15, 0x80, 0x3D)
                    : Color.FromRgb(0xB9, 0x1C, 0x1C));
                tile.LiveButton.Foreground = Brushes.White;
                tile.LiveButton.IsEnabled = !isLive && tile.HasState;

                if (tile.HasState)
                {
                    tile.Status.Text = isLive
                        ? (tile.IsPaused ? "LIVE · audience paused" : "LIVE · audience playing")
                        : (tile.IsPaused ? "Muted · paused" : "Muted · playing");
                }
            }

            if (string.IsNullOrEmpty(_livePath))
            {
                TbLive.Text = _usingManualQueue && _links.Count == 0
                    ? "Multiview unloaded"
                    : "Nothing live yet";
                TbLive.Foreground = new SolidColorBrush(Color.FromRgb(0x71, 0x80, 0x96));
                return;
            }

            var liveItem = _links.FirstOrDefault(IsLive);
            TbLive.Text = liveItem != null
                ? "● LIVE: " + liveItem.Label
                : "● Live: " + Path.GetFileName(_livePath);
            TbLive.Foreground = new SolidColorBrush(Color.FromRgb(0x48, 0xBB, 0x78));
        }

        private void StartHighlightTimer()
        {
            _highlightTimer?.Stop();
            _highlightTimer = new DispatcherTimer { Interval = HighlightDuration };
            _highlightTimer.Tick += (_, _) =>
            {
                _highlightTimer?.Stop();
                _highlightPath = null;
                ApplyHighlight();
            };
            _highlightTimer.Start();
        }

        private void ApplyHighlight()
        {
            foreach (var tile in _tiles)
            {
                bool highlight = !string.IsNullOrEmpty(_highlightPath)
                    && string.Equals(tile.Item.FilePath, _highlightPath, StringComparison.OrdinalIgnoreCase);

                tile.Border.BorderBrush = new SolidColorBrush(highlight
                    ? Color.FromRgb(0xF6, 0xAD, 0x55)
                    : Color.FromRgb(0x2D, 0x37, 0x48));
                tile.Border.BorderThickness = new Thickness(highlight ? 2 : 1);
            }
        }

        private void DisposeTiles()
        {
            foreach (var tile in _tiles)
                DisposeTile(tile);

            _tiles.Clear();
            TilesGrid.Children.Clear();
        }

        private static void DisposeTile(Tile tile)
        {
                try
                {
                    tile.WebView?.Dispose();
                }
                catch
                {
                    // The browser may already be shutting down; the window is going away anyway.
                }

                try
                {
                    if (tile.LocalView != null)
                    {
                        tile.LocalView.Stop();
                        tile.LocalView.Source = null;
                    }
                }
                catch
                {
                    // The media element may already have released its file.
                }
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            _closing = true;
            _generation++;
            _highlightTimer?.Stop();
            _localTimer?.Stop();
            DisposeTiles();
        }
    }
}
