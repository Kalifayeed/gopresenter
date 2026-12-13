using System.Globalization;
using System.IO;
using System.Windows;
using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GoPresenter.Helpers;
using GoPresenter.Repositories;
using Microsoft.Win32;

namespace GoPresenter.Views;

public sealed class MusicDeckWindow : Window
{
    private readonly MusicSession _music;
    private MusicAudioWindow? _audio;
    private readonly Func<string?> _selectedTrack;
    private readonly TabItem _audioTab = new() { Header = "Output & headphone cue" };
    private readonly TabItem _spotifyTab = new() { Header = "Spotify" };
    private readonly TabControl _deckTabs;
    private SpotifyLyricsWindow? _lyricsWindow;
    internal event Action? LyricsLiveRequested;
    internal event Action? LyricsReturnRequested;
    internal event Action? SpotifyStateChanged;
    internal bool SpotifyReady => _deckTabs.SelectedItem == _spotifyTab && _spotifyTab.Content is SpotifyWebView { CanShowLive: true };
    internal bool SpotifyOnTv => _lyricsWindow != null;
    internal void OpenSpotifyTab() => _deckTabs.SelectedItem = _spotifyTab;
    private readonly TextBlock _brand = new(), _state = new();
    private static readonly Dictionary<string, SolidColorBrush> _brushes = new();
    private readonly HashSet<string> _libraryPaths = new(StringComparer.OrdinalIgnoreCase);
    private bool _closed, _libraryRestored;
    private readonly Func<string, string?> _read;
    private readonly Action<string, string> _save;
    private readonly Action _levelsChanged;
    private readonly TextBlock _titleA = new(), _titleB = new(), _clock = new(), _nextStatus = new(), _footer = new(), _route = new(), _mixText = new();
    private readonly Slider _seek = new(), _volume = new() { Width = 140, Minimum = 0 };
    private readonly ProgressBar _mix = new() { Minimum = 0, Maximum = 1, Height = 8 };
    private readonly TextBlock _volumeText = new() { Width = 44, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) };
    private readonly TextBox _search = new() { MinWidth = 180, Margin = new Thickness(0, 4, 0, 6), Padding = new Thickness(8), Background = Brush("#101827"), Foreground = Brushes.White, BorderBrush = Brush("#344762") };
    private readonly ListView _tracks = new() { AlternationCount = 2 };
    private readonly Button _play;
    private CheckBox _autoBox = null!;
    private ComboBox _fadeBox = null!;
    private readonly VinylDeck _vinylA = new(), _vinylB = new() { Accent = Color.FromRgb(172,199,231) };
    private readonly ListView _library = new() { AlternationCount = 2 };
    private readonly Dictionary<string, MusicMetadata> _metadata = new(StringComparer.OrdinalIgnoreCase);
    private readonly ComboBox _artistFilter = new(), _albumFilter = new(), _genreFilter = new();
    private readonly TextBlock _trackDetails = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _clockDetails = new() { TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 11 };
    private readonly Button _mute;
    private string _librarySearch = "";
    private string _sortColumn = nameof(LibraryRow.Title);
    private bool _sortDescending, _refreshingFilters, _indexing;
    private readonly List<string> _libraryFiles = new();
    private readonly ComboBox _saved = new() { MinWidth = 140, Margin = new Thickness(3) };
    private readonly TextBox _playlistName = new() { Width = 130, Text = "My playlist", Margin = new Thickness(3), Padding = new Thickness(4) };
    private Dictionary<string, string[]> _savedLists = new();
    private Point _dragStart;
    private int _dragIndex = -1;
    private sealed record QueueDrag(MusicDeckWindow Owner, int Index);
    private sealed record LibraryRow(string Path, MusicMetadata Metadata)
    {
        public string Title => Metadata.Title;
        public string Artist => Metadata.Artist;
        public string Album => Metadata.Album;
        public string Genre => Metadata.Genre;
        public string Format => Metadata.Format;
        public string Duration => Metadata.Duration > TimeSpan.Zero ? Clock(Metadata.Duration) : "";
        public override string ToString() => Title;
    }
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private IReadOnlyList<string>? _lastPlaylist;
    private int _lastCount = -1, _lastCurrent = -2;
    private int? _lastNext = -2;
    private bool _updating, _dragging;
    private string _lastSearch = "";
    private string _message = "";
    private sealed record TrackRow(int Index, string Status, LibraryRow Track)
    {
        public int Number => Index + 1;
        public override string ToString() => $"{Number}. {Track.Title} {Status}";
    }
    private sealed record FadeChoice(double Seconds) { public override string ToString() => Seconds == 0 ? "Off — cut" : $"{Seconds:0} seconds"; }
    public string AudioReport => _audio?.AudioReport ?? "Headphone cue: inactive (output panel not opened)";
    internal string? SpotifyProfileForProbe { get; init; }

    public MusicDeckWindow(MusicSession music, Func<string?> selectedTrack, Action levelsChanged,
        Action? openFolder = null, Func<string, string?>? read = null, Action<string, string>? save = null)
    {
        _music = music; _levelsChanged = levelsChanged; _selectedTrack = selectedTrack;
        AppIdentity.Apply(this);
        _read = read ?? SettingsRepository.GetValue; _save = save ?? SettingsRepository.SetValue;
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/GoPresenter;component/Views/MusicDeckSkin.xaml", UriKind.Relative) });
        Title = "GoPresenter — Music deck"; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = Math.Min(1240, SystemParameters.WorkArea.Width - 40); Height = Math.Min(900, SystemParameters.WorkArea.Height - 40);
        MinWidth = 605; MinHeight = 460; SetResourceReference(BackgroundProperty, "DeckBackground"); Foreground = Brushes.White; FontSize = 13;
        var root = new Grid { Margin = new Thickness(20) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition()); root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Content = root;
        var header = new WrapPanel { Margin = new Thickness(0, 0, 0, 9), MinHeight = 30 };
        _brand.Text = "GoPresenter Music Player"; _brand.FontSize = 17; _brand.FontWeight = FontWeights.Bold; _brand.SetResourceReference(TextBlock.ForegroundProperty,"DeckAccent");
        header.Children.Add(_brand);
        const string classic = "Classic Blue & Silver";
        var theme = new ComboBox { Width = 155, ItemsSource = new[] { classic, "Cobalt Chrome", "Graphite Gold", "Arctic Steel" }, Margin = new Thickness(12,0,8,0), VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(theme,"Music deck theme");
        theme.SelectedItem = _read("MusicDeckTheme") is string savedTheme && ((string[])theme.ItemsSource).Contains(savedTheme) ? savedTheme : classic;
        ApplyTheme((string)theme.SelectedItem);
        theme.SelectionChanged += (_,_) => Run(()=> { ApplyTheme((string)theme.SelectedItem); _save("MusicDeckTheme",(string)theme.SelectedItem); });
        header.Children.Add(theme);
        _route.TextTrimming = TextTrimming.CharacterEllipsis; _route.Foreground = Brush("#B1C6E0"); _route.MaxWidth = 280; _route.Margin = new Thickness(8,4,0,4);
        _route.HorizontalAlignment = HorizontalAlignment.Right; _route.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(_route); root.Children.Add(header);
        var tabs = new TabControl { BorderBrush = Brush("#33445E"), Padding = new Thickness(10) }; tabs.SetResourceReference(Control.BackgroundProperty,"DeckBackground");
        _deckTabs = tabs;
        tabs.SelectionChanged += (_, e) =>
        {
            if (e.Source != tabs || _closed) return;
            if (SpotifyOnTv && tabs.SelectedItem != _spotifyTab) LyricsReturnRequested?.Invoke();
            if (tabs.SelectedItem == _spotifyTab)
            {
                _timer.Stop();
                _vinylA.Spinning = _vinylB.Spinning = false;
            }
            else if (IsLoaded && WindowState != WindowState.Minimized)
            {
                _timer.Start();
                Refresh();
            }
            if (tabs.SelectedItem == _audioTab) EnsureAudioPanel();
            if (tabs.SelectedItem == _spotifyTab && _spotifyTab.Content == null)
            {
                var player = new SpotifyWebView(() => (_music.OutputId, _music.OutputName), () => _music.IsPlaying,
                    SpotifyProfileForProbe);
                if (LyricsLiveRequested != null) player.LyricsLiveRequested += () => LyricsLiveRequested.Invoke();
                player.LiveViewUnavailable += () => LyricsReturnRequested?.Invoke();
                player.ReadinessChanged += () => SpotifyStateChanged?.Invoke();
                player.FillTvChanged += fill => _lyricsWindow?.SetFill(fill);
                _spotifyTab.Content = player;
            }
            _route.Visibility = _footer.Visibility = tabs.SelectedItem == _spotifyTab ? Visibility.Collapsed : Visibility.Visible;
            SpotifyStateChanged?.Invoke();
        };
        Grid.SetRow(tabs, 1); root.Children.Add(tabs);
        var deck = new Grid { MinHeight = 570 };
        System.Windows.Documents.TextElement.SetForeground(deck, Brushes.White);
        deck.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        deck.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        deck.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        deck.RowDefinitions.Add(new RowDefinition());
        var deckScroll = new ScrollViewer { Content = deck, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        deckScroll.ScrollChanged += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, deckScroll) && e.ViewportHeightChange != 0)
                deck.Height = Math.Max(deck.MinHeight, e.ViewportHeight);
        };
        tabs.Items.Add(new TabItem { Header = "Deck & playlist", Content = deckScroll });
        var cards = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        cards.ColumnDefinitions.Add(new ColumnDefinition()); cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) }); cards.ColumnDefinitions.Add(new ColumnDefinition());
        deck.Children.Add(cards);
        var left = Card("A  ·  NOW PLAYING", "#48C7EF", _titleA);
        left.Children.Insert(1, _vinylA);
        var readout = new StackPanel();
        readout.Children.Add(_clock);
        readout.Children.Add(_clockDetails);
        left.Children.Add(new Border { Child = readout, Style = (Style)FindResource("Console.DisplayFrame") });
        left.Children.Add(_seek);
        _clock.SetResourceReference(TextBlock.FontFamilyProperty, "Console.DigitalFont");
        _clock.FontSize = 25;
        _clock.SetResourceReference(TextBlock.ForegroundProperty, "DeckAccent");
        left.Children.Add(_trackDetails);
        var right = Card("B  ·  UP NEXT", "#B1C6E0", _titleB);
        right.Children.Insert(1, _vinylB);
        right.Children.Add(_nextStatus); right.Children.Add(_mix); right.Children.Add(_mixText);
        CompactDeck(left, _vinylA); CompactDeck(right, _vinylB);
        cards.Children.Add(Shell(left)); var rightShell = Shell(right); Grid.SetColumn(rightShell, 2); cards.Children.Add(rightShell);
        _seek.Minimum = 0; _seek.Maximum = 1; _seek.Margin = new Thickness(0, 10, 0, 4);
        _seek.IsMoveToPointEnabled = true; _volume.IsMoveToPointEnabled = true;
        System.Windows.Automation.AutomationProperties.SetName(_seek, "Music track position");
        _seek.PreviewMouseLeftButtonDown += (_, _) => _dragging = true;
        _seek.PreviewMouseLeftButtonUp += (_, _) => _dragging = false;
        _seek.ValueChanged += (_, _) => { if (!_updating) _music.Seek(TimeSpan.FromSeconds(_seek.Value)); };
        var transport = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        Grid.SetRow(transport, 1); deck.Children.Add(transport);
        Add(transport, "Previous", () => _music.Previous());
        _play = Add(transport, "Play", () => _music.Toggle());
        Add(transport, "Back 10 seconds", () => _music.Seek(_music.Position - TimeSpan.FromSeconds(10)));
        Add(transport, "Forward 10 seconds", () => _music.Seek(_music.Position + TimeSpan.FromSeconds(10)));
        Add(transport, "Next / mix now", () => _music.Next());
        Add(transport, "Fade stop", () => _music.FadeOutAndStop()); Add(transport, "Stop now", () => _music.Stop());
        transport.Children.Add(new TextBlock { Text = "  Music level", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) });
        transport.Children.Add(_volume);
        transport.Children.Add(_volumeText);
        _mute = Add(transport, "Mute", () => _music.Muted = !_music.Muted);
        _state.Margin = new Thickness(14,0,0,0); _state.VerticalAlignment = VerticalAlignment.Center; _state.FontWeight = FontWeights.Bold;
        transport.Children.Add(_state);
        System.Windows.Automation.AutomationProperties.SetName(_volume, "Music master volume");
        _volume.ValueChanged += (_, _) =>
        {
            if (_updating) return;
            _music.Volume = (int)_volume.Value; _levelsChanged();
        };
        var modes = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        Grid.SetRow(modes, 2); deck.Children.Add(modes);
        modes.Children.Add(new TextBlock { Text = "Repeat", VerticalAlignment = VerticalAlignment.Center });
        var repeat = new ComboBox { ItemsSource = Enum.GetValues<MusicRepeatMode>(), SelectedItem = _music.Repeat, Width = 75, Margin = new Thickness(6) };
        System.Windows.Automation.AutomationProperties.SetName(repeat, "Music repeat mode"); modes.Children.Add(repeat);
        repeat.SelectionChanged += (_, _) => { if(_updating) return; Run(() => { if (repeat.SelectedItem is MusicRepeatMode mode) { _music.Repeat = mode; _save("MusicRepeat", mode.ToString()); _save("MusicAutoAdvance",_music.AutoAdvance.ToString()); _save("MusicCrossfadeSeconds",_music.CrossfadeSeconds.ToString(CultureInfo.InvariantCulture)); } }); };
        var shuffle = new CheckBox { Content = "Shuffle", Foreground = Brushes.White, IsChecked = _music.Shuffle, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 4, 10, 4) };
        modes.Children.Add(shuffle);
        shuffle.Click += (_, _) => Run(() => { _music.Shuffle = shuffle.IsChecked == true; _save("MusicShuffle", _music.Shuffle.ToString()); });
        var auto = new CheckBox { Content = "Auto-next", Foreground = Brushes.White, IsChecked = _music.AutoAdvance, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 4, 10, 4) };
        _autoBox = auto;
        modes.Children.Add(auto);
        auto.Click += (_, _) => Run(() => { _music.AutoAdvance = auto.IsChecked == true; _save("MusicAutoAdvance", _music.AutoAdvance.ToString()); });
        modes.Children.Add(new TextBlock { Text = "Crossfade", VerticalAlignment = VerticalAlignment.Center });
        var choices = new[] { 0.0, 5, 10, 15 }.Select(s => new FadeChoice(s)).ToList();
        var fade = new ComboBox { ItemsSource = choices, SelectedItem = choices.FirstOrDefault(c => c.Seconds == _music.CrossfadeSeconds) ?? choices[2], Width = 120, Margin = new Thickness(6) };
        _fadeBox = fade;
        System.Windows.Automation.AutomationProperties.SetName(fade, "Automatic crossfade duration"); modes.Children.Add(fade);
        fade.SelectionChanged += (_, _) => { if(_updating) return; Run(() => { if (fade.SelectedItem is FadeChoice choice) { _music.CrossfadeSeconds = choice.Seconds; _save("MusicCrossfadeSeconds", choice.Seconds.ToString(CultureInfo.InvariantCulture)); } }); };
        var trim = new CheckBox { Content = "Trim edge silence", IsChecked = _music.TrimSilence, Foreground = Brushes.White, Margin = new Thickness(6), VerticalAlignment = VerticalAlignment.Center };
        trim.Click += (_,_) => Run(()=> { _music.TrimSilence=trim.IsChecked==true; _save("MusicTrimSilence",_music.TrimSilence.ToString()); }); modes.Children.Add(trim);
        modes.Children.Add(new TextBlock { Text = "Tone", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
        var tone = new ComboBox { ItemsSource = new[] { "Flat", "Speech", "Warm" }, SelectedItem = _music.Tone, Width = 90, Margin = new Thickness(6) };
        System.Windows.Automation.AutomationProperties.SetName(tone, "Music tone preset"); modes.Children.Add(tone);
        tone.SelectionChanged += (_, _) => Run(() => { if (tone.SelectedItem is string preset) { _music.SetTone(preset); _save("MusicTone", preset); } });
        var collection = new Grid(); Grid.SetRow(collection, 3); deck.Children.Add(collection);
        collection.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 175 });
        collection.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        collection.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.9, GridUnitType.Star), MinWidth = 190 });
        var splitter = new GridSplitter { Width = 6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Stretch };
        splitter.SetResourceReference(Control.BackgroundProperty, "Console.Metal");
        Grid.SetColumn(splitter, 1);
        collection.Children.Add(splitter);
        var browser = new DockPanel { LastChildFill = true }; collection.Children.Add(browser);
        var browserHeader = new StackPanel(); DockPanel.SetDock(browserHeader, Dock.Top); browser.Children.Add(browserHeader);
        browserHeader.Children.Add(new TextBlock { Text = "MUSIC LIBRARY · drag into UP NEXT", Foreground = Brush("#48C7EF"), FontWeight = FontWeights.Bold });
        var browseButtons = new WrapPanel(); browserHeader.Children.Add(browseButtons);
        Add(browseButtons, "Browse folder", BrowseLibrary); Add(browseButtons, "Import M3U", ImportPlaylist);
        var savedControls = new StackPanel();
        browserHeader.Children.Add(new Expander { Header = "Saved playlists", Foreground = Brush("#A6BAD5"), Content = new ScrollViewer { Content = savedControls, MaxHeight = 145, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
        var saveBar = new WrapPanel(); savedControls.Children.Add(saveBar); saveBar.Children.Add(_playlistName);
        Add(saveBar, "Save queue", SaveNamedPlaylist);
        var savedBar = new WrapPanel(); savedControls.Children.Add(savedBar); savedBar.Children.Add(_saved);
        Add(savedBar, "Append saved", () => { if (_saved.SelectedItem is string name) AppendFiles(_savedLists[name]); });
        Add(savedBar, "Delete saved", () => { if (_saved.SelectedItem is string name) { _savedLists.Remove(name); _save("MusicSavedPlaylists", System.Text.Json.JsonSerializer.Serialize(_savedLists)); _saved.ItemsSource = _savedLists.Keys.OrderBy(x=>x).ToArray(); } });
        Add(savedBar, "Export M3U", ExportPlaylist);
        _library.View = TrackColumns(false);
        _library.PreviewMouseLeftButtonDown += (_, e) => _dragStart = e.GetPosition(_library);
        _library.PreviewMouseMove += (_, e) => {
            if (e.LeftButton == MouseButtonState.Pressed && (e.GetPosition(_library)-_dragStart).Length > 6 && _library.SelectedItem is LibraryRow row)
                DragDrop.DoDragDrop(_library, new DataObject(DataFormats.FileDrop, new[] { row.Path }), DragDropEffects.Copy);
        };
        _library.MouseDoubleClick += (_, e) =>
        {
            if (ItemsControl.ContainerFromElement(_library, e.OriginalSource as DependencyObject) is ListViewItem { Content: LibraryRow row })
                Run(() => AppendFiles(new[] { row.Path }));
        };
        _library.AllowDrop = true; _library.Drop += (_, e) => Run(() => { AddToLibrary(DroppedFiles(e)); e.Handled = true; });
        AddToLibrary(_music.Playlist);
        var librarySearch = new TextBox { Padding = new Thickness(4), Margin = new Thickness(0,4,0,4), ToolTip = "Search library", Background = Brush("#101827"), Foreground = Brushes.White };
        System.Windows.Automation.AutomationProperties.SetName(librarySearch, "Search music library");
        browserHeader.Children.Add(new TextBlock { Text = "Search library", Foreground = Brush("#A6BAD5") }); browserHeader.Children.Add(librarySearch);
        librarySearch.TextChanged += (_, _) => { _librarySearch = librarySearch.Text; RefreshLibraryRows(); };
        var filters = new WrapPanel { Margin = new Thickness(0,0,0,4) };
        AddFilter(filters, _artistFilter, "Artist");
        AddFilter(filters, _albumFilter, "Album");
        AddFilter(filters, _genreFilter, "Genre");
        browserHeader.Children.Add(filters);
        browser.Children.Add(_library);
        var library = new DockPanel(); Grid.SetColumn(library, 2); collection.Children.Add(library);
        var libraryActions = new WrapPanel(); DockPanel.SetDock(libraryActions, Dock.Bottom); library.Children.Add(libraryActions);
        Add(libraryActions, "Play selected", PlaySelected);
        Add(libraryActions, "Play next", () => { if (_tracks.SelectedItem is TrackRow row) _music.QueueNext(row.Index); else _message = "Select a track in the playlist first."; });
        Add(libraryActions, "Open folder", () => openFolder?.Invoke()).IsEnabled = openFolder != null;
        Add(libraryActions, "Add tracks", AddTracks);
        Add(libraryActions, "Remove", RemoveSelected);
        Add(libraryActions, "Move up", () => MoveSelected(-1));
        Add(libraryActions, "Move down", () => MoveSelected(1));
        Add(libraryActions, "Clear upcoming", ClearUpcoming);
        _search.ToolTip = "Search playlist by filename";
        var searchLabel = new TextBlock { Text = "UP NEXT / PLAY QUEUE · drop files or drag rows to reorder", Foreground = Brush("#48C7EF"), FontSize = 11, Margin = new Thickness(0, 2, 0, 2) };
        DockPanel.SetDock(searchLabel, Dock.Top); library.Children.Add(searchLabel);
        System.Windows.Automation.AutomationProperties.SetName(_search, "Search music playlist");
        DockPanel.SetDock(_search, Dock.Top); library.Children.Add(_search);
        System.Windows.Automation.AutomationProperties.SetName(_tracks, "Music playlist");
        _tracks.MouseDoubleClick += (_, e) =>
        {
            if (ItemsControl.ContainerFromElement(_tracks, e.OriginalSource as DependencyObject) is ListViewItem)
                Run(PlaySelected);
        };
        _tracks.View = TrackColumns(true);
        ScrollViewer.SetHorizontalScrollBarVisibility(_tracks, ScrollBarVisibility.Auto);
        library.Children.Add(_tracks);
        _tracks.AllowDrop = true;
        _tracks.PreviewMouseLeftButtonDown += (_, e) => {
            _dragStart = e.GetPosition(_tracks);
            _dragIndex = (ItemsControl.ContainerFromElement(_tracks, e.OriginalSource as DependencyObject) as ListBoxItem)?.Content is TrackRow row ? row.Index : -1;
        };
        _tracks.PreviewMouseMove += (_, e) => {
            if (e.LeftButton == MouseButtonState.Pressed && (e.GetPosition(_tracks)-_dragStart).Length > 6 && _dragIndex >= 0) {
                int index = _dragIndex; _dragIndex = -1;
                DragDrop.DoDragDrop(_tracks, new DataObject(typeof(QueueDrag), new QueueDrag(this, index)), DragDropEffects.Move);
            }
        };
        _tracks.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(typeof(QueueDrag)) ? DragDropEffects.Move : e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        _tracks.Drop += (_, e) => Run(() => {
            var item = ItemsControl.ContainerFromElement(_tracks, _tracks.InputHitTest(e.GetPosition(_tracks)) as DependencyObject) as ListBoxItem;
            int target = item?.Content is TrackRow row ? row.Index : _music.Playlist.Count;
            if (item != null && e.GetPosition(item).Y > item.ActualHeight / 2) target++;
            if (e.Data.GetData(typeof(QueueDrag)) is QueueDrag drag && drag.Owner == this) MoveTrack(drag.Index, target);
            else InsertFiles(DroppedFiles(e), target);
            e.Handled = true;
        });
        tabs.Items.Add(_audioTab);
        tabs.Items.Add(_spotifyTab);
        _footer.Foreground = Brush("#A6BAD5"); _footer.TextWrapping = TextWrapping.Wrap; _footer.Margin = new Thickness(0, 10, 0, 0);
        Grid.SetRow(_footer, 2); root.Children.Add(_footer);
        _timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) =>
        {
            if (_deckTabs.SelectedItem == _spotifyTab) return;
            _timer.Start();
            Refresh();
        };
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized)
            {
                if (SpotifyOnTv) LyricsReturnRequested?.Invoke();
                _timer.Stop();
                _vinylA.Spinning = _vinylB.Spinning = false;
            }
            else if (_deckTabs.SelectedItem != _spotifyTab)
            {
                _timer.Start();
                Refresh();
            }
        };
        LayoutUpdated += (_, _) => _lyricsWindow?.RefreshRegion();
        ContentRendered += (_,_) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => {
            if(_closed) return;
            try { _savedLists = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,string[]>>(_read("MusicSavedPlaylists") ?? "{}") ?? new(); _saved.ItemsSource = _savedLists.Keys.OrderBy(x=>x).ToArray(); } catch { }
            try { AddToLibrary(System.Text.Json.JsonSerializer.Deserialize<string[]>(_read("MusicLibraryFiles") ?? "[]") ?? Array.Empty<string>()); } catch { }
            _libraryRestored = true;
            IndexMetadata();
        }));
        Closed += (_, _) => { _closed = true; _timer.Stop(); _vinylA.Spinning = _vinylB.Spinning = false; _audio?.StopPanel(); _audio?.Close(); try { _save("MusicVolume", _music.Volume.ToString(CultureInfo.InvariantCulture)); if(_libraryRestored) _save("MusicLibraryFiles",System.Text.Json.JsonSerializer.Serialize(_libraryFiles)); } catch { } };
    }

    internal bool ShowSpotifyOnTv(Rect bounds)
    {
        if (!SpotifyReady || bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) return false;
        try
        {
            var player = (SpotifyWebView)_spotifyTab.Content;
            if (_lyricsWindow == null)
            {
                _deckTabs.SelectedItem = _spotifyTab;
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                UpdateLayout();
                var window = new SpotifyLyricsWindow();
                _lyricsWindow = window;
                window.Closed += (_, _) =>
                {
                    if (ReferenceEquals(window, _lyricsWindow)) LyricsReturnRequested?.Invoke();
                };
                window.Attach(this, player.ProjectionRegion);
                window.SetFill(player.FillTvEnabled);
                player.SetDisplayMode(true);
            }
            if (_lyricsWindow.Present(bounds)) return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            AppLog.Write("spotify", "Could not show the Spotify lyrics window.", exception);
        }
        ReturnSpotifyToDeck();
        return false;
    }

    internal void ReturnSpotifyToDeck()
    {
        if (_lyricsWindow is not { } window) return;
        _lyricsWindow = null;
        if (!window.IsClosed) window.Close();
        ((SpotifyWebView)_spotifyTab.Content).SetDisplayMode(false);
    }

    internal void ShowSpotifyMessage(string message) => (_spotifyTab.Content as SpotifyWebView)?.ShowLiveMessage(message);

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (SpotifyOnTv && e.Key == Key.Escape)
        {
            LyricsReturnRequested?.Invoke();
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel && SpotifyOnTv) LyricsReturnRequested?.Invoke();
    }

    protected override void OnClosed(EventArgs e)
    {
        ReturnSpotifyToDeck();
        (_spotifyTab.Content as SpotifyWebView)?.Dispose();
        base.OnClosed(e);
    }

    private void EnsureAudioPanel()
    {
        if(_audio != null || _closed) return;
        _audio = new MusicAudioWindow(_music, () => (_tracks.SelectedItem is TrackRow row ? _music.Playlist.ElementAtOrDefault(row.Index) : null) ?? _selectedTrack(), _levelsChanged, _read, _save);
        var panel = _audio.DetachPanel(); System.Windows.Documents.TextElement.SetForeground(panel,Brushes.White); _audioTab.Content = panel; _audio.StartPanel();
    }
    private static SolidColorBrush Brush(string color)
    {
        if(!_brushes.TryGetValue(color,out var brush)) { brush = new((Color)ColorConverter.ConvertFromString(color)); brush.Freeze(); _brushes[color] = brush; } return brush;
    }
    private Border Shell(UIElement content)
    {
        var shell = new Border { Child = content, Style = (Style)FindResource("Console.PanelFrame"), Padding = new Thickness(12) };
        shell.SetResourceReference(Border.BackgroundProperty,"DeckPanel"); return shell;
    }
    private static StackPanel Card(string label, string color, TextBlock title)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = label, Foreground = Brush(color), FontWeight = FontWeights.Bold, FontSize = 12, Margin = new Thickness(0, 0, 0, 8) });
        title.Foreground = Brushes.White; title.FontSize = 18; title.TextTrimming = TextTrimming.CharacterEllipsis; title.Margin = new Thickness(0, 0, 0, 8); panel.Children.Add(title); return panel;
    }
    private static void CompactDeck(StackPanel panel, VinylDeck vinyl)
    {
        var label = panel.Children[0];
        var details = panel.Children.Cast<UIElement>().Skip(1).Where(child=>child!=vinyl).ToArray();
        panel.Children.Clear(); panel.Children.Add(label);
        var grid = new Grid { MinHeight = 96 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(116) }); grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(vinyl);
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8,0,0,0) };
        foreach(var child in details) info.Children.Add(child);
        Grid.SetColumn(info,1); grid.Children.Add(info); panel.Children.Add(grid);
    }
    private Button Add(Panel panel, string text, Action action)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 0, 5, 3) }; button.Click += (_, _) => Run(action);
        if (text is "Previous" or "Play" or "Next / mix now" or "Stop now" or "Back 10 seconds" or "Forward 10 seconds")
        {
            button.Style = (Style)FindResource("Console.Transport");
            ConsoleAppearance.SetIsActive(button, text == "Play");
            if (text == "Play") button.SetResourceReference(ForegroundProperty, "Console.Text");
            button.Content = TransportContent(text); button.ToolTip = text;
        }
        System.Windows.Automation.AutomationProperties.SetName(button,text); panel.Children.Add(button); return button;
    }
    private static FrameworkElement TransportContent(string text)
    {
        string icon = text switch
        {
            "Previous" => "\uE892",
            "Play" => "\uE768",
            "Pause" => "\uE769",
            "Next / mix now" => "\uE893",
            "Back 10 seconds" => "\uEB9E",
            "Forward 10 seconds" => "\uEB9D",
            _ => "\uE71A"
        };
        return new TextBlock { Text = icon, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 17 };
    }
    private void ApplyTheme(string name)
    {
        var palette = name switch {
            "Graphite Gold" => new[]{"#141413","#3D3C34","#20211F","#F6CC70"},
            "Arctic Steel" => new[]{"#192634","#52667B","#293B50","#A6E9FF"},
            "Cobalt Chrome" => new[]{"#0B1424","#354D70","#152640","#54D6FF"},
            _ => new[]{"#0B1631","#7187A3","#344B6D","#C8E3FF"}
        };
        Resources["DeckBackground"] = Brush(palette[0]); Resources["DeckAccent"] = Brush(palette[3]);
        var gradient = new LinearGradientBrush { StartPoint = new Point(0,0), EndPoint = new Point(0,1) };
        gradient.GradientStops.Add(new GradientStop(((SolidColorBrush)Brush(palette[1])).Color,0));
        gradient.GradientStops.Add(new GradientStop(((SolidColorBrush)Brush(palette[2])).Color,.48));
        gradient.GradientStops.Add(new GradientStop(((SolidColorBrush)Brush(palette[0])).Color,1)); gradient.Freeze(); Resources["DeckPanel"] = gradient;
        _vinylA.Accent = ((SolidColorBrush)Brush(palette[3])).Color;
        _vinylA.InvalidateVisual(); _vinylB.InvalidateVisual();
    }
    private void Run(Action action) { try { _message = ""; action(); Refresh(); } catch (Exception exception) { _message = exception.Message; _footer.Text = _message; AppLog.Write("music", "Music deck action failed.", exception); } }
    private void PlaySelected()
    {
        if (_tracks.SelectedItem is not TrackRow row) { _message = "Select a track in the playlist first."; return; }
        if (!_music.TryPlayAt(row.Index)) _message = _music.OutputStatus;
    }
    private void AddTracks()
    {
        var dialog = new OpenFileDialog { Multiselect = true, Title = "Add music tracks", Filter = "Music files|" + string.Join(";", MusicLibrary.SupportedExtensions.Select(e => "*" + e)) + "|All files|*.*" };
        if (dialog.ShowDialog(this) == true) AppendFiles(dialog.FileNames);
    }
    private void AddToLibrary(IEnumerable<string> files)
    {
        int previousCount = _libraryFiles.Count;
        foreach (var file in files.Where(MusicPlaylistFile.Supported))
            if (_libraryPaths.Add(file)) _libraryFiles.Add(file);
        if (_libraryFiles.Count == previousCount) return;
        RefreshLibraryRows();
        if (_libraryRestored) IndexMetadata();
    }

    private LibraryRow RowFor(string path) => new(path, _metadata.TryGetValue(path, out var tags) ? tags : MusicMetadata.FromPath(path));

    private async void IndexMetadata()
    {
        if (_indexing || _closed) return;
        _indexing = true;
        int lastPublishedCount = _metadata.Count;
        try
        {
            while (!_closed)
            {
                var batch = _libraryFiles.Where(path => !_metadata.ContainsKey(path)).Take(100).ToArray();
                if (batch.Length == 0) break;
                var tags = await Task.Run(() => batch.Select(MusicMetadata.Read).ToArray());
                if (_closed) return;
                for (int i = 0; i < batch.Length; i++) _metadata[batch[i]] = tags[i];
                if (_metadata.Count - lastPublishedCount >= 500)
                {
                    RefreshFilters();
                    RefreshLibraryRows();
                    _lastPlaylist = null;
                    lastPublishedCount = _metadata.Count;
                }
            }
            if (!_closed && lastPublishedCount != _metadata.Count)
            {
                RefreshFilters();
                RefreshLibraryRows();
                _lastPlaylist = null;
            }
        }
        catch (Exception ex) { AppLog.Write("music", "Music library metadata could not be indexed.", ex); }
        finally { _indexing = false; }
    }

    private void AddFilter(Panel panel, ComboBox filter, string name)
    {
        filter.MinWidth = 74;
        filter.MaxWidth = 140;
        filter.Margin = new Thickness(0, 0, 4, 3);
        filter.ToolTip = "Filter by " + name.ToLowerInvariant();
        System.Windows.Automation.AutomationProperties.SetName(filter, filter.ToolTip.ToString());
        filter.ItemsSource = new[] { "Any " + name.ToLowerInvariant() };
        filter.SelectedIndex = 0;
        filter.SelectionChanged += (_, _) => { if (!_refreshingFilters) RefreshLibraryRows(); };
        panel.Children.Add(filter);
    }

    private void RefreshFilters()
    {
        _refreshingFilters = true;
        try
        {
            var tags = _metadata.Values;
            SetOptions(_artistFilter, "Any artist", tags.Select(t => t.Artist));
            SetOptions(_albumFilter, "Any album", tags.Select(t => t.Album));
            SetOptions(_genreFilter, "Any genre", tags.Select(t => t.Genre));
        }
        finally { _refreshingFilters = false; }

        static void SetOptions(ComboBox filter, string all, IEnumerable<string> values)
        {
            var selected = filter.SelectedItem;
            filter.ItemsSource = values.Where(s => s.Length != 0).Distinct(StringComparer.CurrentCultureIgnoreCase)
                .Order(StringComparer.CurrentCultureIgnoreCase).Prepend(all).ToArray();
            filter.SelectedItem = selected;
            if (filter.SelectedIndex < 0) filter.SelectedIndex = 0;
        }
    }

    private void RefreshLibraryRows()
    {
        var selected = (_library.SelectedItem as LibraryRow)?.Path;
        var filtered = _libraryFiles.Select(RowFor).Where(row =>
            (row.Title.Contains(_librarySearch, StringComparison.CurrentCultureIgnoreCase) ||
             row.Artist.Contains(_librarySearch, StringComparison.CurrentCultureIgnoreCase) ||
             row.Album.Contains(_librarySearch, StringComparison.CurrentCultureIgnoreCase)) &&
            Matches(_artistFilter, row.Artist) && Matches(_albumFilter, row.Album) && Matches(_genreFilter, row.Genre));
        Func<LibraryRow, string> key = _sortColumn switch
        {
            nameof(LibraryRow.Artist) => row => row.Artist,
            nameof(LibraryRow.Album) => row => row.Album,
            nameof(LibraryRow.Genre) => row => row.Genre,
            nameof(LibraryRow.Format) => row => row.Format,
            nameof(LibraryRow.Duration) => row => row.Metadata.Duration.Ticks.ToString("D19", CultureInfo.InvariantCulture),
            _ => row => row.Title
        };
        var rows = (_sortDescending ? filtered.OrderByDescending(key, StringComparer.CurrentCultureIgnoreCase)
            : filtered.OrderBy(key, StringComparer.CurrentCultureIgnoreCase)).ToArray();
        _library.ItemsSource = rows;
        _library.SelectedItem = rows.FirstOrDefault(row => row.Path == selected);
        static bool Matches(ComboBox filter, string value) => filter.SelectedIndex <= 0 ||
            string.Equals(filter.SelectedItem as string, value, StringComparison.CurrentCultureIgnoreCase);
    }

    private GridView TrackColumns(bool queue)
    {
        var columns = new GridView();
        void AddColumn(string heading, string property, double width, bool sortable = true)
        {
            var header = new GridViewColumnHeader { Content = heading };
            if (!queue && sortable)
            {
                header.Click += (_, _) =>
                {
                    _sortDescending = _sortColumn == property && !_sortDescending;
                    _sortColumn = property;
                    foreach (var column in columns.Columns)
                        if (column.Header is GridViewColumnHeader other && other.Tag is string label) other.Content = label;
                    header.Content = heading + (_sortDescending ? " ▼" : " ▲");
                    RefreshLibraryRows();
                };
                header.Tag = heading;
            }
            columns.Columns.Add(new GridViewColumn { Header = header, Width = width,
                DisplayMemberBinding = new System.Windows.Data.Binding(property) });
        }
        if (queue) AddColumn("#", nameof(TrackRow.Number), 35);
        string prefix = queue ? "Track." : "";
        AddColumn("Title", prefix + nameof(LibraryRow.Title), queue ? 210 : 165);
        AddColumn("Artist", prefix + nameof(LibraryRow.Artist), 115);
        AddColumn("Album", prefix + nameof(LibraryRow.Album), 125);
        AddColumn("Time", prefix + nameof(LibraryRow.Duration), 57);
        AddColumn("Type", prefix + nameof(LibraryRow.Format), 53);
        if (queue) AddColumn("Status", nameof(TrackRow.Status), 82);
        else AddColumn("Genre", nameof(LibraryRow.Genre), 85);
        return columns;
    }

    private void MoveSelected(int offset)
    {
        if (_tracks.SelectedItem is not TrackRow row) return;
        int destination = row.Index + offset;
        if (destination < 0 || destination >= _music.Playlist.Count) return;
        MoveTrack(row.Index, offset > 0 ? destination + 1 : destination);
        Refresh();
        _tracks.SelectedItem = _tracks.Items.OfType<TrackRow>().FirstOrDefault(track => track.Index == destination);
    }
    private void BrowseLibrary()
    {
        var dialog = new OpenFolderDialog { Title = "Browse music library" };
        if (dialog.ShowDialog(this) == true) AddToLibrary(MusicLibrary.Scan(dialog.FolderName));
    }
    private static IEnumerable<string> DroppedFiles(DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return Array.Empty<string>();
        return paths.SelectMany(path => Directory.Exists(path) ? MusicLibrary.Scan(path) :
            Path.GetExtension(path).Equals(".m3u", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(path).Equals(".m3u8", StringComparison.OrdinalIgnoreCase) ? MusicPlaylistFile.Read(path) : new[] { path })
            .Where(p => File.Exists(p) && MusicPlaylistFile.Supported(p)).ToArray();
    }
    private void AppendFiles(IEnumerable<string> files) => InsertFiles(files, _music.Playlist.Count);
    private void InsertFiles(IEnumerable<string> files, int target)
    {
        var added = files.Where(p => File.Exists(p) && MusicPlaylistFile.Supported(p)).ToArray();
        if (added.Length == 0) { _message = "No supported music files found."; return; }
        var list = _music.Playlist.ToList(); int current = _music.CurrentIndex;
        target = Math.Clamp(target, 0, list.Count); list.InsertRange(target, added);
        _music.EditPlaylist(list, current >= target ? current + added.Length : current);
        AddToLibrary(added);
    }
    private void MoveTrack(int from, int target)
    {
        var indices = Enumerable.Range(0, _music.Playlist.Count).ToList();
        indices.RemoveAt(from); if (target > from) target--; indices.Insert(Math.Clamp(target,0,indices.Count), from);
        _music.EditPlaylist(indices.Select(i => _music.Playlist[i]).ToArray(), indices.IndexOf(_music.CurrentIndex));
    }
    private void RemoveSelected()
    {
        if (_tracks.SelectedItem is not TrackRow row) return;
        int current = _music.CurrentIndex;
        if (row.Index == current) throw new InvalidOperationException("The current track stays in the queue. Select an upcoming track to remove.");
        _music.EditPlaylist(_music.Playlist.Where((_,i) => i != row.Index).ToArray(), current > row.Index ? current-1 : current);
    }
    private void ClearUpcoming()
    {
        int current = _music.CurrentIndex;
        _music.EditPlaylist(current < 0 ? Array.Empty<string>() : new[] { _music.CurrentTrack! }, current < 0 ? -1 : 0);
    }
    private void SaveNamedPlaylist()
    {
        string name = _playlistName.Text.Trim(); if (name.Length == 0) throw new InvalidOperationException("Enter a playlist name.");
        _savedLists[name] = _music.Playlist.ToArray();
        _save("MusicSavedPlaylists", System.Text.Json.JsonSerializer.Serialize(_savedLists));
        _saved.ItemsSource = _savedLists.Keys.OrderBy(x=>x).ToArray(); _saved.SelectedItem = name;
        _message = "Saved playlist: " + name;
    }
    private void ImportPlaylist()
    {
        var dialog = new OpenFileDialog { Filter = "M3U playlists|*.m3u;*.m3u8" };
        if (dialog.ShowDialog(this) == true) { var files = MusicPlaylistFile.Read(dialog.FileName); AddToLibrary(files); _savedLists[Path.GetFileNameWithoutExtension(dialog.FileName)] = files.ToArray(); _save("MusicSavedPlaylists",System.Text.Json.JsonSerializer.Serialize(_savedLists)); _saved.ItemsSource = _savedLists.Keys.OrderBy(x=>x).ToArray(); }
    }
    private void ExportPlaylist()
    {
        var dialog = new SaveFileDialog { Filter = "UTF-8 M3U playlist|*.m3u8", FileName = _playlistName.Text };
        if (dialog.ShowDialog(this) == true) MusicPlaylistFile.Write(dialog.FileName, _music.Playlist);
    }
    private static string Clock(TimeSpan time) => time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");
    private void Refresh()
    {
        _updating = true;
        try
        {
            if (!ReferenceEquals(_lastPlaylist, _music.Playlist) || _lastCount != _music.Playlist.Count)
                AddToLibrary(_music.Playlist);
            _vinylA.Spinning = _music.IsPlaying; _vinylB.Spinning = _music.IsPlaying && _music.IsMixing;
            _autoBox.IsChecked = _music.AutoAdvance;
            _fadeBox.SelectedItem = _fadeBox.Items.Cast<FadeChoice>().FirstOrDefault(c=>c.Seconds==_music.CrossfadeSeconds);
            var current = _music.CurrentTrack is string currentPath ? RowFor(currentPath) : null;
            _titleA.Text = current?.Title ?? "Select a track";
            _titleB.Text = _music.NextTrack is string nextPath ? RowFor(nextPath).Title : "End of playlist";
            _trackDetails.Text = current == null ? "" : string.Join(" · ",
                new[] { current.Artist, current.Album, current.Format, current.Metadata.AudioDetails }.Where(value => value.Length > 0));
            _trackDetails.ToolTip = _trackDetails.Text;
            _titleA.ToolTip = _titleA.Text; _titleB.ToolTip = _titleB.Text;
            _nextStatus.Text = _music.NextStatus + "   " + Clock(_music.NextPosition) + " / " + Clock(_music.NextDuration); _nextStatus.Foreground = Brush("#B1C6E0"); _nextStatus.Margin = new Thickness(0, 0, 0, 8);
            _mix.Value = _music.MixProgress; _mixText.Text = _music.IsMixing ? $"Blending current → next · {_music.MixProgress:P0}" : "Next track is prepared quietly on the same music output";
            _mixText.Foreground = Brush("#A6BAD5"); _mixText.FontSize = 11; _mixText.TextWrapping = TextWrapping.Wrap;
            _clock.Text = Clock(_music.Position);
            _clockDetails.Text = $"Total {Clock(_music.Duration)}  ·  Remaining {Clock(TimeSpan.FromSeconds(Math.Max(0, (_music.Duration - _music.Position).TotalSeconds)))}";
            if (!_dragging) { _seek.Maximum = Math.Max(1, _music.Duration.TotalSeconds); _seek.Value = _music.Position.TotalSeconds; }
            _volume.Maximum = _music.BoostEnabled ? 200 : 100; _volume.Value = _music.Volume;
            _volume.ToolTip = $"Music level: {_music.Volume}%";
            _volumeText.Text = $"{_music.Volume}%";
            string muteLabel = _music.Muted ? "Unmute" : "Mute";
            if (!Equals(_mute.Content, muteLabel))
            {
                _mute.Content = muteLabel;
                _mute.SetResourceReference(ForegroundProperty, _music.Muted ? "Console.Text" : "Console.Ink");
                System.Windows.Automation.AutomationProperties.SetName(_mute, muteLabel);
                ConsoleAppearance.SetIsActive(_mute, _music.Muted);
            }
            _route.Text = "Output · " + _music.OutputName;
            string playLabel = _music.IsPlaying ? "Pause" : "Play";
            if(_play.ToolTip as string != playLabel) { _play.Content = TransportContent(playLabel); _play.ToolTip = playLabel; System.Windows.Automation.AutomationProperties.SetName(_play,playLabel); }
            _state.Text = _music.OutputBlocked ? "● OUTPUT LOST" : _music.IsMixing ? "● MIXING" : _music.IsPlaying ? "● PLAYING" : "● READY";
            _state.Foreground = Brush(_music.OutputBlocked ? "#FFACAC" : _music.IsPlaying ? "#8FE0AC" : "#B1C6E0");
            if (!ReferenceEquals(_lastPlaylist, _music.Playlist) || _lastCount != _music.Playlist.Count || _lastCurrent != _music.CurrentIndex || _lastNext != _music.NextIndex || _lastSearch != _search.Text)
            {
                int selected = (_tracks.SelectedItem as TrackRow)?.Index ?? -1;
                int currentIndex = _music.CurrentIndex;
                int? nextIndex = _music.NextIndex;
                var rows = _music.Playlist.Select((path, index) => new TrackRow(index,
                    index == currentIndex ? "Current" : index == nextIndex ? "Next" : "", RowFor(path)))
                    .Where(row => row.Track.Title.Contains(_search.Text, StringComparison.CurrentCultureIgnoreCase) ||
                                  row.Track.Artist.Contains(_search.Text, StringComparison.CurrentCultureIgnoreCase)).ToList();
                _tracks.ItemsSource = rows; _tracks.SelectedItem = rows.FirstOrDefault(row => row.Index == selected);
                _lastPlaylist = _music.Playlist; _lastCount = _music.Playlist.Count; _lastCurrent = _music.CurrentIndex; _lastNext = _music.NextIndex; _lastSearch = _search.Text;
            }
            _footer.Text = _message.Length > 0 ? _message : _music.OutputBlocked ? _music.OutputStatus : $"{_music.Playlist.Count} tracks · {_music.Repeat} repeat · {(_music.Shuffle ? "Shuffle" : "Playlist order")} · Crossfade {_music.CrossfadeSeconds:0}s · {_music.SilenceStatus}";
        }
        finally { _updating = false; }
    }
}
