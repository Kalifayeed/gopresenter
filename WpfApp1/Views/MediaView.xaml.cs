using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GoPresenter.Helpers;
using GoPresenter.Models;
using GoPresenter.Repositories;

namespace GoPresenter.Views
{
    /// <summary>
    /// Two-pane Media view: list (left) + detail/preview (right).
    /// Exposes <see cref="SendToOutputRequested"/> so MainWindow can push
    /// a media file path to the output screen.
    /// </summary>
    public partial class MediaView : UserControl, IViewProvider
    {
        // ── Events ────────────────────────────────────────────────────────────

        /// <summary>
        /// Raised when the user clicks "Send to Screen".
        /// The argument is the full file path of the selected media item.
        /// </summary>
        public event Action<string>? SendToOutputRequested;
        public event Action<string>? PreviewOutputRequested;

        /// <summary>Raised when the operator right-clicks a link and chooses Queue on Multiview.</summary>
        public event Action<MediaItem>? QueueToMultiviewRequested;

        /// <summary>Raised after an item has been removed from the media library.</summary>
        public event Action<MediaItem>? MediaDeleted;
        
        // Primary monitor transport controls
        public event Action? PlayVideoRequested;
        public event Action? PauseVideoRequested;
        public event Action? RewindVideoRequested;
        public event Action? ForwardVideoRequested;

        // Secondary monitor transport controls (independent)
        public event Action? PlaySecondaryVideoRequested;
        public event Action? PauseSecondaryVideoRequested;
        public event Action? RewindSecondaryVideoRequested;
        public event Action? ForwardSecondaryVideoRequested;

        public event Action<bool>? SelectionStateChanged;
        public event Action<object>? ItemWentLive;

        // Progress/loop events — MainWindow subscribes to drive seek and loop
        public event Action<double>? PrimarySeekRequested;     // 0–100 percent
        public event Action<double>? SecondarySeekRequested;
        public event Action<bool>?   PrimaryLoopChanged;
        public event Action<bool>?   SecondaryLoopChanged;

        // ── Progress state ────────────────────────────────────────────────────

        private bool _primaryDragging;
        private bool _secondaryDragging;

        // ── Public progress API (called by MainWindow's timer) ────────────────

        public void ShowPrimaryProgress()   => PrimaryProgressPanel.Visibility   = Visibility.Visible;
        public void HidePrimaryProgress()
        {
            PrimaryProgressPanel.Visibility  = Visibility.Collapsed;
            PrimaryProgressSlider.Value      = 0;
            TbPrimaryTime.Text               = "0:00 / 0:00";
        }

        public void ShowSecondaryProgress() => SecondaryProgressPanel.Visibility = Visibility.Visible;
        public void HideSecondaryProgress()
        {
            SecondaryProgressPanel.Visibility = Visibility.Collapsed;
            SecondaryProgressSlider.Value     = 0;
            TbSecondaryTime.Text              = "0:00 / 0:00";
        }

        public void UpdatePrimaryProgress(double percent, TimeSpan position, TimeSpan duration)
        {
            if (_primaryDragging) return;
            PrimaryProgressSlider.Value = percent;
            TbPrimaryTime.Text = $"{FormatTime(position)} / {FormatTime(duration)}";
        }

        public void UpdateSecondaryProgress(double percent, TimeSpan position, TimeSpan duration)
        {
            if (_secondaryDragging) return;
            SecondaryProgressSlider.Value = percent;
            TbSecondaryTime.Text = $"{FormatTime(position)} / {FormatTime(duration)}";
        }

        public bool IsPrimaryLoopEnabled   => BtnPrimaryLoop.IsChecked   == true;
        public bool IsSecondaryLoopEnabled => BtnSecondaryLoop.IsChecked == true;

        private static string FormatTime(TimeSpan t)
            => t.TotalHours >= 1
                ? $"{(int)t.TotalHours}:{t.Minutes:D2}:{t.Seconds:D2}"
                : $"{t.Minutes}:{t.Seconds:D2}";

        // ── Slider drag / seek handlers ───────────────────────────────────────

        private void PrimaryProgressSlider_PreviewMouseDown(object sender, MouseButtonEventArgs e)
            => _primaryDragging = true;

