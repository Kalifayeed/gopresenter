using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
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
                if (item.MediaType == "video" && RbTabVideo != null) RbTabVideo.IsChecked = true;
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
                    items = allItems.Where(m => m.MediaType == "video").ToList();
                }
                else
                {
                    items = allItems.Where(m => m.MediaType != "video" && m.MediaType != "feed").ToList();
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

            // Image/Video/Audio logic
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
            else if (item.MediaType == "video" || item.MediaType == "audio")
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
            else if (item.MediaType == "video" || item.MediaType == "audio")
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

        private void RbMediaType_Checked(object sender, RoutedEventArgs e)
        {
            if (IsLoaded)
            {
                RefreshList(TbSearch.Text);
            }
        }
        
        private void RbTabFeed_Checked(object sender, RoutedEventArgs e)
        {
            if (IsLoaded)
            {
                RefreshList(TbSearch.Text);
            }
        }
    }
}
