using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GoPresenter.Data;
using GoPresenter.Helpers;
using GoPresenter.Models;
using GoPresenter.Views;
using Microsoft.Win32;

namespace GoPresenter
{
    /// <summary>
    /// Operator / control window – the presenter sees this on their laptop.
    /// It communicates with <see cref="OutputWindow"/> to push content to the
    /// secondary (audience-facing) display.
    /// </summary>
    public partial class MainWindow : Window
    {
        private OutputWindow _output;
        private OutputWindow? _pendingOutput;
        private OutputWindow? _standbyOutput;
        private CancellationTokenSource? _outputSwitchCancellation;
        private readonly ConfidenceWindow? _confidenceWindow;
        private bool _isBlackout = false;
        private bool _isSecondaryCleared = false;
        private string? _popupPendingImagePath;
        private bool _isPopupInitializing = false;

        // Display-change debounce: waits for the OS to finish reconfiguring before applying
        private readonly System.Windows.Threading.DispatcherTimer _displayChangeDebounce;
        // Reconnect poller: retries output placement when the configured monitor is absent
        private readonly System.Windows.Threading.DispatcherTimer _outputReconnectTimer;

        // Position lock: the exact screen rect (physical pixels) each full-screen window must occupy.
        // When anything moves or resizes the window, the snap handlers restore it immediately.
        private System.Windows.Rect _outputLockedBounds   = System.Windows.Rect.Empty;
        private System.Windows.Rect _confidenceLockedBounds = System.Windows.Rect.Empty;
        private bool _suppressSnap = false; // prevents snap handlers from triggering each other

        // Media progress timer (250 ms tick while a video is active)
        private readonly System.Windows.Threading.DispatcherTimer _mediaProgressTimer;
        private TimeSpan _primaryVideoDuration  = TimeSpan.Zero;
        private TimeSpan _secondaryVideoDuration = TimeSpan.Zero;
        private int _primaryWebPreviewRequest;
        private string? _primaryWebPlayerUri;
        private string? _primaryWebNavigatedUri;
        private bool _primaryWebPaused = true;
        private bool _primaryWebResumeWhenShown;
        private MultiviewSession? _multiviewWindow;
        private MusicDeckWindow? _spotifyLiveDeck;
        private DisplayInfo? _spotifyLiveDisplay;
        private readonly PlaybackCoordinator _playbackCoordinator = new();
        private string? _lastOutputLogState;

        // Keep the full text/content for the primary preview so we don't send truncated strings to live
        private string? _primaryFullContent;
        private string  _primaryColorHex = "#FFFFFF";
        private Announcement? _primaryAnnouncement;
        
        private string? _secondaryFullContent;
        private string  _secondaryColorHex = "#FFFFFF";
        private Announcement? _secondaryAnnouncement;

        // Cached view instances (created on first navigate)
        private SongsView?          _songsView;
        private ScriptureView?      _scriptureView;
        private AnnouncementsView?  _announcementsView;
        private MediaView?          _mediaView;
        private ThemesView?         _themesView;
        private PresentationsView?  _presentationsView;
        private readonly PreviewBarView _previewBar = new PreviewBarView();
        public readonly ScheduleView SharedScheduleView = new ScheduleView();
        
        private ScheduleItem? _currentPreviewedScheduleItem;
        private ScheduleItem? _currentLiveScheduleItem;
        private IViewProvider? _currentLiveView;

        public Border PrimaryPreviewBorder => _previewBar.PrimaryPreviewBorder;
        public MediaElement PrimaryVideoPreview => _previewBar.PrimaryVideoPreview;
        public TextBlock TbPrimaryPreviewContent => _previewBar.TbPrimaryPreviewContent;
        public Border SecondaryPreviewBorder => _previewBar.SecondaryPreviewBorder;
        public MediaElement SecondaryVideoPreview => _previewBar.SecondaryVideoPreview;
        public TextBlock TbSecondaryPreviewContent => _previewBar.TbSecondaryPreviewContent;
        public Button BtnClearPrimary => _previewBar.BtnClearPrimary;
        public Button BtnLivePrimary => _previewBar.BtnLivePrimary;
        public Button BtnClearSecondary => _previewBar.BtnClearSecondary;
        public Button BtnLiveSecondary => _previewBar.BtnLiveSecondary;

        public MainWindow(OutputWindow output, ConfidenceWindow? confidenceWindow = null)
            : this(output, confidenceWindow, false) { }

        internal MainWindow(OutputWindow output, ConfidenceWindow? confidenceWindow, bool isolatedPreview)
        {
            InitializeComponent();
            _output = output;
            _confidenceWindow = confidenceWindow;
            _playbackCoordinator.CommandRequested += command =>
            {
                if (_isSecondaryCleared || _secondaryFullContent != "MEDIA:" + command.Source) return;
                if (command.Source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    command.Source.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    _output.SyncWebPlayback(command.PositionSeconds, command.Play);
                    _ = _previewBar.SecondaryWebPreview.CoreWebView2?.ExecuteScriptAsync($"window.goPresenterSync && window.goPresenterSync({command.PositionSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}, {(command.Play ? "true" : "false")});");
                }
                else
                {
                    _output.SyncLocalPlayback(command.PositionSeconds, command.Play);
                    SecondaryVideoPreview.Position = TimeSpan.FromSeconds(command.PositionSeconds);
                    _confidenceWindow?.SetVideoPosition(TimeSpan.FromSeconds(command.PositionSeconds));
                    if (command.Play)
                    {
                        SecondaryVideoPreview.Play();
                        _confidenceWindow?.ResumeVideo();
                    }
                    else
                    {
                        SecondaryVideoPreview.Pause();
                        _confidenceWindow?.PauseVideo();
                    }
                }
            };

            _mediaProgressTimer = new System.Windows.Threading.DispatcherTimer
                { Interval = TimeSpan.FromMilliseconds(500) };
            _mediaProgressTimer.Tick += MediaProgressTimer_Tick;

            // Debounce display-change events: fire UpdateOutputStatus 2 s after the last event
            _displayChangeDebounce = new System.Windows.Threading.DispatcherTimer
                { Interval = TimeSpan.FromSeconds(2) };
            _displayChangeDebounce.Tick += (s, _) =>
            {
                _displayChangeDebounce.Stop();
                UpdateOutputStatus();
            };

            // Reconnect poller: every 5 s try to re-seat the output window when disconnected
            _outputReconnectTimer = new System.Windows.Threading.DispatcherTimer
                { Interval = TimeSpan.FromSeconds(5) };
            _outputReconnectTimer.Tick += (s, _) => UpdateOutputStatus();

            var ver = typeof(MainWindow).Assembly.GetName().Version;
            string versionStr = ver != null 
                ? (ver.Revision > 0 ? $"v{ver.Major}.{ver.Minor}.{ver.Build}.{ver.Revision}" : $"v{ver.Major}.{ver.Minor}.{ver.Build}") 
                : "v1.0.15";
            Title = $"GoPresenter {versionStr}";

            RefreshBranchIndicator();

            _previewBar.ClearPrimaryClicked += BtnClearPrimary_Click;
            _previewBar.LivePrimaryClicked += BtnLivePrimary_Click;
            _previewBar.ClearSecondaryClicked += BtnClearSecondary_Click;
            _previewBar.LiveSecondaryClicked += BtnLiveSecondary_Click;

            Closed += (_, _) =>
            {
                VideoAudioRouting.RestoreProcessPolicies();
                _previewBar.SecondaryWebPreview.Dispose();
                _previewBar.PrimaryWebPreview.Dispose();
                CancelPendingOutput();
                _standbyOutput?.CloseForShutdown();
                _standbyOutput = null;
                SystemEvents.DisplaySettingsChanged -= SystemEvents_DisplaySettingsChanged;
                BlackScreenService.SettingsChanged -= OnGlobalBlackScreenSettingsChanged;
                _displayChangeDebounce.Stop();
                _outputReconnectTimer.Stop();
                UnsubscribeOutputLockEvents();
                UnsubscribeConfidenceLockEvents();
                try { _multiviewWindow?.Close(); } catch { }
                _mediaView?.CloseMusicPlayer();
                _output?.CloseForShutdown();
                _confidenceWindow?.CloseForShutdown();
                // App.OnStartup now sets ShutdownMode to OnExplicitShutdown (so the startup sequence
                // can't be torn down by a transient zero-window gap), so closing the last window no
                // longer ends the app by itself — this is the one place that must do it explicitly.
                Application.Current.Shutdown();
            };

            // Default to Songs section on startup
            Loaded += (_, _) => 
            {
                var defaultTheme = GoPresenter.Repositories.ThemeRepository.GetDefault();
                if (defaultTheme != null)
                {
                    OnThemeOutput(defaultTheme);
                }
                NavigateToSongs();
                // Startup placement is in WPF units, which drift with mixed display scaling — correct it.
                if (!isolatedPreview)
                {
                    PlaceControlWindow();
                    UpdateOutputStatus();
                }

                if (SharedScheduleView != null)
                {
                    // Bring back the running order from the last session.
                    if (!isolatedPreview) SharedScheduleView.RestoreAutoSave();

                    SharedScheduleView.ItemSelected += PreviewScheduleItem;
                    SharedScheduleView.GoLiveRequested += item =>
                    {
                        if (!ReferenceEquals(item, _currentPreviewedScheduleItem)) PreviewScheduleItem(item);
                        BtnLivePrimary_Click(this, new RoutedEventArgs());
                    };

                    // When the user assigns / clears a background on any schedule item, apply it
                    // immediately if that item is the currently live or previewed item.
                    SharedScheduleView.BackgroundChanged += item =>
                    {
                        if (item == null) return;

                        bool isLive      = ReferenceEquals(item, _currentLiveScheduleItem);
                        bool isPreviewed = ReferenceEquals(item, _currentPreviewedScheduleItem);

                        if (isLive)
                            ApplyScheduleItemBackground(item, toLive: true);
                        else if (isPreviewed)
                            ApplyScheduleItemBackground(item, toLive: false);
                    };
                }
            };

            if (!isolatedPreview) SystemEvents.DisplaySettingsChanged += SystemEvents_DisplaySettingsChanged;
            BlackScreenService.SettingsChanged += OnGlobalBlackScreenSettingsChanged;
        }

        /// <summary>Shows a schedule item in its section and loads it into the preview.</summary>
        private void PreviewScheduleItem(ScheduleItem item)
        {
            if (item == null) return;

            _currentPreviewedScheduleItem = item;

            // Apply the item's custom background to the primary preview
            ApplyScheduleItemBackground(item, toLive: false);

            if (item.Item is Song song)
            {
                NavigateToSongs(false);
                _songsView?.SelectSong(song);
                // Ensure primary monitor/preview section updates after selection
                _songsView?.RefreshPreview();
                // Focus the preview slides: arrows step slides, Enter sends the slide live
                FocusAfterLayout(() => _songsView?.FocusPreview());
            }
            else if (item.Item is ScripturePassage passage)
            {
                NavigateToScripture(false);
                _scriptureView?.SelectPassage(passage);
                _scriptureView?.RefreshPreview();
                FocusAfterLayout(() => _scriptureView?.FocusList());
            }
            else if (item.Item is Announcement announcement)
            {
                NavigateToAnnouncements(false);
                _announcementsView?.SelectAnnouncement(announcement);
                // RefreshPreview ensures primary monitor is updated even if
                // SelectAnnouncement was called before the view's Loaded event fired.
                _announcementsView?.RefreshPreview();
                FocusAfterLayout(() => _announcementsView?.FocusList());
            }
            else if (item.Item is MediaItem media)
            {
                if (media.MediaType == "presentation")
                {
                    NavigateToPresentations(false);
                    _presentationsView?.SelectMedia(media);
                    _presentationsView?.RefreshPreview();
                    FocusAfterLayout(() => _presentationsView?.FocusPreview());
                }
                else
                {
                    NavigateToMedia(false);
                    _mediaView?.SelectMedia(media);
                    _mediaView?.RefreshPreview();
                    FocusAfterLayout(() => _mediaView?.FocusList());
                }
            }
        }

        /// <summary>
        /// Runs a focus call once the newly shown view has been laid out. Focusing right away fails
        /// when the schedule has just moved the view on screen, leaving Enter with nowhere to go.
        /// </summary>
        private void FocusAfterLayout(Action focus)
            => Dispatcher.BeginInvoke(focus, System.Windows.Threading.DispatcherPriority.Input);

        private void OnGlobalBlackScreenSettingsChanged()
        {
            Dispatcher.Invoke(() =>
            {
                if (_isBlackout)
                {
                    UpdateSecondaryPreviewBlackout();
                }
            });
        }

        private void SystemEvents_DisplaySettingsChanged(object? sender, System.EventArgs e)
        {
            // Windows fires this while it is still reconfiguring displays.
            // Restart the debounce timer so we only act 2 s after the last event.
            _displayChangeDebounce.Stop();
            _displayChangeDebounce.Start();
        }

        // ── Navigation ────────────────────────────────────────────────────────

        private void BtnSongs_Click(object sender, RoutedEventArgs e)
        {
            NavigateToSongs();
            _songsView?.OpenDropdown(BtnSongs);
        }

        private void BtnScripture_Click(object sender, RoutedEventArgs e)
        {
            NavigateToScripture();
            _scriptureView?.OpenDropdown(BtnScripture);
        }

        private void BtnAnnouncements_Click(object sender, RoutedEventArgs e)
        {
            NavigateToAnnouncements();
            _announcementsView?.OpenDropdown(BtnAnnouncements);
        }

        private void BtnMedia_Click(object sender, RoutedEventArgs e)
        {
            NavigateToMedia();
            _mediaView?.OpenDropdown(BtnMedia);
        }

        private void BtnPresentations_Click(object sender, RoutedEventArgs e)
        {
            NavigateToPresentations();
            _presentationsView?.OpenDropdown(BtnPresentations);
        }

        private void BtnThemes_Click(object sender, RoutedEventArgs e)
        {
            NavigateToThemes();
            _themesView?.OpenDropdown(BtnThemes);
        }

        /// <summary>Opens the settings popup anchored under <paramref name="anchor"/> on the chosen tab;
        /// clicking the same nav button again while it's already open there closes it instead.</summary>
        private void OpenMonitorsPopup(Button anchor, Action selectTab)
        {
            if (MonitorsPopup.IsOpen && MonitorsPopup.PlacementTarget == anchor)
            {
                MonitorsPopup.IsOpen = false;
                return;
            }
            MonitorsPopup.PlacementTarget = anchor;
            selectTab();
            MonitorsPopup.IsOpen = true;
        }

        private void BtnNavMonitors_Click(object sender, RoutedEventArgs e)
        {
            LoadMonitorsIntoPopup();
            OpenMonitorsPopup(BtnNavMonitors, () => BtnTabMonitors_Click(this, new RoutedEventArgs()));
        }

        private void BtnNavMultiview_Click(object sender, RoutedEventArgs e) => OpenMultiview();

        private void BtnServiceHealth_Click(object sender, RoutedEventArgs e)
        {
            new ServiceHealthWindow(() => OutputStatusText.Text + "\n" + _output.GetQualityReport(),
                () => !_isSecondaryCleared && !string.IsNullOrEmpty(_secondaryFullContent),
                () => _mediaView?.MusicAudioReport ?? "Music: not initialized") { Owner = this }.ShowDialog();
        }

        private void BtnNavBlackScreen_Click(object sender, RoutedEventArgs e)
        {
            OpenMonitorsPopup(BtnNavBlackScreen, () => BtnTabBlackScreen_Click(this, new RoutedEventArgs()));
        }

        private void BtnNavAccount_Click(object sender, RoutedEventArgs e)
        {
            OpenMonitorsPopup(BtnNavAccount, () => BtnTabOrganization_Click(this, new RoutedEventArgs()));
        }

        public void NavigateToSection(string section)
        {
            switch (section.ToLowerInvariant())
            {
                case "songs":
                    NavigateToSongs();
                    break;
                case "scripture":
                    NavigateToScripture();
                    break;
                case "announcements":
                    NavigateToAnnouncements();
                    break;
                case "media":
                    NavigateToMedia();
                    break;
                case "presentations":
                case "ppt":
                    NavigateToPresentations();
                    break;
                case "themes":
                    NavigateToThemes();
                    break;
            }
        }