        private void PrimaryProgressSlider_PreviewMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_primaryDragging)
                PrimarySeekRequested?.Invoke(PrimaryProgressSlider.Value);
            _primaryDragging = false;
        }

        private void SecondaryProgressSlider_PreviewMouseDown(object sender, MouseButtonEventArgs e)
            => _secondaryDragging = true;

        private void SecondaryProgressSlider_PreviewMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_secondaryDragging)
                SecondarySeekRequested?.Invoke(SecondaryProgressSlider.Value);
            _secondaryDragging = false;
        }

        // ── Loop toggle handlers ──────────────────────────────────────────────

        private void BtnPrimaryLoop_Checked(object sender, RoutedEventArgs e)
            => PrimaryLoopChanged?.Invoke(true);
        private void BtnPrimaryLoop_Unchecked(object sender, RoutedEventArgs e)
            => PrimaryLoopChanged?.Invoke(false);
        private void BtnSecondaryLoop_Checked(object sender, RoutedEventArgs e)
            => SecondaryLoopChanged?.Invoke(true);
        private void BtnSecondaryLoop_Unchecked(object sender, RoutedEventArgs e)
            => SecondaryLoopChanged?.Invoke(false);

        // ── State ─────────────────────────────────────────────────────────────

        private MediaItem? _selected;
        private string? _previewedPath;

        // ── Background music ──────────────────────────────────────────────────

        private MusicSession? _musicPlayer;
        public string MusicAudioReport => _musicPlayer == null ? "Music: not initialized" :
            $"Music: {_musicPlayer.OutputStatus}\nMusic output: {_musicPlayer.OutputName}\n" +
            $"Reported device: {_musicPlayer.ReportedOutputId ?? "not reported"}\n" +
            $"Music level: {_musicPlayer.Volume}%; boost: {_musicPlayer.BoostEnabled}; ReplayGain tags: {_musicPlayer.ReplayGainEnabled}; fade: {_musicPlayer.FadeSeconds:0.0}s\n" +
            $"Music queue: repeat {_musicPlayer.Repeat}; shuffle {_musicPlayer.Shuffle}; auto-next {_musicPlayer.AutoAdvance}; crossfade {_musicPlayer.CrossfadeSeconds:0}s; mixing {_musicPlayer.IsMixing}\n" +
            "Audio backend: DirectSound; video routing is separate.\n" +
            (_musicAudioWindow?.AudioReport ?? "Headphone cue: inactive");
        private MusicDeckWindow? _musicAudioWindow;
        private DispatcherTimer? _musicOutputStatusTimer;
        private string? _musicFolder;
        private bool _musicSeekDragging;
        private bool _musicProgressUpdating;
        private DispatcherTimer? _musicVolumeTimer;
        private int _pendingMusicVolume = MusicPlayer.DefaultVolume;
        private CancellationTokenSource? _musicImportCancellation;

        // ── Construction ──────────────────────────────────────────────────────

        public MediaView()
        {
            InitializeComponent();
            
            // Extract the preview and live panels so MainWindow can host them globally
            if (PrimaryPanelGrid.Parent is Grid parentGrid1)
            {
                parentGrid1.Children.Remove(PrimaryPanelGrid);
            }
            if (SecondaryPanelGrid.Parent is Grid parentGrid2)
            {
                parentGrid2.Children.Remove(SecondaryPanelGrid);
            }
            // Put PanelEmpty inside PrimaryPanelGrid so it shows up in the global preview when nothing is selected
            if (PanelEmpty.Parent is Grid parentGrid3)
            {
                parentGrid3.Children.Remove(PanelEmpty);
                Grid.SetRow(PanelEmpty, 1);
                Grid.SetColumn(PanelEmpty, 0);
                PrimaryPanelGrid.Children.Add(PanelEmpty);
            }

            Loaded += (_, _) => RefreshList();
        }

        public UIElement PreviewPanel => PrimaryPanelGrid;
        public UIElement LivePanel => SecondaryPanelGrid;

        public void OpenDropdown(UIElement target)
        {
            MediaPopup.PlacementTarget = target;
            MediaPopup.IsOpen = true;
        }

        public void AddMedia()  => BtnAdd_Click(this, new RoutedEventArgs());
        public void EditMedia() => BtnDetailEdit_Click(this, new RoutedEventArgs());
        public void DeleteMedia() => BtnDelete_Click(this, new RoutedEventArgs());
        
        public MediaItem? SelectedMedia => _selected;
        
        /// <summary>Focuses the media list so keyboard Enter triggers go-live.</summary>
        public void FocusList() => MediaList.Focus();
        
        public void SelectMedia(MediaItem item)
        {
            // If the list hasn't loaded yet (view just created, Loaded event pending),
            // force a refresh so we can find the item.
            if (MediaList.Items.Count == 0)
            {
                if (item.MediaType == "video" && RbTabVideo != null) RbTabVideo.IsChecked = true;
                else if (item.MediaType == "feed" && RbTabFeed != null) RbTabFeed.IsChecked = true;
                else if (item.MediaType == "image" && RbTabPicture != null) RbTabPicture.IsChecked = true;
                RefreshList();
            }

            var match = MediaList.Items.Cast<MediaItem>().FirstOrDefault(m => m.Id == item.Id);
            if (match == null)
            {
                if ((item.MediaType == "video" || item.MediaType == "link") && RbTabVideo != null) RbTabVideo.IsChecked = true;
                else if (item.MediaType == "feed" && RbTabFeed != null) RbTabFeed.IsChecked = true;
                else if (item.MediaType == "image" && RbTabPicture != null) RbTabPicture.IsChecked = true;
                
                RefreshList();
                match = MediaList.Items.Cast<MediaItem>().FirstOrDefault(m => m.Id == item.Id);
            }

            if (match != null)
            {
                _selected = match;
                MediaList.SelectedItem = match;
                MediaList.ScrollIntoView(match);
                
                // Always invoke preview — MediaList_SelectionChanged only fires on an
                // actual change; if the item was already selected we need this explicit
                // call. Also ensures the primary monitor updates on cross-type transitions.
                PreviewOutputRequested?.Invoke(match.FilePath);
                _previewedPath = match.FilePath;
            }
        }

        public void MakeLive(string? path = null)
        {
            if (_selected != null)
            {
                ShowLiveDetail(_selected);
                ItemWentLive?.Invoke(_selected);
            }
            else if (MediaList.SelectedItem is MediaItem m)
            {
                ShowLiveDetail(m);
                ItemWentLive?.Invoke(m);
            }
        }
        public void Play()    => PlayVideoRequested?.Invoke();
        public void Pause()   => PauseVideoRequested?.Invoke();
        public void Rewind()  => RewindVideoRequested?.Invoke();
        public void Forward() => ForwardVideoRequested?.Invoke();

        // ── List management ───────────────────────────────────────────────────

        private void RefreshList(string? query = null)
        {
            var items = new List<MediaItem>();

            if (RbTabFeed?.IsChecked == true)
            {
                // Virtual item for ATEM Feed
                items.Add(new MediaItem 
                { 
                    Id = "-1", 
                    DisplayName = "Live Feed", 
                    FilePath = "dshow://", 
                    MediaType = "feed", 
                    FileSizeBytes = 0 
                });
            }
            else
            {
                var allItems = string.IsNullOrWhiteSpace(query)
                    ? MediaRepository.GetAll().Where(m => m.MediaType != "presentation").ToList()
                    : MediaRepository.Search(query).Where(m => m.MediaType != "presentation").ToList();

                if (RbTabVideo?.IsChecked == true)
                {
                    items = allItems.Where(m => m.MediaType == "video" || m.MediaType == "link").ToList();
                }
                else
                {
                    items = allItems.Where(m => m.MediaType != "video" && m.MediaType != "feed" && m.MediaType != "link").ToList();
                }
            }

            // Swapping the source clears the selection, which resets _selected — remember it first
            // so the item survives (e.g. one just picked from the schedule before this view appeared).
            var keep = _selected;
            MediaList.ItemsSource = items;
            TbMediaCount.Text     = items.Count == 1 ? "1 item" : $"{items.Count} items";

            // Re-select previously selected item if it still exists
            if (keep != null)
            {
                var match = items.FirstOrDefault(m => m.Id == keep.Id);
                MediaList.SelectedItem = match;
            }
        }

        private void ShowDetail(MediaItem? item)
        {
            _selected = item;

            BtnDelete.IsEnabled = item != null;
            BtnDetailEdit.IsEnabled = item != null;
            SelectionStateChanged?.Invoke(item != null);

            if (item == null)
            {
                PanelEmpty.Visibility  = Visibility.Visible;
                PanelDetail.Visibility = Visibility.Collapsed;
                return;
            }

            // Image/Video/Audio/Link logic
            if (item.MediaType == "image")
            {
                try
                {
                    ImgPreview.Source = new System.Windows.Media.Imaging.BitmapImage(new Uri(item.FilePath, UriKind.Absolute));
                    ImgPreview.Visibility = Visibility.Visible;
                    VideoControlsPanel.Visibility = Visibility.Collapsed;
                }
                catch
                {
                    ImgPreview.Visibility = Visibility.Collapsed;
                    VideoControlsPanel.Visibility = Visibility.Collapsed;
                }
            }
            else if (item.MediaType == "video" || item.MediaType == "audio" || item.MediaType == "link")
            {
                ImgPreview.Visibility = Visibility.Collapsed;
                VideoControlsPanel.Visibility = Visibility.Visible;
            }
            else
            {
                ImgPreview.Visibility = Visibility.Collapsed;
                VideoControlsPanel.Visibility = Visibility.Collapsed;
            }

            PanelEmpty.Visibility  = Visibility.Collapsed;
            PanelDetail.Visibility = Visibility.Visible;
        }

        private void ShowLiveDetail(MediaItem? item)
        {
            if (item == null)
            {
                ImgLiveSecondary.Visibility = Visibility.Collapsed;
                VideoControlsPanelSecondary.Visibility = Visibility.Collapsed;
                return;
            }

            if (item.MediaType == "image")
            {
                try
                {
                    ImgLiveSecondary.Source = new System.Windows.Media.Imaging.BitmapImage(new Uri(item.FilePath, UriKind.Absolute));
                    ImgLiveSecondary.Visibility = Visibility.Visible;
                    VideoControlsPanelSecondary.Visibility = Visibility.Collapsed;
                }
                catch
                {
                    ImgLiveSecondary.Visibility = Visibility.Collapsed;
                    VideoControlsPanelSecondary.Visibility = Visibility.Collapsed;
                }
            }
            else if (item.MediaType == "video" || item.MediaType == "audio" || item.MediaType == "link")
            {
                ImgLiveSecondary.Visibility = Visibility.Collapsed;
                VideoControlsPanelSecondary.Visibility = Visibility.Visible;
            }
            else
            {
                ImgLiveSecondary.Visibility = Visibility.Collapsed;
                VideoControlsPanelSecondary.Visibility = Visibility.Collapsed;
            }
        }

        // ── CRUD handlers ─────────────────────────────────────────────────────

        private void BtnAdd_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new MediaEditDialog(Window.GetWindow(this));
            if (dlg.ShowDialog() != true || dlg.Result is not { } newItem) return;

            try
            {
                MediaRepository.Insert(newItem);   // sets newItem.Id

                _selected = newItem;
                RefreshList(TbSearch.Text);

                MediaList.ScrollIntoView(MediaList.SelectedItem);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to save media item.\n\n{ex.Message}",
                    "Save Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnDetailEdit_Click(object sender, RoutedEventArgs e)
        {
            if (_selected == null) return;
            OpenEditDialog(_selected);
        }

        private void BtnDelete_Click(object sender, RoutedEventArgs e)
        {
            if (_selected == null) return;
            ConfirmDelete(_selected);
        }

        private void BtnDetailDelete_Click(object sender, RoutedEventArgs e)
        {
            if (_selected == null) return;
            ConfirmDelete(_selected);
        }

        private void ConfirmDelete(MediaItem item)
        {
            var confirm = MessageBox.Show(
                $"Delete \"{item.Label}\"?\n\nThis removes the entry from the library only; the file itself is not deleted.",
                "Confirm Delete",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes) return;

            try
            {
                MediaRepository.Delete(item.Id);
                _selected = null;
                ShowDetail(null);
                RefreshList(TbSearch.Text);
                MediaDeleted?.Invoke(item);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to delete media item.\n\n{ex.Message}",
                    "Delete Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OpenEditDialog(MediaItem item)
        {
            var dlg = new MediaEditDialog(Window.GetWindow(this), item);
            if (dlg.ShowDialog() != true || dlg.Result is not { } updated) return;

            try
            {
                MediaRepository.Update(updated);

                _selected = updated;
                RefreshList(TbSearch.Text);

                // Refresh detail pane from DB to reflect saved state
                ShowDetail(MediaRepository.GetById(updated.Id));
                MediaList.ScrollIntoView(MediaList.SelectedItem);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to update media item.\n\n{ex.Message}",
                    "Save Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        public void RefreshPreview()
        {
            if (_selected != null)
            {
                PreviewOutputRequested?.Invoke(_selected.FilePath);
                _previewedPath = _selected.FilePath;
            }
            else if (MediaList.Items.Count > 0 && MediaList.SelectedItem is MediaItem item)
            {
                PreviewOutputRequested?.Invoke(item.FilePath);
                _previewedPath = item.FilePath;
            }
        }

        // ── List events ───────────────────────────────────────────────────────

        private void MediaList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ShowDetail(MediaList.SelectedItem as MediaItem);
            
            if (_selected != null)
            {
                PreviewOutputRequested?.Invoke(_selected.FilePath);
                _previewedPath = _selected.FilePath;
            }
        }

        private void MediaList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var item = ItemsControl.ContainerFromElement(MediaList, e.OriginalSource as DependencyObject) as ListBoxItem;
            if (item != null && item.DataContext is MediaItem m)
            {
                if (MediaList.SelectedItem == m)
                {
                    ShowDetail(m);
                    PreviewOutputRequested?.Invoke(m.FilePath);
                    _previewedPath = m.FilePath;
                }
            }
        }

        private void MediaList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            var container = ItemsControl.ContainerFromElement(MediaList, e.OriginalSource as DependencyObject) as ListBoxItem;
            if (container?.DataContext is MediaItem item)
            {
                _selected = item;
                MediaList.SelectedItem = item;
                ShowDetail(item);
            }
        }

        private void MediaContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            bool canQueue = _selected != null
                && (_selected.MediaType == "link" || _selected.MediaType == "video");
            MenuQueueMultiview.IsEnabled = canQueue;
            MenuQueueMultiview.ToolTip = canQueue
                ? "Jump to this video in the Multiview picker"
                : "Only videos and video links can play in Multiview";
        }

        private void MenuQueueMultiview_Click(object sender, RoutedEventArgs e)
        {
            if (_selected != null)
                QueueToMultiviewRequested?.Invoke(_selected);
        }

        private void MediaList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (_selected != null)
                OpenEditDialog(_selected);
        }

        private void TbSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            RefreshList(TbSearch.Text);
        }

        private void UserControl_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && e.OriginalSource is not TextBox)
            {
                if (_selected != null)
                {
                    if (_previewedPath != _selected.FilePath)
                    {
                        // First enter: display to primary monitor
                        PreviewOutputRequested?.Invoke(_selected.FilePath);
                        _previewedPath = _selected.FilePath;
                    }
                    else
                    {
                        // Second enter: display to secondary monitor
                        ShowLiveDetail(_selected);
                        SendToOutputRequested?.Invoke(_selected.FilePath);
                        ItemWentLive?.Invoke(_selected);
                    }
                    e.Handled = true;
                }
                else if (MediaList.SelectedItem is MediaItem item)
                {
                    if (_previewedPath != item.FilePath)
                    {
                        PreviewOutputRequested?.Invoke(item.FilePath);
                        _previewedPath = item.FilePath;
                    }
                    else
                    {
                        ShowLiveDetail(item);
                        SendToOutputRequested?.Invoke(item.FilePath);
                        ItemWentLive?.Invoke(item);
                    }
                    e.Handled = true;
                }
            }
        }

        private void BtnRewind_Click(object sender, RoutedEventArgs e) => RewindVideoRequested?.Invoke();
        private void BtnPlay_Click(object sender, RoutedEventArgs e) => PlayVideoRequested?.Invoke();
        private void BtnPause_Click(object sender, RoutedEventArgs e) => PauseVideoRequested?.Invoke();
        private void BtnForward_Click(object sender, RoutedEventArgs e) => ForwardVideoRequested?.Invoke();

        private void BtnRewindSecondary_Click(object sender, RoutedEventArgs e) => RewindSecondaryVideoRequested?.Invoke();
        private void BtnPlaySecondary_Click(object sender, RoutedEventArgs e) => PlaySecondaryVideoRequested?.Invoke();
        private void BtnPauseSecondary_Click(object sender, RoutedEventArgs e) => PauseSecondaryVideoRequested?.Invoke();
        private void BtnForwardSecondary_Click(object sender, RoutedEventArgs e) => ForwardSecondaryVideoRequested?.Invoke();

        // ── Background music ──────────────────────────────────────────────────

        /// <summary>
        /// Stops and releases the background music player on application shutdown.
        /// The player lives in this view (not OutputWindow), so it keeps playing while
        /// the operator moves between Songs, Scripture and the other sections.
        /// </summary>
        public void CloseMusicPlayer()
        {
            _musicAudioWindow?.Close();
            _musicAudioWindow = null;
            _musicOutputStatusTimer?.Stop();
            _musicImportCancellation?.Cancel();
            _musicVolumeTimer?.Stop();
            _musicVolumeTimer = null;

            var player = _musicPlayer;
            _musicPlayer = null;

            try { player?.Dispose(); } catch { }
        }

        /// <summary>Creates the LibVLC music player on first use and restores saved settings.</summary>
        private void EnsureMusicPlayer()
        {
            if (_musicPlayer != null)
                return;

            try
            {
                var player = new MusicSession();
                var savedMusicSettings = SettingsRepository.GetValues();
                string? ReadMusicSetting(string key) => savedMusicSettings.TryGetValue(key,out var value) ? value : null;
                player.TrackChanged += path =>
                    Dispatcher.BeginInvoke(new Action(() => OnMusicTrackChanged(path)));
                player.PlayStateChanged += playing =>
                    Dispatcher.BeginInvoke(new Action(() => OnMusicPlayStateChanged(playing)));
                player.ProgressChanged += (position, duration) =>
                    Dispatcher.BeginInvoke(new Action(() => OnMusicProgress(position, duration)));
                player.PlaylistChanged += () =>
                    Dispatcher.BeginInvoke(new Action(RefreshMusicPlaylist));
                player.PlaybackFailed += message => Dispatcher.BeginInvoke(new Action(() =>
                {
                    TbMusicSubtitle.Text = message;
                    AppLog.Write("music", message);
                }));

                _musicPlayer = player;
                player.TrimSilence = !bool.TryParse(ReadMusicSetting("MusicTrimSilence"),out bool trimSilence) || trimSilence;
                if (Enum.TryParse<MusicRepeatMode>(ReadMusicSetting("MusicRepeat"), out var repeat)) player.Repeat = repeat;
                player.Shuffle = bool.TryParse(ReadMusicSetting("MusicShuffle"), out bool shuffle) && shuffle;
                player.AutoAdvance = !bool.TryParse(ReadMusicSetting("MusicAutoAdvance"), out bool autoNext) || autoNext;
                if (double.TryParse(ReadMusicSetting("MusicCrossfadeSeconds"), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double crossfade)) player.CrossfadeSeconds = crossfade;

                player.BoostEnabled = bool.TryParse(ReadMusicSetting("MusicBoostEnabled"), out bool boost) && boost;
                if (double.TryParse(ReadMusicSetting("MusicFadeSeconds"), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double fade)) player.FadeSeconds = fade;
                player.SetReplayGain(bool.TryParse(ReadMusicSetting("MusicReplayGain"), out bool replay) && replay);
                player.SelectOutput(ReadMusicSetting("MusicOutputId") ?? "", ReadMusicSetting("MusicOutputName") ?? "Follow Windows default");
                int volume = MusicPlayer.DefaultVolume;
                if (int.TryParse(ReadMusicSetting("MusicVolume"), out int savedVolume))
                    volume = Math.Clamp(savedVolume, 0, MusicPlayer.MaximumVolume);

                player.Volume = volume;
                volume = player.Volume;
                _pendingMusicVolume = volume;
                player.SetTone(ReadMusicSetting("MusicTone") ?? "Flat");
                MusicVolume.Maximum = player.BoostEnabled ? MusicPlayer.MaximumVolume : 100;
                MusicVolume.Value = volume;
                TbMusicVolume.Text = $"{volume}%";
                _musicOutputStatusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                _musicOutputStatusTimer.Tick += (_, _) => TbMusicOutput.Text = player.OutputStatus;
                _musicOutputStatusTimer.Start();

                var folder = ReadMusicSetting("MusicFolder");
                if (!string.IsNullOrWhiteSpace(folder))
                    LoadMusicFolder(folder, persist: false);
                else
                    TbMusicSubtitle.Text = "Open a folder to build a playlist";
            }
            catch (Exception ex)
            {
                _musicPlayer?.Dispose();
                _musicPlayer = null;
                TbMusicTitle.Text = "Music player unavailable";
                TbMusicSubtitle.Text = ex.Message;
            }
        }

        private async void LoadMusicFolder(string folder, bool persist = true)
        {
            EnsureMusicPlayer();
            var player = _musicPlayer;
            if (player == null)
                return;

            _musicImportCancellation?.Cancel();
            var cancellation = new CancellationTokenSource();
            _musicImportCancellation = cancellation;
            try
            {
                TbMusicSubtitle.Text = "Scanning music folder… Current playback continues until loading finishes.";
                var files = await Task.Run(() => MusicLibrary.Scan(folder, cancellation.Token), cancellation.Token);
                if (cancellation.IsCancellationRequested || !ReferenceEquals(player, _musicPlayer)) return;
                player.SetPlaylist(files);
                _musicFolder = folder;

                if (persist)
                {
                    try { SettingsRepository.SetValue("MusicFolder", folder); } catch { }
                }

                RefreshMusicPlaylist();
                TbMusicSubtitle.Text = player.Playlist.Count == 0
                    ? "No supported music files in this folder"
                    : $"{player.Playlist.Count} tracks loaded from {Path.GetFileName(folder)}";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                AppLog.Write("music", "Folder import failed.", ex);
                MessageBox.Show(
                    $"Could not read music from that folder.\n\n{ex.Message}",
                    "Music", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                if (ReferenceEquals(_musicImportCancellation, cancellation)) _musicImportCancellation = null;
                cancellation.Dispose();
            }
        }

        private void MusicToneMenu_Click(object sender, RoutedEventArgs args)
        {
            if (sender is not Button button || button.ContextMenu == null) return;
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.IsOpen = true;
        }

        private void MusicAudio_Click(object sender, RoutedEventArgs args) => OpenMusicDeck();

        internal event Action<MusicDeckWindow>? MusicDeckOpened;
        internal MusicDeckWindow? MusicDeck => _musicAudioWindow;

        internal void OpenMusicDeck()
        {
            var openWatch=System.Diagnostics.Stopwatch.StartNew();
            EnsureMusicPlayer();
            if (_musicPlayer == null) return;
            if (_musicAudioWindow != null)
            {
                if (_musicAudioWindow.WindowState == WindowState.Minimized)
                    _musicAudioWindow.WindowState = WindowState.Normal;
                _musicAudioWindow.Activate();
                return;
            }
            _musicAudioWindow = new MusicDeckWindow(_musicPlayer,
                () => MusicList.SelectedIndex >= 0 && MusicList.SelectedIndex < _musicPlayer.Playlist.Count
                    ? _musicPlayer.Playlist[MusicList.SelectedIndex] : null,
                () =>
                {
                    MusicVolume.Maximum = _musicPlayer.BoostEnabled ? MusicPlayer.MaximumVolume : 100;
                    MusicVolume.Value = _musicPlayer.Volume;
                    TbMusicVolume.Text = $"{_musicPlayer.Volume}%";
                }, () => BtnMusicFolder_Click(this, new RoutedEventArgs())) { Owner = Window.GetWindow(this) };
            _musicAudioWindow.Closed += (_, _) => _musicAudioWindow = null;
            MusicDeckOpened?.Invoke(_musicAudioWindow);
            _musicAudioWindow.ContentRendered += (_,_) => AppLog.Write("music",$"Music deck visible after {openWatch.Elapsed.TotalMilliseconds:F0} ms from Deck click (including session/settings).");
            _musicAudioWindow.Show();
        }

        private void MusicTone_Click(object sender, RoutedEventArgs args)
        {
            if (sender is not MenuItem item || item.Tag is not string preset) return;
            try
            {
                EnsureMusicPlayer();
                _musicPlayer?.SetTone(preset);
                SettingsRepository.SetValue("MusicTone", preset);
                TbMusicSubtitle.Text = "Audio tone: " + preset;
            }
            catch (Exception exception)
            {
                AppLog.Write("music", "Tone change failed.", exception);
                TbMusicSubtitle.Text = "Could not change the audio tone.";
            }
        }

        private void RefreshMusicPlaylist()
        {
            var player = _musicPlayer;
            if (player == null)
                return;

            MusicList.ItemsSource = player.Playlist
                .Select(Path.GetFileNameWithoutExtension)
                .ToList();

            if (player.CurrentIndex >= 0 && player.CurrentIndex < MusicList.Items.Count)
            {
                MusicList.SelectedIndex = player.CurrentIndex;
                MusicList.ScrollIntoView(MusicList.SelectedItem);
            }

            TbMediaCount.Text = player.Playlist.Count == 1
                ? "1 song"
                : $"{player.Playlist.Count} songs";
        }

        private void OnMusicTrackChanged(string? path)
        {
            if (string.IsNullOrEmpty(path))
            {
                TbMusicTitle.Text = "No track playing";
                TbMusicPosition.Text = "0:00";
                TbMusicDuration.Text = "0:00";
                MusicSeek.Maximum = 1;
                MusicSeek.Value = 0;
                return;
            }

            TbMusicTitle.Text = Path.GetFileNameWithoutExtension(path);

            var folderName = Path.GetFileName(Path.GetDirectoryName(path));
            TbMusicSubtitle.Text = string.IsNullOrWhiteSpace(folderName)
                ? "Background music"
                : $"Background music · {folderName}";

            var player = _musicPlayer;
            if (player != null && player.CurrentIndex >= 0 && player.Playlist.Count > 0)
            {
                MusicList.SelectedIndex = player.CurrentIndex;
                MusicList.ScrollIntoView(MusicList.SelectedItem);
            }
        }

        private void OnMusicPlayStateChanged(bool playing)
        {
            BtnMusicPlay.Content = playing ? "⏸" : "▶";
        }

        private void OnMusicProgress(TimeSpan position, TimeSpan duration)
        {
            _musicProgressUpdating = true;
            try
            {
                if (duration.TotalSeconds > 0)
                {
                    MusicSeek.Maximum = duration.TotalSeconds;

                    if (!_musicSeekDragging)
                        MusicSeek.Value = Math.Clamp(position.TotalSeconds, 0, duration.TotalSeconds);
                }
                else if (!_musicSeekDragging)
                {
                    MusicSeek.Maximum = 1;
                    MusicSeek.Value = 0;
                }
            }
            finally
            {
                _musicProgressUpdating = false;
            }

            TbMusicPosition.Text = FormatTime(position);
            TbMusicDuration.Text = FormatTime(duration);
        }

        private void BtnMusicFolder_Click(object sender, RoutedEventArgs e)
        {
            EnsureMusicPlayer();

            var dialog = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "Choose a music folder",
                Multiselect = false
            };

            if (!string.IsNullOrWhiteSpace(_musicFolder) && Directory.Exists(_musicFolder))
                dialog.InitialDirectory = _musicFolder;

            if (dialog.ShowDialog(Window.GetWindow(this)) == true)
                LoadMusicFolder(dialog.FolderName);
        }

        private void BtnMusicPlay_Click(object sender, RoutedEventArgs e)
        {
            EnsureMusicPlayer();
            var player = _musicPlayer;
            if (player == null)
                return;

            if (!player.IsPlaying && player.CurrentIndex < 0 && MusicList.SelectedIndex >= 0)
                player.PlayAt(MusicList.SelectedIndex);
            else
                player.Toggle();
        }

        private void BtnMusicPrev_Click(object sender, RoutedEventArgs e)
        {
            EnsureMusicPlayer();
            _musicPlayer?.Previous();
        }

        private void BtnMusicNext_Click(object sender, RoutedEventArgs e)
        {
            EnsureMusicPlayer();
            _musicPlayer?.Next();
        }

        private void BtnMusicStop_Click(object sender, RoutedEventArgs e)
        {
            _musicPlayer?.FadeOutAndStop();
            OnMusicPlayStateChanged(false);

            _musicProgressUpdating = true;
            try
            {
                MusicSeek.Value = 0;
            }
            finally
            {
                _musicProgressUpdating = false;
            }

            TbMusicPosition.Text = "0:00";
        }

        private void MusicList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (MusicList.SelectedIndex < 0)
                return;

            EnsureMusicPlayer();
            _musicPlayer?.PlayAt(MusicList.SelectedIndex);
        }

        private void MusicSeek_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_musicProgressUpdating)
                return;

            _musicPlayer?.Seek(TimeSpan.FromSeconds(e.NewValue));
        }

        private void MusicSeek_PreviewMouseDown(object sender, MouseButtonEventArgs e)
            => _musicSeekDragging = true;

        private void MusicSeek_PreviewMouseUp(object sender, MouseButtonEventArgs e)
            => _musicSeekDragging = false;

        private void MusicVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            int volume = (int)Math.Round(e.NewValue);

            if (TbMusicVolume != null)
                TbMusicVolume.Text = $"{volume}%";

            if (_musicPlayer != null)
                _musicPlayer.Volume = volume;

            if (!IsLoaded)
                return;

            _pendingMusicVolume = volume;

            if (_musicVolumeTimer == null)
            {
                _musicVolumeTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(250)
                };
                _musicVolumeTimer.Tick += (_, _) =>
                {
                    _musicVolumeTimer?.Stop();
                    try
                    {
                        SettingsRepository.SetValue("MusicVolume", _pendingMusicVolume.ToString());
                    }
                    catch
                    {
                        // A settings write failure must never interrupt playback.
                    }
                };
            }

            // Debounce: persist only once the operator stops moving the slider.
            _musicVolumeTimer.Stop();
            _musicVolumeTimer.Start();
        }

        private void RbMusicTab_Checked(object sender, RoutedEventArgs e)
        {
            EnsureMusicPlayer();

            if (MusicPane != null)
                MusicPane.Visibility = Visibility.Visible;
            if (MediaList != null)
                MediaList.Visibility = Visibility.Collapsed;
            if (SearchBar != null)
                SearchBar.Visibility = Visibility.Collapsed;
        }

        private void RbMediaType_Checked(object sender, RoutedEventArgs e)
        {
            if (MusicPane != null)
                MusicPane.Visibility = Visibility.Collapsed;
            if (MediaList != null)
                MediaList.Visibility = Visibility.Visible;
            if (SearchBar != null)
                SearchBar.Visibility = Visibility.Visible;

            if (IsLoaded)
            {
                RefreshList(TbSearch.Text);
            }
        }
        
        private void RbTabFeed_Checked(object sender, RoutedEventArgs e)
        {
            if (MusicPane != null)
                MusicPane.Visibility = Visibility.Collapsed;
            if (MediaList != null)
                MediaList.Visibility = Visibility.Visible;
            if (SearchBar != null)
                SearchBar.Visibility = Visibility.Visible;

            if (IsLoaded)
            {
                RefreshList(TbSearch.Text);
            }
        }
    }
}

