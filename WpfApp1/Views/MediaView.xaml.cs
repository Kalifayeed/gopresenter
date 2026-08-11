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
    public partial class MediaView : UserControl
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

        // ── State ─────────────────────────────────────────────────────────────

        private MediaItem? _selected;
        private string? _previewedPath;

        // ── Construction ──────────────────────────────────────────────────────

        public MediaView()
        {
            InitializeComponent();
            Loaded += (_, _) => RefreshList();
        }

        public void OpenDropdown(UIElement target)
        {
            MediaPopup.PlacementTarget = target;
            MediaPopup.IsOpen = true;
        }

        public void AddMedia() => BtnAdd_Click(this, new RoutedEventArgs());
        public void EditMedia() => BtnDetailEdit_Click(this, new RoutedEventArgs());
        public void DeleteMedia() => BtnDelete_Click(this, new RoutedEventArgs());
        public void Play() => PlayVideoRequested?.Invoke();
        public void Pause() => PauseVideoRequested?.Invoke();
        public void Rewind() => RewindVideoRequested?.Invoke();
        public void Forward() => ForwardVideoRequested?.Invoke();

        // ── List management ───────────────────────────────────────────────────

        private void RefreshList(string? query = null)
        {
            var items = string.IsNullOrWhiteSpace(query)
                ? MediaRepository.GetAll().Where(m => m.MediaType != "presentation").ToList()
                : MediaRepository.Search(query).Where(m => m.MediaType != "presentation").ToList();

            MediaList.ItemsSource = items;
            TbMediaCount.Text     = items.Count == 1 ? "1 item" : $"{items.Count} items";

            // Re-select previously selected item if it still exists
            if (_selected != null)
            {
                var match = items.FirstOrDefault(m => m.Id == _selected.Id);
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

            // Header
            TbDetailTypeIcon.Text = item.TypeIcon;
            TbDetailLabel.Text    = item.Label;
            TbDetailFileName.Text = item.FileName;
            TbDetailType.Text     = item.MediaType.ToUpper();

            // Type badge background
            BorderDetailType.Background = item.MediaType switch
            {
                "image" => new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(0x27, 0x67, 0x49)),
                "audio" => new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(0x1A, 0x36, 0x5D)),
                "presentation" => new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(0x7B, 0x2C, 0xBF)),
                _       => new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(0x0F, 0x34, 0x60))
            };
            TbDetailType.Foreground = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Colors.White);

            // Info rows
            TbInfoPath.Text  = item.FilePath;
            TbInfoSize.Text  = item.FileSizeDisplay;
            TbInfoType.Text  = item.MediaType;
            TbInfoAdded.Text = item.AddedAt.ToLocalTime().ToString("yyyy-MM-dd  HH:mm");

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
                TbInfoPathSecondary.Text = "";
                TbInfoTypeSecondary.Text = "";
                ImgLiveSecondary.Visibility = Visibility.Collapsed;
                VideoControlsPanelSecondary.Visibility = Visibility.Collapsed;
                BorderInfoSecondary.Visibility = Visibility.Collapsed;
                return;
            }

            TbInfoPathSecondary.Text = item.FilePath;
            TbInfoTypeSecondary.Text = item.MediaType;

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
            BorderInfoSecondary.Visibility = Visibility.Visible;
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
    }
}