        private void UpdateHeaderNavButtons(string activeSection)
        {
            BtnSongs.Visibility         = activeSection == "Songs" ? Visibility.Visible : Visibility.Collapsed;
            BtnScripture.Visibility     = activeSection == "Scripture" ? Visibility.Visible : Visibility.Collapsed;
            BtnAnnouncements.Visibility = activeSection == "Announcements" ? Visibility.Visible : Visibility.Collapsed;
            BtnMedia.Visibility         = activeSection == "Media" ? Visibility.Visible : Visibility.Collapsed;
            BtnPresentations.Visibility = activeSection == "Presentations" ? Visibility.Visible : Visibility.Collapsed;
            BtnThemes.Visibility        = activeSection == "Themes" ? Visibility.Visible : Visibility.Collapsed;

            // Options Bar Panels
            if (OptionsSongsPanel != null) OptionsSongsPanel.Visibility                 = activeSection == "Songs" ? Visibility.Visible : Visibility.Collapsed;
            if (OptionsScripturePanel != null) OptionsScripturePanel.Visibility         = activeSection == "Scripture" ? Visibility.Visible : Visibility.Collapsed;
            if (OptionsAnnouncementsPanel != null) OptionsAnnouncementsPanel.Visibility = activeSection == "Announcements" ? Visibility.Visible : Visibility.Collapsed;
            if (OptionsMediaPanel != null) OptionsMediaPanel.Visibility                 = activeSection == "Media" ? Visibility.Visible : Visibility.Collapsed;
            if (OptionsPresentationsPanel != null) OptionsPresentationsPanel.Visibility = activeSection == "Presentations" ? Visibility.Visible : Visibility.Collapsed;
            if (OptionsThemesPanel != null) OptionsThemesPanel.Visibility               = activeSection == "Themes" ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateGlobalPanels()
        {
            if (MainContentArea.Content is IViewProvider previewView)
            {
                GlobalPreviewContainer.Content = previewView.PreviewPanel;
            }
            if (_currentLiveView != null)
            {
                GlobalLiveContainer.Content = _currentLiveView.LivePanel;
            }
        }

        private void AttachPreviewBar(ContentControl? container)
        {
            if (container == null) return;
            if (_previewBar.Parent is ContentControl oldParent)
            {
                oldParent.Content = null;
            }
            container.Content = _previewBar;
        }

        private void AttachScheduleView(ContentControl? container)
        {
            if (container == null) return;
            if (SharedScheduleView.Parent is ContentControl oldParent)
            {
                oldParent.Content = null;
            }
            container.Content = SharedScheduleView;
        }

        public void NavigateToSongs(bool refreshPreview = true)
        {
            if (_songsView == null)
            {
                _songsView = new SongsView();
                _songsView.SendToOutputRequested  += (text, color, size, refText, refColor, refSize) => { SetLiveTextOwner(_songsView); OnSendToOutput(text, color, size, refText, refColor, refSize); };
                _songsView.PreviewNextRequested   += (text, color, size, refText, refColor, refSize) => OnPreviewNext(text, color, size, refText, refColor, refSize);
                _songsView.ItemWentLive += (item) => {
                    _currentLiveView = _songsView;
                    UpdateGlobalPanels();
                    AdvanceScheduleIfLive(item);
                };
                _songsView.SelectionStateChanged  += hasSelection =>
                {
                    OptSongsAddToSchedule.IsEnabled = hasSelection;
                    OptSongsEdit.IsEnabled = hasSelection;
                    OptSongsDelete.IsEnabled = hasSelection;
                };
            }

            AttachPreviewBar(GlobalPreviewBarContainer);
            if (_songsView.FindName("ScheduleContainer") is ContentControl c) AttachScheduleView(c);
            MainContentArea.Content = _songsView;
            UpdateGlobalPanels();
            if (refreshPreview) _songsView.RefreshPreview();
            UpdateHeaderNavButtons("Songs");
        }

        public void NavigateToScripture(bool refreshPreview = true)
        {
            if (_scriptureView == null)
            {
                _scriptureView = new ScriptureView();
                _scriptureView.SendToOutputRequested += (text, color, size, refText, refColor, refSize) => { SetLiveTextOwner(_scriptureView); OnSendToOutput(text, color, size, refText, refColor, refSize); };
                _scriptureView.PreviewNextOutputRequested += (text, color, size, refText, refColor, refSize) => OnPreviewNext(text, color, size, refText, refColor, refSize);
                _scriptureView.ItemWentLive += (item) => {
                    _currentLiveView = _scriptureView;
                    UpdateGlobalPanels();
                    AdvanceScheduleIfLive(item);
                };
                _scriptureView.SelectionStateChanged += hasSelection =>
                {
                    OptScriptureAddToSchedule.IsEnabled = hasSelection;
                };

                if (OptScriptureTranslation.Items.Count == 0)
                {
                    foreach (var t in _scriptureView.GetAvailableTranslations())
                        OptScriptureTranslation.Items.Add(t);
                    OptScriptureTranslation.SelectedIndex = 0;
                }
            }

            AttachPreviewBar(GlobalPreviewBarContainer);
            if (_scriptureView.FindName("ScheduleContainer") is ContentControl c) AttachScheduleView(c);
            MainContentArea.Content = _scriptureView;
            UpdateGlobalPanels();
            if (refreshPreview) _scriptureView.RefreshPreview();
            UpdateHeaderNavButtons("Scripture");
        }

        public void NavigateToAnnouncements(bool refreshPreview = true)
        {
            if (_announcementsView == null)
            {
                _announcementsView = new AnnouncementsView();
                _announcementsView.SendToOutputRequested += OnAnnouncementOutput;
                _announcementsView.PreviewOutputRequested += OnAnnouncementPreview;
                _announcementsView.ItemWentLive += (item) => {
                    _currentLiveView = _announcementsView;
                    UpdateGlobalPanels();
                    AdvanceScheduleIfLive(item);
                };
                _announcementsView.SelectionStateChanged += hasSelection =>
                {
                    OptAnnouncementsAddToSchedule.IsEnabled = hasSelection;
                    OptAnnouncementsEdit.IsEnabled = hasSelection;
                    OptAnnouncementsDelete.IsEnabled = hasSelection;
                };
            }

            AttachPreviewBar(GlobalPreviewBarContainer);
            if (_announcementsView.FindName("ScheduleContainer") is ContentControl c2) AttachScheduleView(c2);
            MainContentArea.Content = _announcementsView;
            UpdateGlobalPanels();
            if (refreshPreview) _announcementsView.RefreshPreview();
            UpdateHeaderNavButtons("Announcements");
        }

        public void NavigateToMedia(bool refreshPreview = true)
        {
            if (_mediaView == null)
            {
                _mediaView = new MediaView();
                _mediaView.MusicDeckOpened += RegisterSpotifyDeck;
                _mediaView.SendToOutputRequested += OnMediaOutput;
                _mediaView.PreviewOutputRequested += OnMediaPreview;
                _mediaView.QueueToMultiviewRequested += QueueMediaOnMultiview;
                _mediaView.MediaDeleted += item => _multiviewWindow?.RemoveItem(item);
                _mediaView.ItemWentLive += (item) => {
                    _currentLiveView = _mediaView;
                    UpdateGlobalPanels();
                    AdvanceScheduleIfLive(item);
                };
                _mediaView.PlayVideoRequested += OnMediaPlay;
                _mediaView.PauseVideoRequested += OnMediaPause;
                _mediaView.RewindVideoRequested += OnMediaRewind;
                _mediaView.ForwardVideoRequested += OnMediaForward;
                _mediaView.PlaySecondaryVideoRequested += OnMediaPlaySecondary;
                _mediaView.PauseSecondaryVideoRequested += OnMediaPauseSecondary;
                _mediaView.RewindSecondaryVideoRequested += OnMediaRewindSecondary;
                _mediaView.ForwardSecondaryVideoRequested += OnMediaForwardSecondary;
                _mediaView.SelectionStateChanged += hasSelection =>
                {
                    OptMediaAddToSchedule.IsEnabled = hasSelection;
                    OptMediaEdit.IsEnabled = hasSelection;
                    OptMediaDelete.IsEnabled = hasSelection;
                };
                
                // Progress + loop wiring
                _mediaView.PrimarySeekRequested   += pct => OnMediaSeekPrimary(pct);
                _mediaView.SecondarySeekRequested += pct => OnMediaSeekSecondary(pct);
                _mediaView.PrimaryLoopChanged     += _ => { /* primary loop is polled via IsPrimaryLoopEnabled */ };
                _mediaView.SecondaryLoopChanged   += loopOn => _output.LoopEnabled = loopOn;
                
                // Start the progress poll timer
                _mediaProgressTimer.Start();
            }

            AttachPreviewBar(GlobalPreviewBarContainer);
            if (_mediaView.FindName("ScheduleContainer") is ContentControl c) AttachScheduleView(c);
            MainContentArea.Content = _mediaView;
            UpdateGlobalPanels();
            _mediaView.RefreshPreview();
            UpdateHeaderNavButtons("Media");
        }

        public void NavigateToThemes()
        {
            if (_themesView == null)
            {
                _themesView = new ThemesView();
                _themesView.ThemeSelectedForOutput += OnThemeOutput;
                _themesView.SelectionStateChanged += theme =>
                {
                    OptThemesDelete.IsEnabled = theme != null;
                    OptThemesSetDefault.IsEnabled = theme != null && !theme.IsDefault;
                    OptThemesApply.IsEnabled = theme != null;
                };
            }

            AttachPreviewBar(GlobalPreviewBarContainer);
            if (_themesView.FindName("ScheduleContainer") is ContentControl c) AttachScheduleView(c);
            MainContentArea.Content = _themesView;
            UpdateGlobalPanels();
            UpdateHeaderNavButtons("Themes");
        }

        public void NavigateToPresentations(bool refreshPreview = true)
        {
            if (_presentationsView == null)
            {
                _presentationsView = new PresentationsView();
                _presentationsView.SendToOutputRequested += OnPresentationOutput;
                _presentationsView.PreviewOutputRequested += OnPresentationPreview;
                _presentationsView.ItemWentLive += (item) => {
                    _currentLiveView = _presentationsView;
                    UpdateGlobalPanels();
                    AdvanceScheduleIfLive(item);
                };
                _presentationsView.SelectionStateChanged += hasSelection =>
                {
                    OptPresentationsAddToSchedule.IsEnabled = hasSelection;
                    OptPresentationsEdit.IsEnabled = hasSelection;
                    OptPresentationsDelete.IsEnabled = hasSelection;
                };
            }

            AttachPreviewBar(GlobalPreviewBarContainer);
            if (_presentationsView.FindName("ScheduleContainer") is ContentControl c) AttachScheduleView(c);
            MainContentArea.Content = _presentationsView;
            UpdateGlobalPanels();
            if (refreshPreview) _presentationsView.RefreshPreview();
            UpdateHeaderNavButtons("Presentations");
        }

        // ── Navigation Bar Handlers ───────────────────────────────────────────

        private void OptSongsAddToSchedule_Click(object sender, RoutedEventArgs e)
        {
            if (_songsView?.SelectedSong != null)
                SharedScheduleView.AddItem(new ScheduleItem(_songsView.SelectedSong));
        }

        private void OptScriptureAddToSchedule_Click(object sender, RoutedEventArgs e)
        {
            if (_scriptureView?.SelectedPassage != null)
                SharedScheduleView.AddItem(new ScheduleItem(_scriptureView.SelectedPassage));
        }

        private void OptAnnouncementsAddToSchedule_Click(object sender, RoutedEventArgs e)
        {
            if (_announcementsView?.SelectedAnnouncement != null)
                SharedScheduleView.AddItem(new ScheduleItem(_announcementsView.SelectedAnnouncement));
        }

        private void OptMediaAddToSchedule_Click(object sender, RoutedEventArgs e)
        {
            if (_mediaView?.SelectedMedia != null)
                SharedScheduleView.AddItem(new ScheduleItem(_mediaView.SelectedMedia));
        }

        private void OptPresentationsAddToSchedule_Click(object sender, RoutedEventArgs e)
        {
            if (_presentationsView?.SelectedMedia != null)
                SharedScheduleView.AddItem(new ScheduleItem(_presentationsView.SelectedMedia));
        }

        // ── Options Bar Handlers ──────────────────────────────────────────────

        // Songs Options
        private void OptSongsAdd_Click(object sender, RoutedEventArgs e) => _songsView?.AddSong();
        private void OptSongsEdit_Click(object sender, RoutedEventArgs e) => _songsView?.EditSong();
        private void OptSongsDelete_Click(object sender, RoutedEventArgs e) => _songsView?.DeleteSong();
        private void OptSongsFontSize_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (OptSongsFontSize?.SelectedItem is ComboBoxItem item && double.TryParse(item.Tag?.ToString() ?? item.Content?.ToString(), out double size))
            {
                _songsView?.SetFontSize(size);
            }
        }
        private void OptSongsFontColor_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (OptSongsFontColor?.SelectedItem is ComboBoxItem item && item.Tag is string hex)
            {
                _songsView?.SetFontColor(hex);
            }
        }
        private void OptSongsReferenceColor_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (OptSongsReferenceColor?.SelectedItem is ComboBoxItem item && item.Tag is string hex)
            {
                _songsView?.SetReferenceColor(hex);
            }
        }
        private void OptSongsReferenceFontSize_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (OptSongsReferenceFontSize?.SelectedItem is ComboBoxItem item && double.TryParse(item.Tag?.ToString() ?? item.Content?.ToString(), out double size))
            {
                _songsView?.SetReferenceFontSize(size);
            }
        }

        // Scripture Options
        private void OptScriptureTranslation_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (OptScriptureTranslation?.SelectedItem is string translation)
            {
                _scriptureView?.SetTranslation(translation);
            }
        }
        private void OptScriptureFontSize_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (OptScriptureFontSize?.SelectedItem is ComboBoxItem item && double.TryParse(item.Tag?.ToString() ?? item.Content?.ToString(), out double size))
            {
                _scriptureView?.SetFontSize(size);
            }
        }
        private void OptScriptureFontColor_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (OptScriptureFontColor?.SelectedItem is ComboBoxItem item && item.Tag is string hex)
            {
                _scriptureView?.SetFontColor(hex);
            }
        }
        private void OptScriptureReferenceColor_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (OptScriptureReferenceColor?.SelectedItem is ComboBoxItem item && item.Tag is string hex)
            {
                _scriptureView?.SetReferenceColor(hex);
            }
        }
        private void OptScriptureReferenceFontSize_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (OptScriptureReferenceFontSize?.SelectedItem is ComboBoxItem item && double.TryParse(item.Tag?.ToString() ?? item.Content?.ToString(), out double size))
            {
                _scriptureView?.SetReferenceFontSize(size);
            }
        }

        // Announcements Options
        private void OptAnnouncementsAdd_Click(object sender, RoutedEventArgs e) => _announcementsView?.AddAnnouncement();
        private void OptAnnouncementsEdit_Click(object sender, RoutedEventArgs e) => _announcementsView?.EditAnnouncement();
        private void OptAnnouncementsDelete_Click(object sender, RoutedEventArgs e) => _announcementsView?.DeleteAnnouncement();

        // Media Options
        private void OptMediaAdd_Click(object sender, RoutedEventArgs e) => _mediaView?.AddMedia();
        private void OptMediaEdit_Click(object sender, RoutedEventArgs e) => _mediaView?.EditMedia();
        private void OptMediaDelete_Click(object sender, RoutedEventArgs e) => _mediaView?.DeleteMedia();

        private void OptMediaMultiview_Click(object sender, RoutedEventArgs e) => OpenMultiview();

        /// <summary>
        /// Opens the muted six-up picker, or brings an existing one forward. The link set is
        /// refreshed only when the library really changed, so paging state is preserved.
        /// </summary>
        private void VideoAudio_Click(object sender, RoutedEventArgs e) => new VideoAudioWindow { Owner=this }.ShowDialog();
        private void ConsoleScale_Click(object sender, RoutedEventArgs e)
        {
            var button = (Button)sender;
            var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (int percent in ConsoleAppearance.ScaleOptions)
            {
                var item = new MenuItem { Header = $"{percent}%", IsCheckable = true, IsChecked = percent == ConsoleAppearance.ScalePercent };
                item.Click += (_, _) =>
                {
                    ConsoleAppearance.SetScale(percent);
                    GoPresenter.Repositories.SettingsRepository.SetValue("OperatorScale", percent.ToString());
                };
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        }
        private void OpenMultiview()
        {
            var links = GoPresenter.Repositories.MediaRepository.GetAll()
                .Where(m => m.MediaType == "link" || m.MediaType == "video")
                .OrderBy(m => m.Label, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            if (_multiviewWindow != null)
            {
                _multiviewWindow.RefreshLibrary(links);

                _multiviewWindow.BringToFront();
                ApplyLiveToMultiview();
                return;
            }

            var window = new MultiviewSession(links, Dispatcher, new System.Windows.Interop.WindowInteropHelper(this).Handle);
            window.SpotifyRequested += ToggleSpotifyFromMultiview;
            window.VideoAudioRequested += ()=>VideoAudio_Click(this,new RoutedEventArgs());
            window.LiveRequested += (item, startSeconds, startPaused) =>
            {
                window.SetTransitionPending(item.Label);
                _ = SwitchMultiviewOutputAsync(window, item, startSeconds, startPaused);
            };
            window.LivePlaybackSyncRequested += (item, positionSeconds, play) =>
            {
                _playbackCoordinator.Synchronize(item.FilePath, positionSeconds, play);
            };
            window.Failed += exception => AppLog.Write("multiview", "Preview operation failed.", exception);
            window.Closed += () =>
            {
                if (ReferenceEquals(_multiviewWindow, window))
                {
                    CancelPendingOutput();
                    _multiviewWindow = null;
                }
            };

            _multiviewWindow = window;
            window.BringToFront();
            ApplyLiveToMultiview();
        }

        private void ApplyLiveToMultiview()
        {
            var live = _secondaryFullContent;
            if (live != null && live.StartsWith("MEDIA:", StringComparison.OrdinalIgnoreCase))
                _multiviewWindow?.SetLive(live.Substring(6));
            RefreshSpotifyStatus();
        }

        private void RegisterSpotifyDeck(MusicDeckWindow deck)
        {
            deck.LyricsLiveRequested += () => StartSpotifyLive(deck);
            deck.LyricsReturnRequested += () =>
            {
                if (ReferenceEquals(_spotifyLiveDeck, deck)) StopSpotifyLive();
            };
            deck.SpotifyStateChanged += RefreshSpotifyStatus;
            deck.Closed += (_, _) => RefreshSpotifyStatus();
        }

        private void ToggleSpotifyFromMultiview()
        {
            if (_spotifyLiveDeck != null)
            {
                StopSpotifyLive();
                return;
            }

            if (_mediaView?.MusicDeck is { SpotifyReady: true } deck)
            {
                StartSpotifyLive(deck);
                return;
            }

            if (_mediaView == null) NavigateToMedia(refreshPreview: false);
            _mediaView?.OpenMusicDeck();
            _mediaView?.MusicDeck?.OpenSpotifyTab();
            _mediaView?.MusicDeck?.ShowSpotifyMessage("Open Lyrics in Spotify, then choose Lyrics Go Live.");
        }

        private void StartSpotifyLive(MusicDeckWindow deck)
        {
            if (!deck.SpotifyReady || _spotifyLiveDeck != null) return;
            var layout = ResolveSavedMonitorLayout(DisplayService.GetDisplays());
            if (layout.Output is not { } display)
            {
                deck.ShowSpotifyMessage("Connect and assign a secondary monitor in GoPresenter before going live.");
                _multiviewWindow?.ReportTransitionFailure("Assign a secondary monitor in GoPresenter");
                return;
            }
            if (_isBlackout)
            {
                deck.ShowSpotifyMessage("Resume the secondary monitor from Blackout, then choose Lyrics Go Live.");
                _multiviewWindow?.ReportTransitionFailure("Resume the secondary monitor from Blackout first");
                return;
            }

            CancelPendingOutput();
            // Keep the normal output behind the presenter instead of reordering two topmost
            // windows on each display refresh.
            ShowFullScreen(_output, display.PixelBounds, topmost: false);
            KeepSpotifyDeckOnOperatorScreen(deck, layout.Control, display);
            if (!deck.ShowSpotifyOnTv(display.PixelBounds))
            {
                _output.Topmost = true;
                deck.ReturnSpotifyToDeck();
                deck.ShowSpotifyMessage("Could not place Spotify on the secondary monitor.");
                _multiviewWindow?.ReportTransitionFailure("Could not place Spotify on the secondary monitor");
                return;
            }

            ClearSecondaryOutput(clearFeed: true);
            _spotifyLiveDeck = deck;
            _spotifyLiveDisplay = display;
            TbSecondaryPreviewContent.Text = "SPOTIFY LYRICS · LIVE";
            TbSecondaryPreviewContent.Foreground = Brushes.White;
            OutputStatusText.Text = $"Spotify Lyrics (Screen {display.Number})";
            RefreshSpotifyStatus();
        }

        private static void KeepSpotifyDeckOnOperatorScreen(MusicDeckWindow deck, DisplayInfo? control, DisplayInfo output)
        {
            if (control == null) return;
            var bounds = DisplayService.GetWindowBounds(deck);
            if (!bounds.IsEmpty && bounds.IntersectsWith(output.PixelBounds))
                DisplayService.MoveToDisplay(deck, control, force: true);
        }

        private void StopSpotifyLive()
        {
            if (_spotifyLiveDeck is not { } deck) return;
            _spotifyLiveDeck = null;
            _spotifyLiveDisplay = null;
            deck.ReturnSpotifyToDeck();
            if (_output.IsVisible) _output.Topmost = true;
            TbSecondaryPreviewContent.Text = "";
            if (OutputStatusText.Text.StartsWith("Spotify Lyrics", StringComparison.Ordinal))
                OutputStatusText.Text = _output.IsVisible ? "Live output ready" : "No second screen";
            RefreshSpotifyStatus();
        }

        private void RefreshSpotifyStatus()
        {
            bool live = _spotifyLiveDeck != null;
            _multiviewWindow?.SetSpotifyState(live, _mediaView?.MusicDeck?.SpotifyReady == true);
        }

        private void CancelPendingOutput()
        {
            _outputSwitchCancellation?.Cancel();
            if (_pendingOutput == null) return;
            LiveOutputTransition.Reset(_output);
            _output.SetPlaybackMuted(false);
            var pending = _pendingOutput;
            _pendingOutput = null;
            KeepStandbyOutput(pending);
        }

        private void KeepStandbyOutput(OutputWindow window)
        {
            if (_standbyOutput != null && !ReferenceEquals(_standbyOutput, window))
                _standbyOutput.CloseForShutdown();
            window.PauseForStandby();
            _standbyOutput = window;
        }

        private async Task SwitchMultiviewOutputAsync(MultiviewSession window, MediaItem item, double seconds, bool paused)
        {
            CancelPendingOutput();
            if (!_output.IsVisible)
            {
                window.ReportTransitionFailure("Connect an audience screen to go live");
                return;
            }

            using var cancellation = new CancellationTokenSource();
            _outputSwitchCancellation = cancellation;
            var outgoing = _output;
            var incoming = _standbyOutput ?? new OutputWindow();
            _standbyOutput = null;
            incoming.LoopEnabled = outgoing.LoopEnabled;
            _pendingOutput = incoming;
            try
            {
                incoming.SetPlaybackMuted(true);
                var topLeft = outgoing.PointToScreen(new Point());
                var bottomRight = outgoing.PointToScreen(new Point(outgoing.ActualWidth, outgoing.ActualHeight));
                LiveOutputTransition.PlaceBehind(incoming, outgoing, new Rect(topLeft, bottomRight));
                var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                incoming.WaitForMediaReady(item.FilePath, paused, value => ready.TrySetResult(value));
                incoming.PlayVideo(item.FilePath, seconds, paused);
                if (!await ready.Task.WaitAsync(cancellation.Token))
                    throw new InvalidOperationException("The incoming video did not become ready.");

                var latest = await window.GetPlaybackStateAsync(item.FilePath, cancellation.Token);
                if (latest.HasValue && (Math.Abs(latest.Value.Position - incoming.PlaybackSeconds) > 1 || latest.Value.Paused != paused))
                {
                    var aligned = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    incoming.WaitForMediaReady(item.FilePath, latest.Value.Paused, value => aligned.TrySetResult(value));
                    if (MultiviewWindow.IsWebItem(item))
                        incoming.SyncWebPlayback(latest.Value.Position, !latest.Value.Paused);
                    else
                        incoming.SyncLocalPlayback(latest.Value.Position, !latest.Value.Paused);
                    if (!await aligned.Task.WaitAsync(cancellation.Token))
                        throw new InvalidOperationException("The incoming video could not synchronize with its preview.");
                }

                cancellation.Token.ThrowIfCancellationRequested();
                if (!outgoing.IsVisible) throw new InvalidOperationException("The audience screen disconnected.");
                StopSpotifyLive();
                outgoing.SetPlaybackMuted(true);
                incoming.SetPlaybackMuted(false);
                await LiveOutputTransition.RevealAsync(outgoing, incoming, cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                UnsubscribeOutputLockEvents();
                _output = incoming;
                _pendingOutput = null;
                SubscribeOutputLockEvents();
                LiveOutputTransition.PlaceBehind(outgoing, incoming, new Rect(topLeft, bottomRight));
                KeepStandbyOutput(outgoing);
                OnMediaOutput(item.FilePath, seconds, paused, true);
                window.SetLive(item.FilePath);
                _currentLiveView = _mediaView;
                UpdateGlobalPanels();
                AdvanceScheduleIfLive(item);
            }
            catch (OperationCanceledException) { }
            catch (Exception exception)
            {
                AppLog.Write("output", "Multiview output handoff failed; previous output retained.", exception);
                window.ReportTransitionFailure("Could not switch video; previous output continues");
            }
            finally
            {
                if (ReferenceEquals(_pendingOutput, incoming) && ReferenceEquals(_outputSwitchCancellation, cancellation))
                {
                    LiveOutputTransition.Reset(outgoing);
                    outgoing.SetPlaybackMuted(false);
                    _pendingOutput = null;
                    KeepStandbyOutput(incoming);
                }
                if (ReferenceEquals(_outputSwitchCancellation, cancellation))
                    _outputSwitchCancellation = null;
            }
        }

        /// <summary>
        /// Right-click → Queue on Multiview from the Media view: opens or activates the picker
        /// and jumps to that video's tile. Links play in the embedded browser; local videos use
        /// the native media preview. Other media types cannot be shown in Multiview.
        /// </summary>
        private void QueueMediaOnMultiview(MediaItem item)
        {
            bool isWebLink = item.MediaType == "link"
                          && (item.FilePath.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                              || item.FilePath.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
            bool isLocalVideo = item.MediaType == "video" && File.Exists(item.FilePath);

            if (!isWebLink && !isLocalVideo)
            {
                MessageBox.Show(
                    "Only videos (local files or web addresses) can be shown in Multiview.\n\n" +
                    "Pictures, audio and live feeds stay in the Media view.",
                    "Queue on Multiview", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // Defer until the context menu has closed; otherwise the main window takes focus
            // back when the menu dismisses and the picker stays behind it.
            Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background,
                new Action(() =>
                {
                    if (_multiviewWindow == null)
                        OpenMultiview();

                    _multiviewWindow?.QueueItem(item);
                }));
        }
        private void OptMediaOverlay_Click(object sender, RoutedEventArgs e)
        {
            OverlayTextPopup.PlacementTarget = OptMediaOverlay;
            OverlayTextPopup.IsOpen = !OverlayTextPopup.IsOpen;
        }
        private void OptMediaTextPosition_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (OptMediaTextPosition?.SelectedItem is ComboBoxItem item)
            {
                var position = item.Content.ToString();
                var align = position switch
                {
                    "Top"    => VerticalAlignment.Top,
                    "Bottom" => VerticalAlignment.Bottom,
                    _        => VerticalAlignment.Bottom
                };
                _output?.SetTextAlignment(align);
            }
        }
        private void ChkScrollOverlay_Changed(object sender, RoutedEventArgs e)
        {
            bool scroll = ChkScrollOverlay?.IsChecked == true;
            if (_output != null) _output.ScrollModeActive = scroll;
        }
        private void BtnApplyOverlay_Click(object sender, RoutedEventArgs e)
        {
            var text = TxtOverlayText.Text?.Trim() ?? "";
            bool scroll = ChkScrollOverlay?.IsChecked == true;

            if (string.IsNullOrEmpty(text))
            {
                _output?.ClearOverlay();
            }
            else
            {
                if (!scroll)
                {
                    // Apply position alignment first (only relevant in static mode)
                    if (OptMediaTextPosition?.SelectedItem is ComboBoxItem posItem)
                    {
                        var pos = posItem.Content.ToString();
                        var align = pos switch { "Top" => VerticalAlignment.Top, "Bottom" => VerticalAlignment.Bottom, _ => VerticalAlignment.Bottom };
                        _output?.SetTextAlignment(align);
                    }
                }
                _output?.SetOverlayStyle(true);
                _output?.ShowOverlayText(text);
            }
            OverlayTextPopup.IsOpen = false;
        }
        private void BtnClearOverlay_Click(object sender, RoutedEventArgs e)
        {
            TxtOverlayText.Text = "";
            _output?.ClearOverlay();
            OverlayTextPopup.IsOpen = false;
        }
        private void BtnCloseOverlayPopup_Click(object sender, RoutedEventArgs e)
        {
            OverlayTextPopup.IsOpen = false;
        }

        // Presentations (PPT) Options
        private void OptPresentationsAdd_Click(object sender, RoutedEventArgs e) => _presentationsView?.AddPresentation();
        private void OptPresentationsEdit_Click(object sender, RoutedEventArgs e) => _presentationsView?.EditPresentation();
        private void OptPresentationsDelete_Click(object sender, RoutedEventArgs e) => _presentationsView?.DeletePresentation();

        // Themes Options
        private void OptThemesUpload_Click(object sender, RoutedEventArgs e) => _themesView?.UploadImage();
        private void OptThemesDelete_Click(object sender, RoutedEventArgs e) => _themesView?.DeleteTheme();
        private void OptThemesSetDefault_Click(object sender, RoutedEventArgs e) => _themesView?.SetDefaultTheme();
        private void OptThemesApply_Click(object sender, RoutedEventArgs e) => _themesView?.ApplyTheme();

        // ── Monitor roles ─────────────────────────────────────────────────────

        private const string MonitorDisabled = "NONE";

        /// <summary>A saved monitor choice: "" = Auto, "NONE" = disabled, otherwise a device name plus its stable path.</summary>
        private readonly record struct MonitorSetting(string Name, string Path)
        {
            public bool IsAuto     => Name == "";
            public bool IsDisabled => Name == MonitorDisabled;
            public static MonitorSetting From(ScreenModel? m) => new(m?.DeviceName ?? "", m?.DevicePath ?? "");
        }

        private static MonitorSetting LoadMonitorSetting(string role) => new(
            GoPresenter.Repositories.SettingsRepository.GetValue($"{role}MonitorName") ?? "",
            GoPresenter.Repositories.SettingsRepository.GetValue($"{role}MonitorPath") ?? "");

        private static void SaveMonitorSetting(string role, MonitorSetting setting)
        {
            GoPresenter.Repositories.SettingsRepository.SetValue($"{role}MonitorName", setting.Name);
            GoPresenter.Repositories.SettingsRepository.SetValue($"{role}MonitorPath", setting.Path);
        }

        /// <summary>
        /// Settings saved before monitor paths existed only hold \\.\DISPLAYn; once that screen is found,
        /// remember its stable path so a later renumbering can't send output to the wrong screen.
        /// </summary>
        private static void RememberMonitorPath(string role, MonitorSetting setting, DisplayInfo? display)
        {
            if (setting.IsAuto || setting.IsDisabled || setting.Path != "" || display == null || display.DevicePath == "") return;
            if (display.DeviceName == setting.Name)
                SaveMonitorSetting(role, new MonitorSetting(setting.Name, display.DevicePath));
        }

        /// <summary>Where each role ends up on the connected displays, and why a role has no screen.</summary>
        private sealed record MonitorLayout(
            DisplayInfo? Control, DisplayInfo? Output, DisplayInfo? Confidence,
            string OutputStatus, bool OutputMayReconnect, string? ConfidenceIssue, string? Conflict);

        /// <summary>
        /// Resolves the saved choices against the connected displays. The audience output and the
        /// confidence monitor are full-screen and always on top, so neither may land on the control
        /// screen (it would cover GoPresenter) and they may not share one (the audience would see the
        /// stage display); such a role is left off and reported as a conflict.
        /// </summary>
        private static MonitorLayout ResolveMonitorLayout(
            IReadOnlyList<DisplayInfo> displays, MonitorSetting control, MonitorSetting output, MonitorSetting confidence)
        {
            var ctrl = (control.IsAuto || control.IsDisabled ? null : DisplayService.Find(displays, control.Name, control.Path))
                       ?? displays.FirstOrDefault(d => d.IsPrimary) ?? displays.FirstOrDefault();

            // "" used to be offered as "Auto" for the stage display but never showed it — it means off.
            bool confidenceOff = confidence.IsAuto || confidence.IsDisabled;
            var conf = confidenceOff ? null : DisplayService.Find(displays, confidence.Name, confidence.Path);

            DisplayInfo? outp = null;
            string outputStatus = "Disabled";
            bool mayReconnect = false;
            string? conflict = null;
            if (!output.IsDisabled)
            {
                outp = output.IsAuto
                    ? displays.FirstOrDefault(d => d != ctrl && d != conf)
                    : DisplayService.Find(displays, output.Name, output.Path);

                if (outp == null)
                {
                    outputStatus = output.IsAuto ? "No second screen" : "Disconnected";
                    mayReconnect = true;
                }
                else if (outp == ctrl)
                {
                    conflict = $"The audience output is set to Screen {outp.Number}, the control screen — the full-screen output would cover GoPresenter.";
                    outputStatus = "Same screen as control";
                    outp = null;
                }
            }

            string? confidenceIssue = null;
            if (!confidenceOff)
            {
                if (conf == null)
                {
                    confidenceIssue = "not connected";
                }
                else if (conf == ctrl)
                {
                    conflict ??= $"The confidence monitor is set to Screen {conf.Number}, the control screen — it would cover GoPresenter.";
                    confidenceIssue = "same screen as the control window";
                    conf = null;
                }
                else if (conf == outp)
                {
                    conflict ??= $"The confidence monitor and the audience output are both on Screen {conf.Number} — the audience would see the stage display.";
                    confidenceIssue = "same screen as the audience output";
                    conf = null;
                }
            }

            return new MonitorLayout(ctrl, outp, conf, outputStatus, mayReconnect, confidenceIssue, conflict);
        }

        private MonitorLayout ResolveSavedMonitorLayout(IReadOnlyList<DisplayInfo> displays) =>
            ResolveMonitorLayout(displays, LoadMonitorSetting("Control"), LoadMonitorSetting("Output"), LoadMonitorSetting("Confidence"));

        // ── Monitors popup ────────────────────────────────────────────────────

        private readonly List<IdentifyWindow> _identifyWindows = new();

        private void LoadMonitorsIntoPopup()
        {
            var displays = DisplayService.GetDisplays();

            List<ScreenModel> DisplayModels() => displays.Select(d => new ScreenModel
            {
                DeviceName  = d.DeviceName,
                DevicePath  = d.DevicePath,
                DisplayName = d.Label,
                IsPrimary   = d.IsPrimary,
                Width       = d.PixelBounds.Width,
                Height      = d.PixelBounds.Height
            }).ToList();

            var controlModels = DisplayModels();
            controlModels.Insert(0, new ScreenModel { DisplayName = "Auto (Main display)" });

            var outputModels = DisplayModels();
            outputModels.Insert(0, new ScreenModel { DisplayName = "Auto (first screen not used for control or stage)" });
            outputModels.Add(new ScreenModel { DeviceName = MonitorDisabled, DisplayName = "Disabled (No Live Output)" });

            // No Auto here: the stage display only appears on a screen chosen for it.
            var confidenceModels = DisplayModels();
            confidenceModels.Insert(0, new ScreenModel { DeviceName = MonitorDisabled, DisplayName = "Disabled (No Confidence Monitor)" });

            var selectedControl    = SelectSavedMonitor(controlModels, "Control", displays);
            var selectedOutput     = SelectSavedMonitor(outputModels, "Output", displays);
            var selectedConfidence = SelectSavedMonitor(confidenceModels, "Confidence", displays);

            CbPopupPrimary.ItemsSource    = controlModels;
            CbPopupSecondary.ItemsSource  = outputModels;
            CbPopupConfidence.ItemsSource = confidenceModels;
            CbPopupPrimary.SelectedItem    = selectedControl;
            CbPopupSecondary.SelectedItem  = selectedOutput;
            CbPopupConfidence.SelectedItem = selectedConfidence;

            TbPopupScreenInfo.Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8));
            TbPopupScreenInfo.Text = displays.Count switch
            {
                0 => "⚠️ No active monitors detected.",
                1 => "💡 1 display detected. Connect a projector or second screen for the live output — it can't share the control screen, or it would cover GoPresenter.",
                _ => $"✓ {displays.Count} displays detected. Use 👁️ Identify Displays to see which is which."
            };

            BorderSaveFeedback.Visibility = Visibility.Collapsed;
        }

        /// <summary>
        /// Picks the list entry for the saved choice. A saved screen that is not connected right now is kept
        /// as its own entry, so saving other changes doesn't silently replace it with Auto.
        /// </summary>
        private static ScreenModel SelectSavedMonitor(List<ScreenModel> models, string role, IReadOnlyList<DisplayInfo> displays)
        {
            var saved = LoadMonitorSetting(role);
            if (!saved.IsAuto && !saved.IsDisabled)
            {
                var display = DisplayService.Find(displays, saved.Name, saved.Path);
                if (display != null)
                    return models.First(m => m.DeviceName == display.DeviceName);

                var missing = new ScreenModel { DeviceName = saved.Name, DevicePath = saved.Path, DisplayName = "Saved screen (not connected)" };
                models.Insert(1, missing);
                return missing;
            }
            return models.FirstOrDefault(m => m.DeviceName == saved.Name) ?? models[0];
        }

        private void BtnSaveMonitors_Click(object sender, RoutedEventArgs e)
        {
            var control    = MonitorSetting.From(CbPopupPrimary.SelectedItem as ScreenModel);
            var output     = MonitorSetting.From(CbPopupSecondary.SelectedItem as ScreenModel);
            var confidence = MonitorSetting.From(CbPopupConfidence.SelectedItem as ScreenModel);

            var layout = ResolveMonitorLayout(DisplayService.GetDisplays(), control, output, confidence);
            if (layout.Conflict != null)
            {
                TbPopupScreenInfo.Text = "⚠️ " + layout.Conflict + " Choose a different screen.";
                TbPopupScreenInfo.Foreground = new SolidColorBrush(Color.FromRgb(0xF6, 0xAD, 0x55));
                BorderSaveFeedback.Visibility = Visibility.Collapsed;
                return;
            }

            SaveMonitorSetting("Control", control);
            SaveMonitorSetting("Output", output);
            SaveMonitorSetting("Confidence", confidence);

            // Immediately apply the new monitor configuration
            ApplySavedMonitorConfiguration();

            BorderSaveFeedback.Visibility = Visibility.Visible;

            // Auto dismiss after a brief delay
            var timer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(1000)
            };
            timer.Tick += (s, args) =>
            {
                timer.Stop();
                MonitorsPopup.IsOpen = false;
            };
            timer.Start();
        }

        /// <summary>
        /// Shows each screen's number, monitor name and resolution, and what it is used for — based on the
        /// choices currently selected in the popup, so they can be checked before saving.
        /// </summary>
        private void BtnIdentifyMonitors_Click(object sender, RoutedEventArgs e)
        {
            foreach (var old in _identifyWindows.ToList()) old.Close();
            _identifyWindows.Clear();

            var displays = DisplayService.GetDisplays();
            var layout = CbPopupPrimary.ItemsSource != null
                ? ResolveMonitorLayout(displays,
                    MonitorSetting.From(CbPopupPrimary.SelectedItem as ScreenModel),
                    MonitorSetting.From(CbPopupSecondary.SelectedItem as ScreenModel),
                    MonitorSetting.From(CbPopupConfidence.SelectedItem as ScreenModel))
                : ResolveSavedMonitorLayout(displays);

            foreach (var display in displays)
            {
                var roles = new List<string>();
                if (display == layout.Control)    roles.Add("Control (GoPresenter)");
                if (display == layout.Output)     roles.Add("Audience Output");
                if (display == layout.Confidence) roles.Add("Confidence Monitor");

                var win = new IdentifyWindow(
                    $"Screen {display.Number}",
                    $"{display.FriendlyName} · {display.PixelBounds.Width:0}×{display.PixelBounds.Height:0}",
                    roles.Count > 0 ? string.Join(" + ", roles) : "Not used");
                win.Closed += (_, _) => _identifyWindows.Remove(win);

                DisplayService.PlaceFullScreen(win, display.PixelBounds);
                win.Show();
                DisplayService.PlaceFullScreen(win, display.PixelBounds);
                _identifyWindows.Add(win);
            }
        }

        private static readonly SolidColorBrush TabActiveBrush   = new(Color.FromRgb(0x25, 0x63, 0xEB));
        private static readonly SolidColorBrush TabInactiveBrush = new(Color.FromRgb(0x33, 0x41, 0x55));
        private static readonly SolidColorBrush TabInactiveFg    = new(Color.FromRgb(0xCB, 0xD5, 0xE1));

        private void BtnTabMonitors_Click(object sender, RoutedEventArgs e)
        {
            BtnTabMonitors.Background = TabActiveBrush;
            BtnTabMonitors.Foreground = Brushes.White;
            BtnTabBlackScreen.Background = TabInactiveBrush;
            BtnTabBlackScreen.Foreground = TabInactiveFg;
            BtnTabOrganization.Background = TabInactiveBrush;
            BtnTabOrganization.Foreground = TabInactiveFg;

            PanelTabMonitors.Visibility = Visibility.Visible;
            PanelTabBlackScreen.Visibility = Visibility.Collapsed;
            PanelTabOrganization.Visibility = Visibility.Collapsed;
        }

        private void BtnTabBlackScreen_Click(object sender, RoutedEventArgs e)
        {
            BtnTabBlackScreen.Background = TabActiveBrush;
            BtnTabBlackScreen.Foreground = Brushes.White;
            BtnTabMonitors.Background = TabInactiveBrush;
            BtnTabMonitors.Foreground = TabInactiveFg;
            BtnTabOrganization.Background = TabInactiveBrush;
            BtnTabOrganization.Foreground = TabInactiveFg;

            PanelTabMonitors.Visibility = Visibility.Collapsed;
            PanelTabBlackScreen.Visibility = Visibility.Visible;
            PanelTabOrganization.Visibility = Visibility.Collapsed;

            LoadPopupBlackScreenSettings();
        }

        private void BtnTabOrganization_Click(object sender, RoutedEventArgs e)
        {
            BtnTabOrganization.Background = TabActiveBrush;
            BtnTabOrganization.Foreground = Brushes.White;
            BtnTabMonitors.Background = TabInactiveBrush;
            BtnTabMonitors.Foreground = TabInactiveFg;
            BtnTabBlackScreen.Background = TabInactiveBrush;
            BtnTabBlackScreen.Foreground = TabInactiveFg;

            PanelTabMonitors.Visibility = Visibility.Collapsed;
            PanelTabBlackScreen.Visibility = Visibility.Collapsed;
            PanelTabOrganization.Visibility = Visibility.Visible;

            LoadPopupOrganizationSettings();
        }

        private void LoadPopupOrganizationSettings()
        {
            bool isMainOrg = TenantService.IsConfigured && TenantService.BranchId == null;

            if (TenantService.IsConfigured)
            {
                PanelPopupOrgConfigured.Visibility = Visibility.Visible;
                PanelPopupOrgNotConfigured.Visibility = Visibility.Collapsed;

                TbPopupOrgName.Text = TenantService.OrganizationName;
                TbPopupBranchName.Text = $"🏢 {LoginDisplayName()}";
                TbPopupJoinCode.Text = TenantService.JoinCode;

                // Branches are only created from the main-organization login, never from a branch login.
                PanelCreateBranch.Visibility = isMainOrg ? Visibility.Visible : Visibility.Collapsed;
                PanelEditBranch.Visibility = isMainOrg ? Visibility.Collapsed : Visibility.Visible;
            }
            else
            {
                PanelPopupOrgConfigured.Visibility = Visibility.Collapsed;
                PanelPopupOrgNotConfigured.Visibility = Visibility.Visible;
            }

            PanelEdit.Visibility = Visibility.Collapsed;
            RefreshBranchIndicator();
        }

        private void BtnPopupCopyJoinCode_Click(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(TbPopupJoinCode.Text); } catch { /* clipboard can be locked by another app; not critical */ }
        }

        private async void BtnPopupToggleEdit_Click(object sender, RoutedEventArgs e)
        {
            if (PanelEdit.Visibility == Visibility.Visible)
            {
                PanelEdit.Visibility = Visibility.Collapsed;
                return;
            }

            TbEditOrgName.Text = TenantService.OrganizationName;
            TbEditJoinCode.Text = TenantService.JoinCode;

            bool isMainOrg = TenantService.BranchId == null;
            if (!isMainOrg)
            {
                TbEditBranchName.Text = TenantService.BranchName;
                TbEditBranchKey.Text = "Loading…";
                PanelEdit.Visibility = Visibility.Visible;
                TbEditBranchKey.Text = await TenantService.GetCurrentBranchKeyAsync() ?? "";
            }
            else
            {
                PanelEdit.Visibility = Visibility.Visible;
            }
        }

        private async void BtnPopupSaveEdit_Click(object sender, RoutedEventArgs e)
        {
            BtnPopupSaveEdit.IsEnabled = false;
            try
            {
                var orgName = TbEditOrgName.Text.Trim();
                var joinCode = TbEditJoinCode.Text.Trim();

                if (orgName.Length > 0 && orgName != TenantService.OrganizationName)
                {
                    var r = await TenantService.RenameOrganizationAsync(orgName);
                    if (!r.Ok) { MessageBox.Show(r.Message, "Edit Failed", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
                }
                if (joinCode.Length > 0 && joinCode != TenantService.JoinCode)
                {
                    var r = await TenantService.SetOrganizationJoinCodeAsync(joinCode);
                    if (!r.Ok) { MessageBox.Show(r.Message, "Edit Failed", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
                }

                if (TenantService.BranchId != null)
                {
                    var branchName = TbEditBranchName.Text.Trim();
                    var branchKey = TbEditBranchKey.Text.Trim();

                    if (branchName.Length > 0 && branchName != TenantService.BranchName)
                    {
                        var r = await TenantService.RenameBranchAsync(branchName);
                        if (!r.Ok) { MessageBox.Show(r.Message, "Edit Failed", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
                    }

                    var currentKey = await TenantService.GetCurrentBranchKeyAsync() ?? "";
                    if (branchKey != currentKey)
                    {
                        var r = await TenantService.SetBranchKeyAsync(branchKey);
                        if (!r.Ok) { MessageBox.Show(r.Message, "Edit Failed", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
                    }
                }

                LoadPopupOrganizationSettings();
            }
            finally
            {
                BtnPopupSaveEdit.IsEnabled = true;
            }
        }

        private async void BtnCreateBranch_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(TbNewBranchName.Text))
            {
                MessageBox.Show("Please enter a branch name.", "Create Branch", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            BtnCreateBranch.IsEnabled = false;
            try
            {
                var result = await TenantService.CreateBranchAsync(TbNewBranchName.Text, TbNewBranchKey.Text);
                if (result.Ok)
                {
                    TbNewBranchName.Text = "";
                    TbNewBranchKey.Text = "";
                    MessageBox.Show(result.Message, "Branch Created", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    MessageBox.Show(result.Message, "Create Branch Failed", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            finally
            {
                BtnCreateBranch.IsEnabled = true;
            }
        }

        private void BtnPopupSwitchOrg_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OrganizationSetupWindow(this);
            dlg.ShowDialog();
            LoadPopupOrganizationSettings();
        }

        private void BtnPopupSetUpOrg_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OrganizationSetupWindow(this);
            dlg.ShowDialog();
            LoadPopupOrganizationSettings();
        }

        private void BtnPopupLogOut_Click(object sender, RoutedEventArgs e)
        {
            var answer = MessageBox.Show(
                $"Log out of \"{TenantService.OrganizationName}\"?\n\n" +
                "Songs already shared here stay on this computer, but you'll need to log back in to use GoPresenter again.",
                "Log Out", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;

            TenantService.LeaveOrganization();
            MonitorsPopup.IsOpen = false;
            ShowLoginGate();
        }

        /// <summary>
        /// Hides the main window entirely and blocks on the organization setup wizard — nothing in
        /// GoPresenter (songs included) is reachable while logged out, exactly like the very first launch.
        /// Belonging to an organization or branch is mandatory, so skipping or closing the wizard
        /// without completing it closes GoPresenter instead of reopening an unusable dashboard.
        /// </summary>
        private void ShowLoginGate()
        {
            Hide();

            var dlg = new OrganizationSetupWindow(null, required: true);
            dlg.ShowDialog();

            if (!TenantService.IsConfigured)
            {
                Application.Current.Shutdown();
                return;
            }

            Show();
            RefreshBranchIndicator();
            SongSyncService.RequestSync();
        }

        private void LoadPopupBlackScreenSettings()
        {
            _isPopupInitializing = true;
            try
            {
                var mode = BlackScreenService.GetMode();
                _popupPendingImagePath = BlackScreenService.GetImagePath();

                if (mode == BlackScreenService.ModeImage && !string.IsNullOrEmpty(_popupPendingImagePath))
                {
                    RbPopupCustomImage.IsChecked = true;
                }
                else
                {
                    RbPopupSolidBlack.IsChecked = true;
                }

                UpdatePopupBlackScreenPreview();

                var stretch = BlackScreenService.GetStretch();
                foreach (ComboBoxItem item in CbPopupBlackStretch.Items)
                {
                    if (item.Tag?.ToString() == stretch.ToString())
                    {
                        CbPopupBlackStretch.SelectedItem = item;
                        break;
                    }
                }

                BorderPopupBlackSaved.Visibility = Visibility.Collapsed;
            }
            finally
            {
                _isPopupInitializing = false;
            }
        }

        private void UpdatePopupBlackScreenPreview()
        {
            if (!string.IsNullOrEmpty(_popupPendingImagePath) && File.Exists(_popupPendingImagePath))
            {
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.UriSource = new Uri(_popupPendingImagePath, UriKind.Absolute);
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.EndInit();
                    bmp.Freeze();

                    ImgPopupBlackPreview.Source = bmp;
                    ImgPopupBlackPreview.Visibility = Visibility.Visible;
                    PanelPopupEmptyPrompt.Visibility = Visibility.Collapsed;
                    return;
                }
                catch { }
            }

            ImgPopupBlackPreview.Source = null;
            ImgPopupBlackPreview.Visibility = Visibility.Collapsed;
            PanelPopupEmptyPrompt.Visibility = Visibility.Visible;
        }

        private void RbPopupBlackMode_Changed(object sender, RoutedEventArgs e)
        {
            if (_isPopupInitializing) return;
            SavePopupBlackScreenConfig();
        }

        private void CbPopupBlackStretch_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isPopupInitializing) return;
            SavePopupBlackScreenConfig();
        }

        private void BtnPopupUploadBlackImage_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Select Black Screen / Logo Image",
                Filter = "Image Files (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|All Files (*.*)|*.*"
            };

            if (dialog.ShowDialog() == true)
            {
                try
                {
                    string savedPath = BlackScreenService.SaveUploadedImage(dialog.FileName);
                    _popupPendingImagePath = savedPath;
                    RbPopupCustomImage.IsChecked = true;
                    UpdatePopupBlackScreenPreview();
                    SavePopupBlackScreenConfig();
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Failed to load image: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void BtnPopupClearBlackImage_Click(object sender, RoutedEventArgs e)
        {
            _popupPendingImagePath = string.Empty;
            RbPopupSolidBlack.IsChecked = true;
            UpdatePopupBlackScreenPreview();
            SavePopupBlackScreenConfig();
        }

        private void BtnPopupSaveBlack_Click(object sender, RoutedEventArgs e)
        {
            SavePopupBlackScreenConfig();
            BorderPopupBlackSaved.Visibility = Visibility.Visible;

            var timer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(1200)
            };
            timer.Tick += (s, args) =>
            {
                timer.Stop();
                BorderPopupBlackSaved.Visibility = Visibility.Collapsed;
            };
            timer.Start();
        }

        private void SavePopupBlackScreenConfig()
        {
            var mode = (RbPopupCustomImage.IsChecked == true && !string.IsNullOrEmpty(_popupPendingImagePath))
                ? BlackScreenService.ModeImage
                : BlackScreenService.ModeSolidColor;

            string stretchStr = (CbPopupBlackStretch.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "UniformToFill";
            Enum.TryParse(stretchStr, out Stretch stretch);

            BlackScreenService.SaveConfig(mode, _popupPendingImagePath ?? string.Empty, stretch);
        }

        private void BtnBlackoutConfig_Click(object sender, RoutedEventArgs e)
        {
            LoadMonitorsIntoPopup();
            MonitorsPopup.PlacementTarget = BtnNavBlackScreen;
            BtnTabBlackScreen_Click(this, new RoutedEventArgs());
            MonitorsPopup.IsOpen = true;
        }

        private void MenuItemBlackoutSolid_Click(object sender, RoutedEventArgs e)
        {
            var stretch = BlackScreenService.GetStretch();
            var imgPath = BlackScreenService.GetImagePath();
            BlackScreenService.SaveConfig(BlackScreenService.ModeSolidColor, imgPath, stretch);
            if (!_isBlackout)
            {
                BtnBlackout_Click(this, new RoutedEventArgs());
            }
            else
            {
                UpdateSecondaryPreviewBlackout();
            }
        }

        private void MenuItemBlackoutImage_Click(object sender, RoutedEventArgs e)
        {
            var imgPath = BlackScreenService.GetImagePath();
            var stretch = BlackScreenService.GetStretch();

            if (string.IsNullOrEmpty(imgPath) || !File.Exists(imgPath))
            {
                BtnBlackoutConfig_Click(sender, e);
                return;
            }

            BlackScreenService.SaveConfig(BlackScreenService.ModeImage, imgPath, stretch);
            if (!_isBlackout)
            {
                BtnBlackout_Click(this, new RoutedEventArgs());
            }
            else
            {
                UpdateSecondaryPreviewBlackout();
            }
        }

        private void MenuItemBlackoutConfig_Click(object sender, RoutedEventArgs e)
        {
            BtnBlackoutConfig_Click(sender, e);
        }

        private void BtnCloseMonitorsPopup_Click(object sender, RoutedEventArgs e)
        {
            MonitorsPopup.IsOpen = false;
        }

        private void BtnCancelMonitors_Click(object sender, RoutedEventArgs e)
        {
            MonitorsPopup.IsOpen = false;
        }

        private void BtnEmergency_Click(object sender, RoutedEventArgs e)
        {
            if (EmergencyPopup.IsOpen)
            {
                EmergencyPopup.IsOpen = false;
                return;
            }
            EmergencyPopup.IsOpen = true;
            TxtEmergencyMessage.Focus();
        }

        private void BtnCloseEmergencyPopup_Click(object sender, RoutedEventArgs e)
        {
            EmergencyPopup.IsOpen = false;
        }

        // ── Quick background ──────────────────────────────────────────────────

        private bool _fillingQuickBackgrounds;

        private void BtnQuickBackground_Click(object sender, RoutedEventArgs e)
        {
            if (QuickBackgroundPopup.IsOpen)
            {
                QuickBackgroundPopup.IsOpen = false;
                return;
            }

            _fillingQuickBackgrounds = true;
            try
            {
                var themes = GoPresenter.Repositories.ThemeRepository.GetAll();
                QuickBackgroundList.ItemsSource  = themes;
                QuickBackgroundList.SelectedItem = themes.FirstOrDefault(t => t.IsDefault);
                TbQuickBackgroundEmpty.Visibility = themes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                QuickBackgroundList.Visibility    = themes.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            }
            finally
            {
                _fillingQuickBackgrounds = false;
            }
            QuickBackgroundPopup.IsOpen = true;
        }

        private void QuickBackgroundList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_fillingQuickBackgrounds || QuickBackgroundList.SelectedItem is not Theme theme) return;

            // Slides fall back to the default theme's background, so make the pick the default —
            // otherwise the next slide change would bring the old background back.
            try
            {
                theme.IsDefault = true;
                GoPresenter.Repositories.ThemeRepository.Update(theme);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not switch the background.\n\n{ex.Message}", "Background",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            // Show it now unless that would cut into blackout, a live feed, or live media / slides
            // (they keep their own picture; the new background appears with the next song or verse).
            var live = _secondaryFullContent;
            bool textOrNothingLive = live == null ||
                                     !(live.StartsWith("MEDIA:") || live.StartsWith("ANN:") || live.StartsWith("PPT:"));
            if (!_isBlackout && !_isLiveFeedPlaying && textOrNothingLive)
                OnThemeOutput(theme);

            _themesView?.Reload();
            QuickBackgroundPopup.IsOpen = false;
        }

        private void BtnQuickBackgroundManage_Click(object sender, RoutedEventArgs e)
        {
            QuickBackgroundPopup.IsOpen = false;
            NavigateToThemes();
        }

        private void TxtEmergencyMessage_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter &&
                (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) != 0)
            {
                BtnSendEmergency_Click(sender, e);
                e.Handled = true;
            }
        }

        private void BtnSendEmergency_Click(object sender, RoutedEventArgs e)
        {
            string msg = TxtEmergencyMessage.Text.Trim();
            if (string.IsNullOrEmpty(msg)) return;

            // Speaker-only: the alert goes to the confidence monitor and never to the audience output.
            _confidenceWindow?.ShowEmergency(msg);
            SetEmergencyIndicator(true);

            if (_confidenceWindow == null || !_confidenceWindow.IsVisible)
            {
                // Keep the popup open so the operator sees that nobody is receiving the alert yet.
                TbEmergencyStatus.Text = "⚠ No Confidence Monitor is connected/configured. The alert is armed and will appear as soon as one is set up in 🖥️ Monitors.";
                TbEmergencyStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF6, 0xAD, 0x55));
                return;
            }
            EmergencyPopup.IsOpen = false;
        }

        private void BtnClearEmergency_Click(object sender, RoutedEventArgs e)
        {
            TxtEmergencyMessage.Text = "";
            _confidenceWindow?.HideEmergency();
            SetEmergencyIndicator(false);

            // Re-sync the stage display with what is actually live right now, so no
            // stale verse/lyric that was cleared during the alert is left behind.
            UpdateConfidenceLive();
            UpdateConfidenceNext();
            EmergencyPopup.IsOpen = false;
        }

        private void SetEmergencyIndicator(bool active)
        {
            BtnEmergency.Content    = active ? "ALERT ACTIVE" : "Emergency";
            BtnEmergency.Foreground = active ? Brushes.White : new SolidColorBrush(Color.FromRgb(0xF5, 0x65, 0x65));
            BtnEmergency.SetResourceReference(Control.BackgroundProperty, active ? "Console.RedMetal" : "Console.BlueMetal");
            TbEmergencyStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B));
            TbEmergencyStatus.Text  = active
                ? "An alert is showing on the Confidence Monitor. Use Clear Alert to remove it."
                : "Tip: Ctrl+Enter sends the alert.";
        }

        // ── Confidence (stage) monitor sync ───────────────────────────────────

        /// <summary>
        /// Makes the confidence monitor's main text reflect the current live state.
        /// Called after every change to the audience output.
        /// </summary>
        private void UpdateConfidenceLive()
        {
            if (_confidenceWindow == null) return;

            _confidenceWindow.SetStatus(_isBlackout ? "⚫ BLACKOUT" : null);

            var live = _secondaryFullContent;
            if (_isSecondaryCleared || string.IsNullOrEmpty(live))
            {
                _confidenceWindow.Clear();
            }
            else if (live.StartsWith("ANN:"))
            {
                var ann = _secondaryAnnouncement;
                _confidenceWindow.ShowText(string.IsNullOrWhiteSpace(ann?.Body) ? ann?.Title : ann!.Body);
            }
            else if (live.StartsWith("MEDIA:") || live.StartsWith("PPT:"))
            {
                // Background/video are mirrored separately; there is no text to show.
                _confidenceWindow.Clear();
            }
            else
            {
                _confidenceWindow.ShowText(live, _secondaryReferenceText);
            }
        }

        /// <summary>Shows what is queued on the primary preview in the confidence "NEXT" strip.</summary>
        private void UpdateConfidenceNext()
        {
            if (_confidenceWindow == null) return;

            var next = _primaryFullContent;
            string? label = null;
            if (!string.IsNullOrEmpty(next))
            {
                if (next.StartsWith("ANN:"))
                    label = "📢 " + (_primaryAnnouncement?.Title ?? "Announcement");
                else if (next.StartsWith("MEDIA:"))
                    label = "🎬 " + System.IO.Path.GetFileName(next.Substring(6));
                else if (next.StartsWith("PPT:"))
                    label = "📊 " + System.IO.Path.GetFileNameWithoutExtension(next.Substring(4)).Replace('_', ' ');
                else if (next != _secondaryFullContent || _isSecondaryCleared)
                    label = next;
            }
            _confidenceWindow.ShowNext(label);
        }

        public void ApplySavedMonitorConfiguration()
        {
            PlaceControlWindow();
            UpdateOutputStatus();
        }

        /// <summary>Moves this window onto the saved control screen when it is on another one.</summary>
        private void PlaceControlWindow()
        {
            var layout = ResolveSavedMonitorLayout(DisplayService.GetDisplays());
            if (layout.Control != null)
                DisplayService.MoveToDisplay(this, layout.Control);
        }

        private void NavigatePlaceholder(string section)
        {

            MainContentArea.Content = null;
        }

        /// <summary>Loads (and caches) a decoded image; throws if it cannot be read so callers' try/catch still apply.</summary>
        private static BitmapImage LoadImage(string path)
            => ImageCache.Load(path) ?? throw new FileNotFoundException("Image could not be loaded.", path);

        private void RestorePrimaryPreviewBackground()
        {
            StopPrimaryWebPreview();
            PrimaryVideoPreview.Visibility = Visibility.Collapsed;
            PrimaryVideoPreview.Stop();
            PrimaryVideoPreview.Close();
            PrimaryVideoPreview.Source = null;
            PrimaryPreviewBorder.Visibility = Visibility.Visible;

            try
            {
                var defaultTheme = GoPresenter.Repositories.ThemeRepository.GetDefault();
                if (defaultTheme != null && !string.IsNullOrWhiteSpace(defaultTheme.BackgroundImagePath))
                {
                    var bmp = LoadImage(defaultTheme.BackgroundImagePath);
                    var brush = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
                    PrimaryPreviewBorder.Background = brush;
                }
                else
                {
                    var blackBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0D1117"));
                    PrimaryPreviewBorder.Background = blackBrush;
                }
            }
            catch { }
        }

        private void RestoreSecondaryPreviewBackground()
        {
            try
            {
                var defaultTheme = GoPresenter.Repositories.ThemeRepository.GetDefault();
                if (defaultTheme != null && !string.IsNullOrWhiteSpace(defaultTheme.BackgroundImagePath))
                {
                    var bmp = LoadImage(defaultTheme.BackgroundImagePath);
                    _output.SetBackground(bmp);
                    _confidenceWindow?.SetBackground(bmp);
                    var brush = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
                    SecondaryPreviewBorder.Background = brush;
                }
                else
                {
                    _output.SetBackground(null);
                    _confidenceWindow?.SetBackground(null);
                    var blackBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0D1117"));
                    SecondaryPreviewBorder.Background = blackBrush;
                }
            }
            catch { }
        }

        private void RestoreDefaultBackground()
        {
            RestorePrimaryPreviewBackground();
            RestoreSecondaryPreviewBackground();
        }

        /// <summary>
        /// Applies a schedule item's custom background (if any) to either the primary preview
        /// (toLive=false) or the live output + secondary preview (toLive=true).
        /// Falls back to the default theme background when the item has no custom background set.
        /// </summary>
        private void ApplyScheduleItemBackground(ScheduleItem item, bool toLive)
        {
            try
            {
                if (item.HasCustomBackground && File.Exists(item.BackgroundImagePath))
                {
                    var bmp   = LoadImage(item.BackgroundImagePath);
                    var brush = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };

                    if (toLive)
                    {
                        _output.SetBackground(bmp);
                    _confidenceWindow?.SetBackground(bmp);
                        SecondaryPreviewBorder.Background = brush;
                    }
                    else
                    {
                        PrimaryPreviewBorder.Background = brush;
                    }
                }
                else
                {
                    // No custom background — use default theme
                    if (toLive)
                        RestoreSecondaryPreviewBackground();
                    else
                        RestorePrimaryPreviewBackground();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ApplyScheduleItemBackground: {ex.Message}");
            }
        }

        private void StopSecondaryVideo()
        {
            ++_secondaryWebRequest;
            if(_previewBar.SecondaryWebPreview.CoreWebView2 != null) _previewBar.SecondaryWebPreview.CoreWebView2.Navigate("about:blank");
            _previewBar.SecondaryWebPreview.Visibility = Visibility.Collapsed;
            _previewBar.SecondaryTextContainer.Visibility = Visibility.Visible;
            try
            {
                SecondaryVideoPreview.Visibility = Visibility.Collapsed;
                SecondaryVideoPreview.Stop();
                SecondaryVideoPreview.Close();
                SecondaryVideoPreview.Source = null;
                SecondaryPreviewBorder.Visibility = Visibility.Visible;
                _secondaryVideoDuration = TimeSpan.Zero;
                _mediaView?.HideSecondaryProgress();
                _isLiveFeedPlaying = false;
            }
            catch { }
        }

        private int _secondaryWebRequest;
        private double _secondaryWebPosition;
        private int _secondaryWebState=-1;
        private long _lastSecondaryWebSync;
        private async Task ShowSecondaryWebPreviewAsync(string source, double seconds, bool paused)
        {
            int request = ++_secondaryWebRequest;
            _secondaryWebState=-1; _secondaryWebPosition=0;
            try
            {
                var view = _previewBar.SecondaryWebPreview;
                view.Visibility = Visibility.Visible; _previewBar.SecondaryTextContainer.Visibility = Visibility.Collapsed; SecondaryPreviewBorder.Visibility = Visibility.Collapsed;
                await view.EnsureCoreWebView2Async(await WebViewRuntime.GetEnvironmentAsync());
                if(request != _secondaryWebRequest) return;
                WebViewRuntime.Configure(view.CoreWebView2); view.CoreWebView2.IsMuted = true;
                view.CoreWebView2.WebMessageReceived-=SecondaryWebStateReceived;
                view.CoreWebView2.WebMessageReceived+=SecondaryWebStateReceived;
                view.CoreWebView2.Navigate(YouTubePlayer.CreatePlaybackUri(source,!paused,true,seconds).AbsoluteUri);
                _mediaProgressTimer.Start();
            }
            catch(Exception ex)
            {
                if(request != _secondaryWebRequest) return;
                _previewBar.SecondaryWebPreview.Visibility = Visibility.Collapsed; _previewBar.SecondaryTextContainer.Visibility = Visibility.Visible;
                TbSecondaryPreviewContent.Text = "Live preview unavailable: " + ex.Message;
            }
        }
        private void SecondaryWebStateReceived(object? sender,Microsoft.Web.WebView2.Core.CoreWebView2WebMessageReceivedEventArgs e)
        {
            try {
                using var json=System.Text.Json.JsonDocument.Parse(e.WebMessageAsJson);var root=json.RootElement;
                if(root.TryGetProperty("kind",out var kind) && kind.GetString()=="state") {
                    if(root.TryGetProperty("position",out var position)) _secondaryWebPosition=position.GetDouble();
                    if(root.TryGetProperty("state",out var state)) _secondaryWebState=state.GetInt32();
                }
            } catch { }
        }

        private void StopPrimaryVideo()
        {
            try
            {
                StopPrimaryWebPreview();
                PrimaryVideoPreview.Visibility = Visibility.Collapsed;
                PrimaryVideoPreview.Stop();
                PrimaryVideoPreview.Close();
                PrimaryVideoPreview.Source = null;
                PrimaryPreviewBorder.Visibility = Visibility.Visible;
                _primaryVideoDuration = TimeSpan.Zero;
                _mediaView?.HidePrimaryProgress();
            }
            catch { }
        }

        private void StopPrimaryWebPreview(bool clear = false)
        {
            _primaryWebPreviewRequest++;

            try
            {
                if (_previewBar.PrimaryWebPreview.CoreWebView2 != null)
                {
                    if (clear)
                    {
                        _ = _previewBar.PrimaryWebPreview.CoreWebView2.ExecuteScriptAsync(
                            "window.goPresenterControl && window.goPresenterControl('stop');");
                        _previewBar.PrimaryWebPreview.CoreWebView2.Navigate("about:blank");
                        _primaryWebPlayerUri    = null;
                        _primaryWebNavigatedUri = null;
                    }
                    else if (_previewBar.PrimaryWebPreview.Visibility == Visibility.Visible
                             && !_primaryWebPaused)
                    {
                        // Pause, but remember that the operator was playing so returning to the
                        // same link resumes instead of restarting it.
                        _primaryWebResumeWhenShown = true;
                        _primaryWebPaused = true;
                        _ = _previewBar.PrimaryWebPreview.CoreWebView2.ExecuteScriptAsync(
                            "window.goPresenterControl && window.goPresenterControl('pause');");
                    }
                }
            }
            catch { }

            if (clear)
            {
                _primaryWebPaused = true;
                _primaryWebResumeWhenShown = false;
            }

            _previewBar.PrimaryWebPreview.Visibility = Visibility.Collapsed;
            _previewBar.PrimaryTextContainer.Visibility = Visibility.Visible;
        }

        private async Task ShowPrimaryWebPreviewAsync(string filePath)
        {
            var request = ++_primaryWebPreviewRequest;

            try
            {
                var playbackUri = YouTubePlayer.CreatePlaybackUri(filePath, autoPlay: false, muted: true);
                var playbackUriText = playbackUri.AbsoluteUri;
                _primaryWebPlayerUri = playbackUriText;

                _previewBar.PrimaryWebPreview.Visibility = Visibility.Visible;
                _previewBar.PrimaryTextContainer.Visibility = Visibility.Collapsed;
                PrimaryPreviewBorder.Visibility = Visibility.Collapsed;

                // Already loaded (perhaps paused behind a picture): just show it again.
                if (_previewBar.PrimaryWebPreview.CoreWebView2 != null
                    && string.Equals(_primaryWebNavigatedUri, playbackUriText, StringComparison.Ordinal))
                {
                    if (request != _primaryWebPreviewRequest)
                        return;

                    if (_primaryWebPaused && _primaryWebResumeWhenShown)
                    {
                        _primaryWebResumeWhenShown = false;
                        _primaryWebPaused = false;
                        _ = _previewBar.PrimaryWebPreview.CoreWebView2.ExecuteScriptAsync(
                            "window.goPresenterControl && window.goPresenterControl('play');");
                    }
                    return;
                }

                var environment = await WebViewRuntime.GetEnvironmentAsync();
                await _previewBar.PrimaryWebPreview.EnsureCoreWebView2Async(environment);
                if (request != _primaryWebPreviewRequest || _previewBar.PrimaryWebPreview.CoreWebView2 == null)
                    return;

                var webView = _previewBar.PrimaryWebPreview.CoreWebView2;
                WebViewRuntime.Configure(webView);

                _primaryWebNavigatedUri     = playbackUriText;
                _primaryWebPaused           = true;
                _primaryWebResumeWhenShown  = false;
                webView.Navigate(playbackUriText);
            }
            catch (Exception ex)
            {
                if (request != _primaryWebPreviewRequest)
                    return;

                System.Diagnostics.Debug.WriteLine($"Unable to load web preview: {ex.Message}");
                _previewBar.PrimaryWebPreview.Visibility = Visibility.Collapsed;
                _previewBar.PrimaryTextContainer.Visibility = Visibility.Visible;
                PrimaryPreviewBorder.Visibility = Visibility.Visible;
                PrimaryPreviewBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#C5302B"));
                TbPrimaryPreviewContent.Text = "Unable to load this video link.";
                TbPrimaryPreviewContent.Foreground = Brushes.White;
            }
        }

        private void SendPrimaryWebPreviewCommand(string command, int seconds = 0)
        {
            if (_previewBar.PrimaryWebPreview.Visibility != Visibility.Visible
                || _previewBar.PrimaryWebPreview.CoreWebView2 == null)
                return;

            if (command == "play")       { _primaryWebPaused = false; _primaryWebResumeWhenShown = false; }
            else if (command == "pause") { _primaryWebPaused = true;  _primaryWebResumeWhenShown = false; }

            _ = _previewBar.PrimaryWebPreview.CoreWebView2.ExecuteScriptAsync(
                $"window.goPresenterControl && window.goPresenterControl('{command}', {seconds});");
        }

        // ── Media progress timer ──────────────────────────────────────────────

        private void MediaProgressTimer_Tick(object? sender, EventArgs e)
        {
            if(_previewBar.SecondaryWebPreview.Visibility==Visibility.Visible && _output.IsWebVideoActive && _secondaryWebState is 1 or 2 or 5 && _secondaryFullContent=="MEDIA:"+_output.WebSourcePath &&
                System.Diagnostics.Stopwatch.GetElapsedTime(_lastSecondaryWebSync).TotalSeconds>=1 &&
                (Math.Abs(_secondaryWebPosition-_output.PlaybackSeconds)>2 || (_secondaryWebState==2)!=_output.WebPlaybackPaused)) {
                _lastSecondaryWebSync=System.Diagnostics.Stopwatch.GetTimestamp();
                _ = _previewBar.SecondaryWebPreview.CoreWebView2?.ExecuteScriptAsync($"window.goPresenterSync && window.goPresenterSync({_output.PlaybackSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}, {(!_output.WebPlaybackPaused?"true":"false")});");
            }
            if (_mediaView == null) return;

            // Primary preview progress (primary preview IS playing, so read its position directly)
            if (PrimaryVideoPreview.Visibility == Visibility.Visible
                && _primaryVideoDuration > TimeSpan.Zero)
            {
                var pos = PrimaryVideoPreview.Position;
                var pct = pos.TotalSeconds / _primaryVideoDuration.TotalSeconds * 100.0;
                _mediaView.UpdatePrimaryProgress(Math.Min(pct, 100), pos, _primaryVideoDuration);

                // Loop check
                if (pos >= _primaryVideoDuration && _mediaView.IsPrimaryLoopEnabled)
                {
                    PrimaryVideoPreview.Position = TimeSpan.Zero;
                    PrimaryVideoPreview.Play();
                }
            }

            // Secondary / live output progress.
            // The secondary preview element is muted (IsMuted=True in XAML) so no audio competition.
            // Read position from the output window which is the audio owner.
            if (SecondaryVideoPreview.Visibility == Visibility.Visible
                && _secondaryVideoDuration > TimeSpan.Zero)
            {
                var pos = _output.VideoPosition;
                var pct = pos.TotalSeconds / _secondaryVideoDuration.TotalSeconds * 100.0;
                _mediaView.UpdateSecondaryProgress(Math.Min(pct, 100), pos, _secondaryVideoDuration);

                // Loop check — restart both preview (position) and output (playback)
                if (pos >= _secondaryVideoDuration && _mediaView.IsSecondaryLoopEnabled)
                {
                    SecondaryVideoPreview.Position = TimeSpan.Zero;
                    _output.SetVideoPosition(TimeSpan.Zero);
                    _confidenceWindow?.SetVideoPosition(TimeSpan.Zero);
                    _output.ResumeVideo();
                    _confidenceWindow?.ResumeVideo();
                }
            }
        }

        // ── Seek handlers (called by MediaView slider drag) ───────────────────

        private void OnMediaSeekPrimary(double percent)
        {
            if (_primaryVideoDuration == TimeSpan.Zero) return;
            var target = TimeSpan.FromSeconds(percent / 100.0 * _primaryVideoDuration.TotalSeconds);
            PrimaryVideoPreview.Position = target;
        }

        private void OnMediaSeekSecondary(double percent)
        {
            if (_secondaryVideoDuration == TimeSpan.Zero) return;
            var target = TimeSpan.FromSeconds(percent / 100.0 * _secondaryVideoDuration.TotalSeconds);
            // Sync both: preview for progress bar accuracy, output for actual playback
            SecondaryVideoPreview.Position = target;
            _output.SetVideoPosition(target);
            _confidenceWindow?.SetVideoPosition(target);
        }

        private void PrimaryVideoPreview_MediaOpened(object sender, RoutedEventArgs e)
        {
            _primaryVideoDuration = PrimaryVideoPreview.NaturalDuration.HasTimeSpan
                ? PrimaryVideoPreview.NaturalDuration.TimeSpan
                : TimeSpan.Zero;
            if (_primaryVideoDuration > TimeSpan.Zero)
                _mediaView?.ShowPrimaryProgress();
        }

        private void SecondaryVideoPreview_MediaOpened(object sender, RoutedEventArgs e)
        {
            _secondaryVideoDuration = SecondaryVideoPreview.NaturalDuration.HasTimeSpan
                ? SecondaryVideoPreview.NaturalDuration.TimeSpan
                : TimeSpan.Zero;
            if (_secondaryVideoDuration > TimeSpan.Zero)
                _mediaView?.ShowSecondaryProgress();
        }

        private double _secondaryFontSize = 40;
        private string? _secondaryReferenceText;
        private string _secondaryReferenceColorHex = "#FFFFFF";
        private double _secondaryReferenceFontSize = 40;

        private void OnSendToOutput(string? text, string colorHex = "#FFFFFF", double fontSize = 40, string? referenceText = null, string? referenceColorHex = null, double referenceFontSize = 40)
        {
            EnsureNotBlackout();
            
            bool isOverlay = _isLiveFeedPlaying;
            if (!isOverlay)
            {
                StopSecondaryVideo();

                // Apply per-item custom background if the live schedule item has one;
                // otherwise fall back to the global default theme.
                // Use the LIVE item, not the previewed one: once an item goes live the schedule
                // auto-advances the preview to the next item, whose background must not leak onto
                // the slides of the item that is still on screen.
                if (_currentLiveScheduleItem?.HasCustomBackground == true)
                    ApplyScheduleItemBackground(_currentLiveScheduleItem, toLive: true);
                else
                    RestoreSecondaryPreviewBackground();
            }
            
            _isSecondaryCleared = false;
            _secondaryFullContent = text;
            _secondaryColorHex = colorHex;
            _secondaryFontSize = fontSize;
            _secondaryReferenceText = referenceText;
            _secondaryReferenceColorHex = referenceColorHex ?? "#FFFFFF";
            _secondaryReferenceFontSize = referenceFontSize;

            _output.SetOverlayStyle(isOverlay);
            
            if (isOverlay)
            {
                if (OptMediaTextPosition?.SelectedItem is ComboBoxItem posItem)
                {
                    var pos = posItem.Content.ToString();
                    var align = pos switch { "Top" => VerticalAlignment.Top, "Bottom" => VerticalAlignment.Bottom, _ => VerticalAlignment.Bottom };
                    _output.SetTextAlignment(align);
                }
            }
            else
            {
                _output.SetTextAlignment(VerticalAlignment.Center);
            }

            _output.ShowText(text, colorHex, fontSize, referenceText, referenceColorHex, referenceFontSize);
            UpdateConfidenceLive();
            UpdateConfidenceNext();

            // Secondary preview = what is now live on screen
            ShowSlidePreview(TbSecondaryPreviewContent, _previewBar.SecondaryTextContainer,
                             text, colorHex, fontSize, referenceText, referenceColorHex, referenceFontSize);
            UpdateOverlayButtonsVisibility();
        }

        // ── Slide previews ────────────────────────────────────────────────────

        private sealed record SlidePreviewArgs(string? Text, string ColorHex, double FontSize,
                                               string? Reference, string? ReferenceColorHex, double ReferenceFontSize);

        private readonly Dictionary<TextBlock, SlidePreviewArgs> _slidePreviews = new();
        private bool _renderingSlidePreview;

        /// <summary>
        /// Shows a slide in a preview pane as an exact miniature of the audience screen — same safe box,
        /// same shrinking, same line breaks — so a font that is too large shows up here exactly as it
        /// will look on the projector instead of being silently clamped.
        /// </summary>
        private void ShowSlidePreview(TextBlock block, FrameworkElement pane, string? text, string colorHex, double fontSize,
                                      string? reference, string? referenceColorHex, double referenceFontSize)
        {
            WatchPreviewPane(block, pane);
            _slidePreviews[block] = new SlidePreviewArgs(text, colorHex, fontSize, reference, referenceColorHex, referenceFontSize);
            RenderSlidePreview(block, pane);
        }

        private void RenderSlidePreview(TextBlock block, FrameworkElement pane)
        {
            if (!_slidePreviews.TryGetValue(block, out var a)) return;

            var screen = new Size(_output.ActualWidth  > 0 ? _output.ActualWidth  : 1920,
                                  _output.ActualHeight > 0 ? _output.ActualHeight : 1080);
            double k = pane.ActualWidth > 0 && pane.ActualHeight > 0
                ? Math.Min(pane.ActualWidth / screen.Width, pane.ActualHeight / screen.Height)
                : 0.25; // pane not laid out yet; SizeChanged renders it again
            var box = SlideTextLayout.SafeBox(screen);

            _renderingSlidePreview = true;
            try
            {
                block.FontWeight = FontWeights.SemiBold; // same weight as the output, so lines break identically
                block.Foreground = ParseBrush(a.ColorHex, Color.FromRgb(0x8B, 0x94, 0x9E));
                var refBrush = ParseBrush(a.ReferenceColorHex, Colors.White);
                var (scale, width) = SlideTextLayout.Fit(block, a.Text, a.FontSize * k, a.Reference, a.ReferenceFontSize * k,
                                                         new Size(box.Width * k, box.Height * k));
                SlideTextLayout.SetContent(block, a.Text, a.FontSize * k * scale, a.Reference, a.ReferenceFontSize * k * scale, refBrush);
                // The block spans the pane (its width is bound to it); centre the balanced lines with padding.
                double side = Math.Max(0, (pane.ActualWidth - width) / 2);
                block.Padding = new Thickness(side, 0, side, 0);
            }
            finally { _renderingSlidePreview = false; }
        }

        /// <summary>
        /// Re-renders a slide preview when its pane is resized, and forgets the slide (and its centring
        /// padding) as soon as other code writes status text such as "MEDIA ACTIVE" into the same block.
        /// </summary>
        private void WatchPreviewPane(TextBlock block, FrameworkElement pane)
        {
            if (block.Tag is "watched") return;
            block.Tag = "watched";

            pane.SizeChanged += (_, _) => RenderSlidePreview(block, pane);
            System.ComponentModel.DependencyPropertyDescriptor
                .FromProperty(TextBlock.TextProperty, typeof(TextBlock))
                .AddValueChanged(block, (_, _) =>
                {
                    if (_renderingSlidePreview) return;
                    _slidePreviews.Remove(block);
                    block.Padding = new Thickness(0);
                    block.FontWeight = FontWeights.Normal;
                });
        }

        private static SolidColorBrush ParseBrush(string? hex, Color fallback)
        {
            try { return string.IsNullOrEmpty(hex) ? new SolidColorBrush(fallback) : new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
            catch { return new SolidColorBrush(fallback); }
        }

        /// <summary>
        /// Called by SongsView when the schedule advances; shows the next song
        /// on the primary (operator) monitor preview bar.
        /// </summary>
        private double _primaryFontSize = 40;
        private string? _primaryReferenceText;
        private string _primaryReferenceColorHex = "#FFFFFF";
        private double _primaryReferenceFontSize = 40;

        private void OnPreviewNext(string? nextLyrics, string colorHex = "#FFFFFF", double fontSize = 40, string? referenceText = null, string? referenceColorHex = null, double referenceFontSize = 40)
        {
            StopPrimaryVideo();
            RestorePrimaryPreviewBackground();

            // Keep the previewed schedule item's custom background on the operator preview.
            var previewed = _currentPreviewedScheduleItem;
            if (previewed?.HasCustomBackground == true &&
                (IsSameContent(previewed.Item, _songsView?.SelectedSong) ||
                 IsSameContent(previewed.Item, _scriptureView?.SelectedPassage)))
                ApplyScheduleItemBackground(previewed, toLive: false);

            _primaryFullContent = nextLyrics;
            _primaryColorHex = colorHex;
            _primaryFontSize = fontSize;
            _primaryReferenceText = referenceText;
            _primaryReferenceColorHex = referenceColorHex ?? "#FFFFFF";
            _primaryReferenceFontSize = referenceFontSize;
            _primaryAnnouncement = null;
            if (string.IsNullOrEmpty(nextLyrics))
            {
                TbPrimaryPreviewContent.Inlines.Clear();
                TbPrimaryPreviewContent.Text = "No slide selected";
                TbPrimaryPreviewContent.FontSize = 13;
                TbPrimaryPreviewContent.Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x94, 0x9E));
            }
            else
            {
                ShowSlidePreview(TbPrimaryPreviewContent, _previewBar.PrimaryTextContainer,
                                 nextLyrics, colorHex, fontSize, referenceText, referenceColorHex, referenceFontSize);
            }
            UpdateConfidenceNext();
        }

        private void OnAnnouncementPreview(Announcement ann)
        {
            StopPrimaryVideo();
            _primaryFullContent = "ANN:" + ann.Id;
            _primaryAnnouncement = ann;
            TbPrimaryPreviewContent.Text = "";
            TbPrimaryPreviewContent.Foreground = Brushes.White;

            try
            {
                if (!string.IsNullOrWhiteSpace(ann.ImagePath) && System.IO.File.Exists(ann.ImagePath))
                {
                    var bmp = LoadImage(ann.ImagePath);
                    var brush = new ImageBrush(bmp) { Stretch = Stretch.Uniform };
                    PrimaryPreviewBorder.Background = brush;
                }
                else
                {
                    RestorePrimaryPreviewBackground();
                    TbPrimaryPreviewContent.Text = ann.Body ?? string.Empty;
                }
            }
            catch { }
            UpdateConfidenceNext();
        }

        private bool _isLiveFeedPlaying = false;

        private void UpdateOverlayButtonsVisibility()
        {
            Visibility vis = _isLiveFeedPlaying ? Visibility.Visible : Visibility.Collapsed;
            
            if (OptMediaOverlay != null) OptMediaOverlay.Visibility = vis;
            if (OptMediaTextPosition != null) OptMediaTextPosition.Visibility = vis;
        }

        private void OnAnnouncementOutput(Announcement ann)
        {
            EnsureNotBlackout();
            StopSecondaryVideo();
            _isSecondaryCleared = false;
            _secondaryFullContent = "ANN:" + ann.Id;
            _secondaryAnnouncement = ann;
            try
            {
                if (!string.IsNullOrWhiteSpace(ann.ImagePath) && System.IO.File.Exists(ann.ImagePath))
                {
                    var bmp = LoadImage(ann.ImagePath);
                    _output.SetBackground(bmp, Stretch.Uniform);
                    _confidenceWindow?.SetBackground(bmp, Stretch.Uniform);
                    var brush = new ImageBrush(bmp) { Stretch = Stretch.Uniform };
                    SecondaryPreviewBorder.Background = brush;
                }
                else
                {
                    RestoreDefaultBackground();
                }
            }
            catch { }

            _output.SetOverlayStyle(false);
            _output.SetTextAlignment(VerticalAlignment.Center);
            _output.ShowText(ann.Body ?? string.Empty);
            SetLiveTextOwner(null);

            TbSecondaryPreviewContent.Inlines.Clear();
            TbSecondaryPreviewContent.Text = ann.Body ?? string.Empty;
            TbSecondaryPreviewContent.Foreground = Brushes.White;
            UpdateOverlayButtonsVisibility();
            UpdateConfidenceLive();
            UpdateConfidenceNext();
        }

        private void OnMediaPreview(string filePath)
        {
            _primaryFullContent = "MEDIA:" + filePath;
            TbPrimaryPreviewContent.Text = "";
            
            var ext = System.IO.Path.GetExtension(filePath).ToLower();
            if (filePath.StartsWith("dshow://", StringComparison.OrdinalIgnoreCase))
            {
                StopPrimaryVideo();
                PrimaryPreviewBorder.Visibility = Visibility.Visible;
                PrimaryPreviewBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#3182CE"));
                TbPrimaryPreviewContent.Text = "LIVE FEED";
                TbPrimaryPreviewContent.Foreground = Brushes.White;
            }
            else if (filePath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || filePath.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                StopPrimaryVideo();
                PrimaryPreviewBorder.Visibility = Visibility.Collapsed;
                _previewBar.PrimaryTextContainer.Visibility = Visibility.Collapsed;
                _previewBar.PrimaryWebPreview.Visibility = Visibility.Visible;
                _ = ShowPrimaryWebPreviewAsync(filePath);
            }
            else if (ext is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".gif")
            {
                StopPrimaryVideo();
                PrimaryPreviewBorder.Visibility = Visibility.Visible;
                try
                {
                    var brush = new ImageBrush(LoadImage(filePath)) { Stretch = Stretch.Uniform };
                    PrimaryPreviewBorder.Background = brush;
                }
                catch { }
            }
            else if (ext is ".mp4" or ".avi" or ".mov" or ".wmv" or ".mkv" or ".mp3" or ".wav" or ".aac" or ".wma" or ".m4a")
            {
                PrimaryPreviewBorder.Visibility = Visibility.Collapsed;
                PrimaryVideoPreview.Visibility = Visibility.Visible;
                PrimaryVideoPreview.MediaOpened -= PrimaryVideoPreview_MediaOpened;
                PrimaryVideoPreview.MediaOpened += PrimaryVideoPreview_MediaOpened;
                PrimaryVideoPreview.Source = new Uri(filePath, UriKind.Absolute);
                // ScrubbingEnabled=True (set in XAML) lets us seek to frame zero for a
                // thumbnail without triggering the full audio pipeline. Play() is NOT called
                // here so the audio decoder never starts, leaving all resources for the output window.
                PrimaryVideoPreview.Position = TimeSpan.Zero;
            }
            else
            {
                StopPrimaryVideo();
                PrimaryPreviewBorder.Visibility = Visibility.Visible;
                PrimaryPreviewBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0D1117"));
            }
            UpdateConfidenceNext();
        }

        private void OnMediaOutput(string filePath) => OnMediaOutput(filePath, -1, false);

        private void OnMediaOutput(string filePath, double startSeconds, bool startPaused,
            bool preparedOutput = false)
        {
            if (!preparedOutput) CancelPendingOutput();

            _playbackCoordinator.Activate(filePath);
            EnsureNotBlackout();
            
            _isSecondaryCleared = false;
            _secondaryFullContent = "MEDIA:" + filePath;
            var ext = System.IO.Path.GetExtension(filePath).ToLower();
            
            if (filePath.StartsWith("dshow://", StringComparison.OrdinalIgnoreCase))
            {
                StopSecondaryVideo();
                SecondaryPreviewBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E53E3E")); // Red to indicate LIVE
                TbSecondaryPreviewContent.Text = "LIVE FEED (LIVE)";
                TbSecondaryPreviewContent.Foreground = Brushes.White;
                _output.ShowText(""); // don't leave the previous slide's text on top of the feed
                if (!preparedOutput) _output.PlayVideo(filePath);
                if (_confidenceWindow?.IsVisible == true) _confidenceWindow.PlayVideo(filePath);
                _isLiveFeedPlaying = true;
            }
            else if (filePath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || filePath.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                StopSecondaryVideo();
                SecondaryPreviewBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#C5302B"));
                TbSecondaryPreviewContent.Text = "";
                _ = ShowSecondaryWebPreviewAsync(filePath, Math.Max(0,startSeconds), startPaused);
                TbSecondaryPreviewContent.Foreground = Brushes.White;
                _output.ShowText("");
                if (!preparedOutput) _output.PlayVideo(filePath, startSeconds, startPaused);
                if (_confidenceWindow?.IsVisible == true) _confidenceWindow.PlayVideo(filePath);
                _isLiveFeedPlaying = false;
            }
            else if (ext is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".gif")
            {
                StopSecondaryVideo();
                // Background image
                try
                {
                    var bmp = LoadImage(filePath);
                    _output.SetBackground(bmp, Stretch.Uniform);
                    _confidenceWindow?.SetBackground(bmp, Stretch.Uniform);
                    _output.ShowText(""); // Clear any left over text

                    var brush = new ImageBrush(bmp) { Stretch = Stretch.Uniform };
                    SecondaryPreviewBorder.Background = brush;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Error showing image: {ex.Message}");
                }
                
                TbSecondaryPreviewContent.Text = "";
            }
            else if (ext is ".ppt" or ".pptx")
            {
                StopSecondaryVideo();
                // Launch PowerPoint presentation
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = filePath,
                        UseShellExecute = true
                    });
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Failed to launch presentation: {ex.Message}");
                }
                TbSecondaryPreviewContent.Text = "";
            }
            else if (ext is ".mp4" or ".avi" or ".mov" or ".wmv" or ".mkv" or ".mp3" or ".wav" or ".aac" or ".wma" or ".m4a")
            {
                SecondaryPreviewBorder.Visibility = Visibility.Collapsed;
                SecondaryVideoPreview.Visibility = Visibility.Visible;
                SecondaryVideoPreview.MediaOpened -= SecondaryVideoPreview_MediaOpened;
                SecondaryVideoPreview.MediaOpened += SecondaryVideoPreview_MediaOpened;
                SecondaryVideoPreview.Source = new Uri(filePath, UriKind.Absolute);
                // Play() is safe here because SecondaryVideoPreview has IsMuted="True" (set in XAML),
                // so the audio device is never opened for this element — no audio pipeline competition
                // with the output window. Play() is required to trigger MediaOpened, which sets
                // _secondaryVideoDuration and shows the progress panel.
                SecondaryVideoPreview.Play();

                // A regular video replaces any live camera feed and any leftover slide text.
                _isLiveFeedPlaying = false;
                _output.ShowText("");

                // The output window gets sole audio ownership and full decode quality.
                // A Multiview Go Live passes the tile's current position so the audience screen
                // joins the video where the operator is watching, not at 0:00.
                if (!preparedOutput) _output.PlayVideo(filePath, startSeconds, startPaused);
                if (_confidenceWindow?.IsVisible == true) _confidenceWindow.PlayVideo(filePath);

                TbSecondaryPreviewContent.Text = "";
            }
            else
            {
                StopSecondaryVideo();
                SecondaryPreviewBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0D1117"));
                TbSecondaryPreviewContent.Text = "";
            }

            SetLiveTextOwner(null);
            UpdateOverlayButtonsVisibility();
            UpdateConfidenceLive();
            UpdateConfidenceNext();
            _multiviewWindow?.SetLive(_output.IsVisible ? filePath : null);
        }

        // ── Primary monitor transport controls ────────────────────────────────

        private void OnMediaPlay()
        {
            if (_previewBar.PrimaryWebPreview.Visibility == Visibility.Visible)
            {
                SendPrimaryWebPreviewCommand("play");
                return;
            }

            PrimaryVideoPreview.Play();
        }

        private void OnMediaPause()
        {
            if (_previewBar.PrimaryWebPreview.Visibility == Visibility.Visible)
            {
                SendPrimaryWebPreviewCommand("pause");
                return;
            }

            PrimaryVideoPreview.Pause();
        }

        private void OnMediaRewind()
        {
            if (_previewBar.PrimaryWebPreview.Visibility == Visibility.Visible)
            {
                SendPrimaryWebPreviewCommand("seek", -10);
                return;
            }

            var currentPos = PrimaryVideoPreview.Visibility == Visibility.Visible
                ? PrimaryVideoPreview.Position
                : TimeSpan.Zero;

            var targetPos = currentPos > TimeSpan.FromSeconds(10)
                ? currentPos - TimeSpan.FromSeconds(10)
                : TimeSpan.Zero;

            PrimaryVideoPreview.Position = targetPos;
        }

        private void OnMediaForward()
        {
            if (_previewBar.PrimaryWebPreview.Visibility == Visibility.Visible)
            {
                SendPrimaryWebPreviewCommand("seek", 10);
                return;
            }

            var currentPos = PrimaryVideoPreview.Visibility == Visibility.Visible
                ? PrimaryVideoPreview.Position
                : TimeSpan.Zero;

            PrimaryVideoPreview.Position = currentPos + TimeSpan.FromSeconds(10);
        }

        // ── Secondary monitor transport controls ──────────────────────────────

        private void OnMediaPlaySecondary()
        {
            if(_previewBar.SecondaryWebPreview.Visibility==Visibility.Visible) _ = _previewBar.SecondaryWebPreview.CoreWebView2?.ExecuteScriptAsync("window.goPresenterControl && window.goPresenterControl('play');");
            // Both preview (muted, position tracking) and output (audio owner) resume together
            SecondaryVideoPreview.Play();
            _output.ResumeVideo();
            _confidenceWindow?.ResumeVideo();
        }

        private void OnMediaPauseSecondary()
        {
            if(_previewBar.SecondaryWebPreview.Visibility==Visibility.Visible) _ = _previewBar.SecondaryWebPreview.CoreWebView2?.ExecuteScriptAsync("window.goPresenterControl && window.goPresenterControl('pause');");
            // Both preview (muted) and output pause together
            SecondaryVideoPreview.Pause();
            _output.PauseVideo();
            _confidenceWindow?.PauseVideo();
        }

        private void OnMediaRewindSecondary()
        {
            if (_output.IsWebVideoActive)
            {
                _ = _previewBar.SecondaryWebPreview.CoreWebView2?.ExecuteScriptAsync("window.goPresenterControl && window.goPresenterControl('seek', -10);");
                _output.SeekVideo(TimeSpan.FromSeconds(-10));
                return;
            }

            var currentPos = _output.VideoPosition;
            var targetPos = currentPos > TimeSpan.FromSeconds(10)
                ? currentPos - TimeSpan.FromSeconds(10)
                : TimeSpan.Zero;
            // Sync both: preview for progress tracking, output for actual playback
            SecondaryVideoPreview.Position = targetPos;
            _output.SetVideoPosition(targetPos);
            _confidenceWindow?.SetVideoPosition(targetPos);
        }

        private void OnMediaForwardSecondary()
        {
            if (_output.IsWebVideoActive)
            {
                _ = _previewBar.SecondaryWebPreview.CoreWebView2?.ExecuteScriptAsync("window.goPresenterControl && window.goPresenterControl('seek', 10);");
                _output.SeekVideo(TimeSpan.FromSeconds(10));
                return;
            }

            var currentPos = _output.VideoPosition;
            var targetPos = currentPos + TimeSpan.FromSeconds(10);
            // Sync both: preview for progress tracking, output for actual playback
            SecondaryVideoPreview.Position = targetPos;
            _output.SetVideoPosition(targetPos);
            _confidenceWindow?.SetVideoPosition(targetPos);
        }

        private void OnPresentationPreview(string slidePath)
        {
            StopPrimaryVideo();
            _primaryFullContent = "PPT:" + slidePath;
            TbPrimaryPreviewContent.Text = "";
            
            try
            {
                var brush = new ImageBrush(LoadImage(slidePath)) { Stretch = Stretch.Uniform };
                PrimaryPreviewBorder.Background = brush;
            }
            catch { }
            UpdateConfidenceNext();
        }

        private void OnPresentationOutput(string slidePath)
        {
            EnsureNotBlackout();
            
            StopSecondaryVideo();
            _isSecondaryCleared = false;
            _secondaryFullContent = "PPT:" + slidePath;
            try
            {
                var bmp = LoadImage(slidePath);
                _output.SetBackground(bmp, Stretch.Uniform);
                    _confidenceWindow?.SetBackground(bmp, Stretch.Uniform);
                _output.ShowText(""); 

                var brush = new ImageBrush(bmp) { Stretch = Stretch.Uniform };
                SecondaryPreviewBorder.Background = brush;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error showing slide: {ex.Message}");
            }

            TbSecondaryPreviewContent.Inlines.Clear();
            TbSecondaryPreviewContent.Text = "";
            SetLiveTextOwner(null);
            UpdateOverlayButtonsVisibility();
            UpdateConfidenceLive();
            UpdateConfidenceNext();
        }

        private void OnThemeOutput(Theme theme)
        {
            StopSecondaryVideo();
            // Set the output window styling based on the theme
            try
            {
                if (!string.IsNullOrWhiteSpace(theme.BackgroundImagePath))
                {
                    var brush = new ImageBrush(LoadImage(theme.BackgroundImagePath)) { Stretch = Stretch.UniformToFill };
                    _output.SetBackground(LoadImage(theme.BackgroundImagePath));
                    _confidenceWindow?.SetBackground(LoadImage(theme.BackgroundImagePath));
                    SecondaryPreviewBorder.Background = brush;
                }
                else
                {
                    _output.SetBackground(null);
                    _confidenceWindow?.SetBackground(null);
                    var defaultBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0D1117"));
                    SecondaryPreviewBorder.Background = defaultBrush;
                }
                

            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error applying theme: {ex.Message}");
            }
            
            UpdateOverlayButtonsVisibility();
        }

        // ── Preview-bar controls ──────────────────────────────────────────────

        private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                if (e.OriginalSource is System.Windows.Controls.TextBox)
                    return;

                if (MainContentArea.Content is MediaView ||
                    MainContentArea.Content is AnnouncementsView ||
                    MainContentArea.Content is SongsView ||
                    MainContentArea.Content is ScriptureView ||
                    MainContentArea.Content is PresentationsView)
                {
                    // The view handles Enter itself — but only when focus is inside it. Focus can be
                    // lost when picking a schedule item moves the schedule between sections, so in that
                    // case take the preview live from here instead of swallowing the key.
                    var focused = System.Windows.Input.Keyboard.FocusedElement as DependencyObject;
                    bool focusInView = focused is Visual fv &&
                        (((Visual)MainContentArea.Content).IsAncestorOf(fv) ||
                         GlobalPreviewContainer.IsAncestorOf(fv) || GlobalLiveContainer.IsAncestorOf(fv));
                    if (focusInView || focused is System.Windows.Controls.Primitives.ButtonBase or ComboBox)
                        return;
                }

                BtnLivePrimary_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (e.Key == System.Windows.Input.Key.M && (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) == System.Windows.Input.ModifierKeys.Control)
            {
                if (e.OriginalSource is System.Windows.Controls.TextBox)
                    return;

                OpenMultiview();
                e.Handled = true;
            }
            else if (e.Key == System.Windows.Input.Key.B && (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) == System.Windows.Input.ModifierKeys.Control)
            {
                if (e.OriginalSource is System.Windows.Controls.TextBox)
                    return;

                BtnBlackout_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (e.Key == System.Windows.Input.Key.C && (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) == System.Windows.Input.ModifierKeys.Control)
            {
                if (e.OriginalSource is System.Windows.Controls.TextBox)
                    return;

                if (_isSecondaryCleared && _spotifyLiveDeck == null)
                {
                    BtnLiveSecondary_Click(this, new RoutedEventArgs());
                }
                else
                {
                    BtnClearSecondary_Click(this, new RoutedEventArgs());
                }
                e.Handled = true;
            }
            else if (e.Key == System.Windows.Input.Key.E && (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) == System.Windows.Input.ModifierKeys.Control)
            {
                if (e.OriginalSource is System.Windows.Controls.TextBox)
                    return;

                // Ctrl+E: open the emergency alert panel
                BtnEmergency_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
            // F1–F6: quick section switching (ProPresenter-style)
            else if (e.OriginalSource is not System.Windows.Controls.TextBox)
            {
                string? section = e.Key switch
                {
                    System.Windows.Input.Key.F1 => "Songs",
                    System.Windows.Input.Key.F2 => "Scripture",
                    System.Windows.Input.Key.F3 => "Announcements",
                    System.Windows.Input.Key.F4 => "Media",
                    System.Windows.Input.Key.F5 => "Presentations",
                    System.Windows.Input.Key.F6 => "Themes",
                    _ => null
                };
                if (section != null)
                {
                    NavigateToSection(section);
                    e.Handled = true;
                }
            }
        }

        private void BtnLivePrimary_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_primaryFullContent)) return;

            if (_primaryFullContent.StartsWith("MEDIA:"))
            {
                OnMediaOutput(_primaryFullContent.Substring(6));
                if (MainContentArea.Content is MediaView mv) mv.MakeLive(_primaryFullContent.Substring(6));
            }
            else if (_primaryFullContent.StartsWith("ANN:"))
            {
                if (_primaryAnnouncement != null)
                {
                    OnAnnouncementOutput(_primaryAnnouncement);
                    if (MainContentArea.Content is AnnouncementsView av) av.MakeLive(_primaryAnnouncement);
                }
            }
            else if (_primaryFullContent.StartsWith("PPT:"))
            {
                string slidePath = _primaryFullContent.Substring(4);
                OnPresentationOutput(slidePath);
                if (MainContentArea.Content is PresentationsView pv) pv.MakeLive(slidePath);
            }
            else
            {
                if (MainContentArea.Content is SongsView or ScriptureView)
                    SetLiveTextOwner(MainContentArea.Content);
                OnSendToOutput(_primaryFullContent, _primaryColorHex, _primaryFontSize, _primaryReferenceText, _primaryReferenceColorHex, _primaryReferenceFontSize);
                if (MainContentArea.Content is SongsView sv) sv.MakeLive(_primaryFullContent);
                else if (MainContentArea.Content is ScriptureView scv) scv.MakeLive(_primaryFullContent);
            }
        }

        private void BtnClearPrimary_Click(object sender, RoutedEventArgs e)
        {
            _primaryFullContent = null;
            PrimaryVideoPreview.Visibility = Visibility.Collapsed;
            PrimaryVideoPreview.Stop();
            PrimaryVideoPreview.Close();
            PrimaryVideoPreview.Source = null;
            PrimaryPreviewBorder.Visibility = Visibility.Visible;
            RestorePrimaryPreviewBackground();
            TbPrimaryPreviewContent.Inlines.Clear();
            TbPrimaryPreviewContent.Text = "No slide selected";
            TbPrimaryPreviewContent.Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x94, 0x9E));
            TbPrimaryPreviewContent.FontSize = 13;
            UpdateConfidenceNext();
        }

        private void BtnLiveSecondary_Click(object sender, RoutedEventArgs e)
        {
            // After a Clear, restore whatever was live before it (Ctrl+C toggles).
            var content = _secondaryFullContent;
            object? owner = _liveTextOwner;
            if (_isSecondaryCleared && _clearedSecondaryContent != null)
            {
                content = _clearedSecondaryContent;
                owner   = _clearedLiveTextOwner;
            }
            if (string.IsNullOrEmpty(content) || content == LiveFeedOverlayMarker) return;

            if (content.StartsWith("MEDIA:"))
            {
                OnMediaOutput(content.Substring(6));
            }
            else if (content.StartsWith("ANN:"))
            {
                if (_secondaryAnnouncement != null)
                {
                    OnAnnouncementOutput(_secondaryAnnouncement);
                }
            }
            else if (content.StartsWith("PPT:"))
            {
                string slidePath = content.Substring(4);
                OnPresentationOutput(slidePath);
                _presentationsView?.MakeLive(slidePath);
            }
            else
            {
                SetLiveTextOwner(owner);
                OnSendToOutput(content, _secondaryColorHex, _secondaryFontSize, _secondaryReferenceText, _secondaryReferenceColorHex, _secondaryReferenceFontSize);
            }
            _clearedSecondaryContent = null;
            _clearedLiveTextOwner = null;
        }

        private void BtnClearSecondary_Click(object sender, RoutedEventArgs e)
        {
            StopSpotifyLive();
            CancelPendingOutput();
            ClearSecondaryOutput();
        }

        private void ClearSecondaryOutput(bool clearFeed = false)
        {
            bool isOverlay = _isLiveFeedPlaying;

            if (!clearFeed && isOverlay && _secondaryFullContent != null && !_secondaryFullContent.StartsWith("MEDIA:", StringComparison.OrdinalIgnoreCase) && !_secondaryFullContent.StartsWith("ANN:", StringComparison.OrdinalIgnoreCase))
            {
                // Only clear the text layer; the live feed keeps running.
                _output.ClearOverlay();
                SetLiveTextOwner(null);
                TbSecondaryPreviewContent.Inlines.Clear();
                TbSecondaryPreviewContent.Text = "MEDIA ACTIVE";
                TbSecondaryPreviewContent.Foreground = Brushes.White;
                TbSecondaryPreviewContent.FontSize = 13;
                _secondaryFullContent = LiveFeedOverlayMarker; // Allows next click to bypass and clear video
                UpdateConfidenceLive();
                return;
            }

            // Remember what was live so Ctrl+C / "Live" can bring it straight back.
            if (!_isSecondaryCleared && !string.IsNullOrEmpty(_secondaryFullContent) && _secondaryFullContent != LiveFeedOverlayMarker)
            {
                _clearedSecondaryContent = _secondaryFullContent;
                _clearedLiveTextOwner    = _liveTextOwner;
            }
            _isSecondaryCleared = true;
            SetLiveTextOwner(null);

            StopSecondaryVideo();
            _output.Clear();
            // Clearing the audience screen must also release the Multiview live tile,
            // otherwise its Go Live button stays disabled and its transport has no target.
            _multiviewWindow?.SetLive(null);

            // Re-apply default theme to output screen and secondary preview
            RestoreSecondaryPreviewBackground();

            TbSecondaryPreviewContent.Inlines.Clear();
            TbSecondaryPreviewContent.Text = string.Empty;
            TbSecondaryPreviewContent.Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x94, 0x9E));
            TbSecondaryPreviewContent.FontSize = 13;

            _secondaryFullContent = null;
            UpdateOverlayButtonsVisibility();
            UpdateConfidenceLive();
            UpdateConfidenceNext();
        }

        // ── Live text ownership ───────────────────────────────────────────────

        private const string LiveFeedOverlayMarker = "MEDIA:active";
        private object? _liveTextOwner;
        private string? _clearedSecondaryContent;
        private object? _clearedLiveTextOwner;

        /// <summary>
        /// Records which view (Songs / Scripture) currently owns the live text. Only the
        /// owner may push implicit updates (font/colour/translation changes) to the output,
        /// so changing a style after a Clear — or while another item is live — can no
        /// longer resurrect stale text on the audience or confidence screens.
        /// </summary>
        private void SetLiveTextOwner(object? owner)
        {
            _liveTextOwner = owner;
            if (_songsView != null)     _songsView.OwnsLiveOutput     = ReferenceEquals(owner, _songsView);
            if (_scriptureView != null) _scriptureView.OwnsLiveOutput = ReferenceEquals(owner, _scriptureView);
        }

        private void BtnBlackout_Click(object sender, RoutedEventArgs e)
        {
            StopSpotifyLive();
            CancelPendingOutput();
            _isBlackout = !_isBlackout;
            if (_isBlackout)
            {
                _output.Blackout();
                BtnBlackout.Background = new SolidColorBrush(Color.FromRgb(0x27, 0xAE, 0x60));
                BtnBlackout.Content    = "Resume";
                UpdateSecondaryPreviewBlackout();
            }
            else
            {
                _output.ResumeFromBlackout();
                BtnBlackout.Background = new SolidColorBrush(Color.FromRgb(0xE5, 0x3E, 0x3E));
                BtnBlackout.Content    = "Blackout";
                RestoreSecondaryPreviewState();
            }
            UpdateOutputStatus();
            UpdateConfidenceLive();
        }

        // Snapshot of the live preview taken when blackout starts, restored on resume.
        private Brush? _preBlackoutPreviewBrush;
        private bool _preBlackoutVideoVisible;
        private bool _preBlackoutWebVisible;
        private bool _hasPreBlackoutSnapshot;

        private void UpdateSecondaryPreviewBlackout()
        {
            try
            {
                if (!_hasPreBlackoutSnapshot)
                {
                    _preBlackoutPreviewBrush = SecondaryPreviewBorder.Background;
                    _preBlackoutVideoVisible = SecondaryVideoPreview.Visibility == Visibility.Visible;
                    _preBlackoutWebVisible = _previewBar.SecondaryWebPreview.Visibility==Visibility.Visible;
                    _hasPreBlackoutSnapshot  = true;
                }

                var mode = BlackScreenService.GetMode();
                var imgSource = BlackScreenService.GetBlackoutImageSource();

                if (mode == BlackScreenService.ModeImage && imgSource != null)
                {
                    var brush = new ImageBrush(imgSource) { Stretch = BlackScreenService.GetStretch() };
                    SecondaryPreviewBorder.Background = brush;
                    TbSecondaryPreviewContent.Text = "⚫ BLACKOUT / LOGO ACTIVE";
                }
                else
                {
                    SecondaryPreviewBorder.Background = new SolidColorBrush(Colors.Black);
                    TbSecondaryPreviewContent.Text = "⚫ BLACKOUT ACTIVE";
                }

                TbSecondaryPreviewContent.Foreground = new SolidColorBrush(Color.FromArgb(190, 255, 255, 255));
                TbSecondaryPreviewContent.FontSize = 13;
                SecondaryVideoPreview.Visibility = Visibility.Collapsed;
                _previewBar.SecondaryWebPreview.Visibility=Visibility.Collapsed;
                _previewBar.SecondaryTextContainer.Visibility=Visibility.Visible;
                SecondaryPreviewBorder.Visibility = Visibility.Visible;
            }
            catch { }
        }

        private void RestoreSecondaryPreviewState()
        {
            try
            {
                // Only restore the operator's preview panel. The output window kept its
                // content underneath the blackout overlay, so it must not be touched here
                // (re-applying the theme would wipe a live slide/image and stop video).
                if (_hasPreBlackoutSnapshot)
                {
                    SecondaryPreviewBorder.Background = _preBlackoutPreviewBrush;
                    if(_preBlackoutWebVisible) { _previewBar.SecondaryWebPreview.Visibility=Visibility.Visible;_previewBar.SecondaryTextContainer.Visibility=Visibility.Collapsed;SecondaryPreviewBorder.Visibility=Visibility.Collapsed; }
                    if (_preBlackoutVideoVisible)
                    {
                        SecondaryVideoPreview.Visibility = Visibility.Visible;
                        SecondaryPreviewBorder.Visibility = Visibility.Collapsed;
                    }
                }
                _hasPreBlackoutSnapshot = false;
                _preBlackoutPreviewBrush = null;

                if (_isSecondaryCleared || string.IsNullOrEmpty(_secondaryFullContent))
                {
                    TbSecondaryPreviewContent.Text = string.Empty;
                    TbSecondaryPreviewContent.Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x94, 0x9E));
                    TbSecondaryPreviewContent.FontSize = 13;
                }
                else if (_secondaryFullContent.StartsWith("MEDIA:"))
                {
                    TbSecondaryPreviewContent.Text = "▶ " + System.IO.Path.GetFileName(_secondaryFullContent.Substring(6));
                    TbSecondaryPreviewContent.Foreground = new SolidColorBrush(Color.FromRgb(0x58, 0xA6, 0xFF));
                }
                else if (_secondaryFullContent.StartsWith("ANN:"))
                {
                    TbSecondaryPreviewContent.Text = _secondaryAnnouncement?.Title ?? "Announcement";
                    TbSecondaryPreviewContent.Foreground = Brushes.White;
                }
                else if (_secondaryFullContent.StartsWith("PPT:"))
                {
                    TbSecondaryPreviewContent.Text = "📊 Presentation: Slide " + System.IO.Path.GetFileNameWithoutExtension(_secondaryFullContent.Substring(4));
                    TbSecondaryPreviewContent.Foreground = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0));
                }
                else
                {
                    TbSecondaryPreviewContent.Text = _secondaryFullContent;
                    TbSecondaryPreviewContent.FontSize = Math.Max(10, Math.Min(32, _secondaryFontSize * 0.35));
                    try
                    {
                        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(_secondaryColorHex));
                        TbSecondaryPreviewContent.Foreground = brush;
                    }
                    catch
                    {
                        TbSecondaryPreviewContent.Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x94, 0x9E));
                    }
                }
            }
            catch { }
        }

        private void EnsureNotBlackout()
        {
            StopSpotifyLive();
            CancelPendingOutput();
            if (_isBlackout)
            {
                _isBlackout = false;
                _hasPreBlackoutSnapshot = false; // new content replaces the snapshot
                _preBlackoutPreviewBrush = null;
                BtnBlackout.Background = new SolidColorBrush(Color.FromRgb(0xE5, 0x3E, 0x3E));
                BtnBlackout.Content    = "Blackout";
                UpdateOutputStatus();
                _confidenceWindow?.SetStatus(null);
            }
        }

        // ── Position-lock helpers ─────────────────────────────────────────────

        private void SubscribeOutputLockEvents()
        {
            // Unsubscribe first to avoid double-subscribing on repeated calls
            UnsubscribeOutputLockEvents();
            _output.LocationChanged += Output_LocationChanged;
            _output.SizeChanged     += Output_SizeChanged;
            _output.StateChanged    += Output_StateChanged;
        }

        private void UnsubscribeOutputLockEvents()
        {
            _output.LocationChanged -= Output_LocationChanged;
            _output.SizeChanged     -= Output_SizeChanged;
            _output.StateChanged    -= Output_StateChanged;
        }

        private void SubscribeConfidenceLockEvents()
        {
            if (_confidenceWindow == null) return;
            UnsubscribeConfidenceLockEvents();
            _confidenceWindow.LocationChanged += Confidence_LocationChanged;
            _confidenceWindow.SizeChanged     += Confidence_SizeChanged;
            _confidenceWindow.StateChanged    += Confidence_StateChanged;
        }

        private void UnsubscribeConfidenceLockEvents()
        {
            if (_confidenceWindow == null) return;
            _confidenceWindow.LocationChanged -= Confidence_LocationChanged;
            _confidenceWindow.SizeChanged     -= Confidence_SizeChanged;
            _confidenceWindow.StateChanged    -= Confidence_StateChanged;
        }

        // Output window snap-back handlers
        private void Output_LocationChanged(object? sender, EventArgs e) => SnapOutput();
        private void Output_SizeChanged(object? sender, SizeChangedEventArgs e) => SnapOutput();
        private void Output_StateChanged(object? sender, EventArgs e)
        {
            if (_output.WindowState != WindowState.Normal)
            {
                _suppressSnap = true;
                _output.WindowState = WindowState.Normal;
                _suppressSnap = false;
            }
            SnapOutput();
        }

        private void SnapOutput()
        {
            if (_suppressSnap || _outputLockedBounds.IsEmpty || !_output.IsVisible) return;
            _suppressSnap = true;
            try { DisplayService.PlaceFullScreen(_output, _outputLockedBounds); }
            finally { _suppressSnap = false; }
        }

        // Confidence window snap-back handlers
        private void Confidence_LocationChanged(object? sender, EventArgs e) => SnapConfidence();
        private void Confidence_SizeChanged(object? sender, SizeChangedEventArgs e) => SnapConfidence();
        private void Confidence_StateChanged(object? sender, EventArgs e)
        {
            if (_confidenceWindow?.WindowState != WindowState.Normal)
            {
                _suppressSnap = true;
                if (_confidenceWindow != null) _confidenceWindow.WindowState = WindowState.Normal;
                _suppressSnap = false;
            }
            SnapConfidence();
        }

        private void SnapConfidence()
        {
            if (_suppressSnap || _confidenceLockedBounds.IsEmpty || _confidenceWindow == null || !_confidenceWindow.IsVisible) return;
            _suppressSnap = true;
            try { DisplayService.PlaceFullScreen(_confidenceWindow, _confidenceLockedBounds); }
            finally { _suppressSnap = false; }
        }

        /// <summary>
        /// Shows a borderless window exactly over <paramref name="pixelBounds"/>, above other windows, without
        /// taking keyboard focus from the operator. Does nothing visible when it is already in place, so it is
        /// safe to call on every status refresh.
        /// </summary>
        private void ShowFullScreen(Window window, System.Windows.Rect pixelBounds, bool topmost = true)
        {
            _suppressSnap = true;
            try
            {
                if (window.WindowState != WindowState.Normal) window.WindowState = WindowState.Normal;
                if (window.Topmost != topmost) window.Topmost = topmost;
                DisplayService.PlaceFullScreen(window, pixelBounds);
                if (!window.IsVisible) window.Show();
                // The first Show can re-apply WPF's own size; settle on the exact pixels again.
                DisplayService.PlaceFullScreen(window, pixelBounds);
            }
            finally { _suppressSnap = false; }
        }

        /// <summary>Shows the current organization/branch in the header badge, or hides it when none is set up yet.
        /// Call again after the Settings page lets the user switch organizations.</summary>
        public void RefreshBranchIndicator()
        {
            if (TenantService.IsConfigured)
            {
                BorderCurrentBranch.Visibility = Visibility.Visible;
                TbCurrentBranch.Text = $"🏢 {LoginDisplayName()}";
                BorderCurrentBranch.ToolTip = $"Organization: {TenantService.OrganizationName}\nLogged in as: {LoginDisplayName()}";
            }
            else
            {
                BorderCurrentBranch.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>
        /// What to show for "who this install is logged in as": the branch name, "Main Organization"
        /// for a deliberate main-organization login (no branch, and none expected — see
        /// <see cref="TenantService.EnsureBranchRegisteredAsync"/>), or "(registering…)" for the
        /// transient legacy-upgrade case where a branch name is known but its id hasn't resolved yet.
        /// </summary>
        private static string LoginDisplayName()
        {
            if (TenantService.BranchId != null) return TenantService.BranchName ?? "";
            return string.IsNullOrEmpty(TenantService.BranchName) ? "Main Organization" : "(registering…)";
        }

        /// <summary>
        /// Places (or hides) the audience output and confidence monitor according to the saved monitor
        /// settings and the displays connected right now, and refreshes the OUTPUT status indicator.
        /// </summary>
        private void UpdateOutputStatus()
        {
            Dispatcher.Invoke(() =>
            {
                var displays   = DisplayService.GetDisplays();
                var control    = LoadMonitorSetting("Control");
                var output     = LoadMonitorSetting("Output");
                var confidence = LoadMonitorSetting("Confidence");
                var layout     = ResolveMonitorLayout(displays, control, output, confidence);

                if (_spotifyLiveDisplay is { } activeSpotifyDisplay)
                {
                    bool stillConnected = DisplayService.Find(displays, activeSpotifyDisplay.DeviceName, activeSpotifyDisplay.DevicePath) != null;
                    if (stillConnected && layout.Output is { } assigned && _spotifyLiveDeck is { } deck)
                    {
                        KeepSpotifyDeckOnOperatorScreen(deck, layout.Control, assigned);
                        if (deck.ShowSpotifyOnTv(assigned.PixelBounds))
                            _spotifyLiveDisplay = assigned;
                        else
                            StopSpotifyLive();
                    }
                    else
                        StopSpotifyLive();
                }

                var outputState = layout.Output == null
                    ? $"none ({layout.OutputStatus})"
                    : $"screen {layout.Output.Number} " +
                      $"{layout.Output.PixelBounds.Width:0}x{layout.Output.PixelBounds.Height:0} " +
                      $"at {layout.Output.PixelBounds.X:0},{layout.Output.PixelBounds.Y:0} ({layout.Output.DeviceName})";
                if (outputState != _lastOutputLogState)
                {
                    _lastOutputLogState = outputState;
                    OutputDiagnostics.Write($"Output layout: {outputState}; displays={displays.Count}");
                }

                RememberMonitorPath("Control", control, layout.Control);
                RememberMonitorPath("Output", output, layout.Output);
                RememberMonitorPath("Confidence", confidence, layout.Confidence);

                if (layout.Output != null)
                {
                    if (_pendingOutput != null && _outputLockedBounds != layout.Output.PixelBounds)
                        CancelPendingOutput();
                    _outputLockedBounds = layout.Output.PixelBounds;
                    bool spotifyLive = _spotifyLiveDeck != null;
                    ShowFullScreen(_output, _outputLockedBounds, topmost: !spotifyLive);
                    if (!spotifyLive) _ = _output.PrepareForDisplayAsync();
                    SubscribeOutputLockEvents();
                }
                else
                {
                    _outputLockedBounds = System.Windows.Rect.Empty;
                    CancelPendingOutput();
                    UnsubscribeOutputLockEvents();
                    _output.Topmost = false;
                    _output.Hide();
                }

                if (_confidenceWindow != null)
                {
                    if (layout.Confidence != null)
                    {
                        bool wasVisible = _confidenceWindow.IsVisible;
                        _confidenceLockedBounds = layout.Confidence.PixelBounds;
                        ShowFullScreen(_confidenceWindow, _confidenceLockedBounds);
                        if (!wasVisible && !_isSecondaryCleared && _secondaryFullContent?.StartsWith("MEDIA:") == true)
                            _confidenceWindow.PlayVideo(_secondaryFullContent.Substring(6), _output.PlaybackSeconds);
                        SubscribeConfidenceLockEvents();
                    }
                    else
                    {
                        _confidenceLockedBounds = System.Windows.Rect.Empty;
                        UnsubscribeConfidenceLockEvents();
                        _confidenceWindow.StopVideo();
                        _confidenceWindow.Topmost = false;
                        _confidenceWindow.Hide();
                    }
                }

                // Keep polling while a chosen screen is missing, so it comes back by itself when reconnected.
                if (layout.OutputMayReconnect || layout.ConfidenceIssue == "not connected")
                {
                    if (!_outputReconnectTimer.IsEnabled) _outputReconnectTimer.Start();
                }
                else
                {
                    _outputReconnectTimer.Stop();
                }

                UpdateMonitorStatusIndicator(layout);
            });
        }

        private void UpdateMonitorStatusIndicator(MonitorLayout layout)
        {
            Color dot;
            string text;
            if (layout.Output == null)
            {
                text = layout.OutputStatus;
                dot  = layout.Conflict != null && layout.OutputStatus == "Same screen as control"
                    ? Color.FromRgb(0xF6, 0xAD, 0x55)   // Orange: needs fixing in Monitors
                    : Color.FromRgb(0x71, 0x80, 0x96);  // Gray
            }
            else if (_isBlackout)
            {
                text = "Blackout";
                dot  = Color.FromRgb(0xE5, 0x3E, 0x3E); // Red
            }
            else
            {
                text = _spotifyLiveDeck != null ? $"Spotify Lyrics (Screen {layout.Output.Number})" : $"Live (Screen {layout.Output.Number})";
                dot  = Color.FromRgb(0x48, 0xBB, 0x78); // Green
            }

            if (layout.ConfidenceIssue != null) text += " · Stage ⚠";

            OutputStatusDot.Fill  = new SolidColorBrush(dot);
            OutputStatusText.Text = text;
            OutputStatusText.ToolTip = string.Join("\n",
                "Audience output: " + (layout.Output?.Label ?? layout.OutputStatus),
                "Confidence monitor: " + (layout.Confidence?.Label ?? (layout.ConfidenceIssue != null ? "⚠ " + layout.ConfidenceIssue : "Off")),
                "Control: " + (layout.Control?.Label ?? "—"),
                layout.Conflict != null ? "\n⚠ " + layout.Conflict + " Change it in 🖥️ Monitors." : "");
        }
        private bool IsSameContent(object? a, object? b)
        {
            if (a == null || b == null) return false;
            if (a.GetType() != b.GetType()) return false;
            
            if (a is Song sa && b is Song sb) return sa.Id == sb.Id;
            if (a is Announcement aa && b is Announcement ab) return aa.Id == ab.Id;
            if (a is MediaItem ma && b is MediaItem mb) return ma.Id == mb.Id;
            if (a is ScripturePassage spa && b is ScripturePassage spb)
            {
                return spa.Book == spb.Book && spa.Chapter == spb.Chapter && 
                       spa.StartVerse == spb.StartVerse && spa.EndVerse == spb.EndVerse &&
                       spa.Translation == spb.Translation;
            }
            return false;
        }

        private void AdvanceScheduleIfLive(object itemThatWentLive)
        {
            if (_currentPreviewedScheduleItem != null && 
                IsSameContent(_currentPreviewedScheduleItem.Item, itemThatWentLive))
            {
                var previousLive = _currentLiveScheduleItem;
                _currentLiveScheduleItem = _currentPreviewedScheduleItem;

                // Songs send their first slide before raising ItemWentLive, so the output may still
                // carry the previous live item's background — correct it now that the live item is known.
                if (!ReferenceEquals(previousLive, _currentLiveScheduleItem))
                    ApplyLiveTextBackground(_currentLiveScheduleItem);

                int liveIndex = SharedScheduleView.Schedule.IndexOf(_currentLiveScheduleItem);
                if (liveIndex >= 0)
                {
                    // Only mark LIVE / NEXT. The preview stays on the live item so the operator can keep
                    // stepping its slides; the next item is previewed when they select it in the schedule.
                    SharedScheduleView.UpdateScheduleMarkers(liveIndex);
                }
            }
            else if (_currentLiveScheduleItem != null &&
                     !IsSameContent(_currentLiveScheduleItem.Item, itemThatWentLive))
            {
                // Something outside the schedule went live — stop applying the old item's background.
                _currentLiveScheduleItem = null;
                ApplyLiveTextBackground(null);
            }
        }

        /// <summary>
        /// Re-applies the live background for text items (songs / scripture) once the live
        /// schedule item changes. Media, announcements and presentations manage their own backgrounds.
        /// </summary>
        private void ApplyLiveTextBackground(ScheduleItem? liveItem)
        {
            if (_isLiveFeedPlaying || _isBlackout) return;
            if (!ReferenceEquals(_liveTextOwner, _songsView) && !ReferenceEquals(_liveTextOwner, _scriptureView)) return;

            if (liveItem?.HasCustomBackground == true)
                ApplyScheduleItemBackground(liveItem, toLive: true);
            else
                RestoreSecondaryPreviewBackground();
        }
    }
}


