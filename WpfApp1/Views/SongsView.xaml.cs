using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GoPresenter.Models;
using GoPresenter.Repositories;

namespace GoPresenter.Views
{
    /// <summary>
    /// Two-pane Songs view: library (left) + queue (center) + slide preview (right).
    ///
    /// Queue behaviour:
    ///   • Songs can be added to the queue from the library or detail panel.
    ///   • Queue order is adjustable via ▲/▼ buttons or drag-and-drop.
    /// </summary>
    public partial class SongsView : UserControl
    {
        // ── Events ────────────────────────────────────────────────────────────

        /// <summary>
        /// Raised when a song should go live on the secondary (audience) monitor.
        /// Argument: full lyrics text, font color, font size.
        /// </summary>
        public event Action<string, string, double>? SendToOutputRequested;

        /// <summary>
        /// Raised to preview the *next* song on the primary (operator) monitor.
        /// Argument: full lyrics text, or null when queue is exhausted, font color, font size.
        /// </summary>
        public event Action<string?, string, double>? PreviewNextRequested;

        /// <summary>
        /// Raised when selection state changes.
        /// </summary>
        public event Action<bool>? SelectionStateChanged;

        // ── State ─────────────────────────────────────────────────────────────

        private Song? _selected;
        private bool  _isSyncing = false;

        /// <summary>The live song queue, bound to <see cref="QueueList"/>.</summary>
        public ObservableCollection<QueueItem> Queue { get; } = new();

        // Drag-and-drop state
        private Point   _dragStart;
        private bool    _isDragging;
        private QueueItem? _dragItem;

        // ── Construction ──────────────────────────────────────────────────────

        public SongsView()
        {
            InitializeComponent();
            QueueList.ItemsSource = Queue;
            Loaded += (_, _) => RefreshList();
        }

        public void OpenDropdown(UIElement target)
        {
            SongsPopup.PlacementTarget = target;
            SongsPopup.IsOpen = true;
        }

        public void AddSong() => BtnAdd_Click(this, new RoutedEventArgs());
        public void EditSong() => BtnEdit_Click(this, new RoutedEventArgs());
        public void DeleteSong() => BtnDelete_Click(this, new RoutedEventArgs());

        public void SetFontSize(double size)
        {
            if (CbFontSize != null)
            {
                foreach (ComboBoxItem item in CbFontSize.Items)
                {
                    if (item.Tag?.ToString() == size.ToString() || item.Content?.ToString() == size.ToString())
                    {
                        CbFontSize.SelectedItem = item;
                        break;
                    }
                }
            }
            UpdateDisplays();
        }

        public void SetFontColor(string hex)
        {
            if (CbFontColor != null)
            {
                foreach (ComboBoxItem item in CbFontColor.Items)
                {
                    if (item.Tag?.ToString() == hex)
                    {
                        CbFontColor.SelectedItem = item;
                        break;
                    }
                }
            }
            UpdateDisplays();
        }

        // ── Library management ────────────────────────────────────────────────

        private void RefreshList(string? query = null)
        {
            var songs = string.IsNullOrWhiteSpace(query)
                ? SongRepository.GetAll()
                : SongRepository.Search(query);

            SongList.ItemsSource = songs;
            TbSongCount.Text     = songs.Count == 1 ? "1 song" : $"{songs.Count} songs";

            if (_selected != null)
            {
                var match = songs.FirstOrDefault(s => s.Id == _selected.Id);
                SongList.SelectedItem = match;
            }
        }

        private void ShowDetail(Song? song)
        {
            _selected = song;

            BtnEdit.IsEnabled        = song != null;
            BtnDelete.IsEnabled      = song != null;
            BtnAddToQueue.IsEnabled  = song != null;
            SelectionStateChanged?.Invoke(song != null);

            if (song == null)
            {
                PanelEmpty.Visibility  = Visibility.Visible;
                PanelDetail.Visibility = Visibility.Collapsed;
                return;
            }

            var slides = song.GetSlides();

            var slidesList = slides
                .Select((text, i) => new { Number = $"#{i + 1}", Text = text })
                .ToList();

            SlidesListPrimary.ItemsSource = slidesList;
            if (slidesList.Count > 0)
            {
                SlidesListPrimary.SelectedIndex = 0;
                var text = slidesList[0].Text;
                PreviewNextRequested?.Invoke(text, GetSelectedColor(), GetSelectedFontSize());
            }
            // Wait for Enter to load to secondary

            PanelEmpty.Visibility  = Visibility.Collapsed;
            PanelDetail.Visibility = Visibility.Visible;
        }

        public void RefreshPreview()
        {
            if (SlidesListPrimary?.SelectedItem is { } primarySlide)
            {
                var text = primarySlide.GetType().GetProperty("Text")?.GetValue(primarySlide) as string;
                if (text != null)
                {
                    PreviewNextRequested?.Invoke(text, GetSelectedColor(), GetSelectedFontSize());
                    return;
                }
            }
            else if (SlidesListPrimary?.Items.Count > 0)
            {
                SlidesListPrimary.SelectedIndex = 0;
                if (SlidesListPrimary.SelectedItem is { } firstSlide)
                {
                    var text = firstSlide.GetType().GetProperty("Text")?.GetValue(firstSlide) as string;
                    if (text != null)
                    {
                        PreviewNextRequested?.Invoke(text, GetSelectedColor(), GetSelectedFontSize());
                        return;
                    }
                }
            }

            PreviewNextRequested?.Invoke(null, GetSelectedColor(), GetSelectedFontSize());
        }

        private void SlidesListPrimary_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (SlidesListPrimary.SelectedItem is not { } slide) return;
            var text = slide.GetType().GetProperty("Text")?.GetValue(slide) as string;
            if (text != null)
                PreviewNextRequested?.Invoke(text, GetSelectedColor(), GetSelectedFontSize());
        }

        private void SlidesListPrimary_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var item = ItemsControl.ContainerFromElement(SlidesListPrimary, e.OriginalSource as DependencyObject) as ListBoxItem;
            if (item != null)
            {
                var slide = item.DataContext;
                if (slide != null)
                {
                    SlidesListPrimary.SelectedItem = slide;
                    var text = slide.GetType().GetProperty("Text")?.GetValue(slide) as string;
                    if (text != null)
                        PreviewNextRequested?.Invoke(text, GetSelectedColor(), GetSelectedFontSize());
                }
            }
        }

        private void SlidesListSecondary_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isSyncing)
            {
                if (SlidesListSecondary.SelectedItem is not { } slide) return;
                var text = slide.GetType().GetProperty("Text")?.GetValue(slide) as string;
                if (text != null)
                    SendToOutputRequested?.Invoke(text, GetSelectedColor(), GetSelectedFontSize());
            }
        }

        private void SlidesListSecondary_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var item = ItemsControl.ContainerFromElement(SlidesListSecondary, e.OriginalSource as DependencyObject) as ListBoxItem;
            if (item != null)
            {
                var slide = item.DataContext;
                if (slide != null)
                {
                    SlidesListSecondary.SelectedItem = slide;
                    var text = slide.GetType().GetProperty("Text")?.GetValue(slide) as string;
                    if (text != null)
                        SendToOutputRequested?.Invoke(text, GetSelectedColor(), GetSelectedFontSize());
                }
            }
        }

        // ── Output Helpers ────────────────────────────────────────────────────

        private string GetSelectedColor()
        {
            if (CbFontColor?.SelectedItem is ComboBoxItem item && item.Tag is string hex)
                return hex;
            return "#FFFFFF";
        }

        private double GetSelectedFontSize()
        {
            if (CbFontSize?.SelectedItem is ComboBoxItem item)
            {
                string? val = item.Tag as string ?? item.Content?.ToString();
                if (!string.IsNullOrWhiteSpace(val) && double.TryParse(val, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double size))
                    return size;
            }
            else if (CbFontSize != null && !string.IsNullOrWhiteSpace(CbFontSize.Text))
            {
                if (double.TryParse(CbFontSize.Text, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double typedSize))
                    return typedSize;
            }
            return 40.0;
        }

        private void CbFontColor_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateDisplays();
        }

        private void CbFontSize_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateDisplays();
        }

        private void UpdateDisplays()
        {
            if (SlidesListPrimary?.SelectedItem is { } primarySlide)
            {
                var text = primarySlide.GetType().GetProperty("Text")?.GetValue(primarySlide) as string;
                if (text != null)
                    PreviewNextRequested?.Invoke(text, GetSelectedColor(), GetSelectedFontSize());
            }

            if (SlidesListSecondary?.SelectedItem is { } secondarySlide)
            {
                var text = secondarySlide.GetType().GetProperty("Text")?.GetValue(secondarySlide) as string;
                if (text != null)
                    SendToOutputRequested?.Invoke(text, GetSelectedColor(), GetSelectedFontSize());
            }
        }

        // ── CRUD handlers ─────────────────────────────────────────────────────

        private void BtnAdd_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SongEditDialog(Window.GetWindow(this));
            if (dlg.ShowDialog() != true || dlg.Result is not { } newSong) return;

            try
            {
                SongRepository.Insert(newSong);
                _selected = newSong;
                RefreshList(TbSearch.Text);
                SongList.ScrollIntoView(SongList.SelectedItem);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to save song.\n\n{ex.Message}",
                    "Save Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnEdit_Click(object sender, RoutedEventArgs e)
        {
            if (_selected == null) return;
            OpenEditDialog(_selected);
        }

        private void BtnDelete_Click(object sender, RoutedEventArgs e)
        {
            if (_selected == null) return;

            var confirm = MessageBox.Show(
                $"Delete \"{_selected.Title}\"?\n\nThis action cannot be undone.",
                "Confirm Delete",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes) return;

            try
            {
                // Also remove from queue if present
                var queueMatch = Queue.FirstOrDefault(q => q.Song.Id == _selected.Id);
                if (queueMatch != null) Queue.Remove(queueMatch);

                SongRepository.Delete(_selected.Id);
                _selected = null;
                ShowDetail(null);
                RefreshList(TbSearch.Text);
                UpdateQueueUI();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to delete song.\n\n{ex.Message}",
                    "Delete Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OpenEditDialog(Song song)
        {
            var dlg = new SongEditDialog(Window.GetWindow(this), song);
            if (dlg.ShowDialog() != true || dlg.Result is not { } updated) return;

            try
            {
                SongRepository.Update(updated);
                _selected = updated;
                RefreshList(TbSearch.Text);
                ShowDetail(SongRepository.GetById(updated.Id));
                SongList.ScrollIntoView(SongList.SelectedItem);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to update song.\n\n{ex.Message}",
                    "Save Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }


        // ── Queue management ──────────────────────────────────────────────────

        private void BtnAddToQueue_Click(object sender, RoutedEventArgs e)
        {
            if (_selected == null) return;
            Queue.Add(new QueueItem(_selected));
            UpdateQueueUI();
        }

        private void BtnClearQueue_Click(object sender, RoutedEventArgs e)
        {
            Queue.Clear();
            UpdateQueueUI();
        }

        private void BtnQueueMoveUp_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not QueueItem item) return;
            int idx = Queue.IndexOf(item);
            if (idx <= 0) return;
            Queue.Move(idx, idx - 1);
            UpdateQueueMarkers();
        }

        private void BtnQueueMoveDown_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not QueueItem item) return;
            int idx = Queue.IndexOf(item);
            if (idx < 0 || idx >= Queue.Count - 1) return;
            Queue.Move(idx, idx + 1);
            UpdateQueueMarkers();
        }

        private void BtnQueueRemove_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not QueueItem item) return;
            Queue.Remove(item);
            UpdateQueueUI();
        }

        /// <summary>
        /// Recalculates LIVE / NEXT badges for every queue item.
        /// <paramref name="liveIndex"/> is the item currently on screen.
        /// </summary>
        private void UpdateQueueMarkers(int liveIndex = -1)
        {
            for (int i = 0; i < Queue.Count; i++)
            {
                Queue[i].IsActive = (i == liveIndex);
                Queue[i].IsNext   = (i == liveIndex + 1);
            }
        }

        /// <summary>Refreshes queue count badge and button enabled states.</summary>
        private void UpdateQueueUI()
        {
            TbQueueCount.Text      = Queue.Count.ToString();
            UpdateQueueMarkers(Queue.ToList().FindIndex(q => q.IsActive));
        }

        private void QueueList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // Selecting a queue item previews that song's detail on the right
            if (QueueList.SelectedItem is QueueItem qi)
                ShowDetail(qi.Song);
        }

        // ── Drag-and-drop reorder ─────────────────────────────────────────────

        private void QueueList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _dragStart  = e.GetPosition(null);
            _isDragging = false;
            _dragItem   = (QueueList.SelectedItem as QueueItem);

            var item = ItemsControl.ContainerFromElement(QueueList, e.OriginalSource as DependencyObject) as ListBoxItem;
            if (item != null && item.DataContext is QueueItem qi)
            {
                if (QueueList.SelectedItem == qi)
                {
                    ShowDetail(qi.Song);
                }
            }
        }

        private void QueueList_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || _dragItem == null || _isDragging)
                return;

            var pos   = e.GetPosition(null);
            var delta = _dragStart - pos;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;

            _isDragging = true;
            DragDrop.DoDragDrop(QueueList, _dragItem, DragDropEffects.Move);
            _isDragging = false;
        }

        private void QueueList_Drop(object sender, DragEventArgs e)
        {
            if (_dragItem == null) return;

            // Find the drop target item
            var target = (e.OriginalSource as FrameworkElement)?.DataContext as QueueItem;
            if (target == null || target == _dragItem) return;

            int oldIdx = Queue.IndexOf(_dragItem);
            int newIdx = Queue.IndexOf(target);
            if (oldIdx < 0 || newIdx < 0) return;

            Queue.Move(oldIdx, newIdx);
            UpdateQueueMarkers(Queue.ToList().FindIndex(q => q.IsActive));
            _dragItem = null;
        }

        // ── List events ───────────────────────────────────────────────────────

        private void SongList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ShowDetail(SongList.SelectedItem as Song);
        }

        private void SongList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var item = ItemsControl.ContainerFromElement(SongList, e.OriginalSource as DependencyObject) as ListBoxItem;
            if (item != null && item.DataContext is Song s)
            {
                if (SongList.SelectedItem == s)
                {
                    ShowDetail(s);
                }
            }
        }

        private void SongList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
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
                    if (SlidesListPrimary.SelectedIndex < 0 && SlidesListPrimary.Items.Count > 0)
                    {
                        SlidesListPrimary.SelectedIndex = 0;
                    }
                    
                    if (SlidesListPrimary.SelectedItem != null)
                    {
                        bool isNewSongLive = (SlidesListSecondary.ItemsSource != SlidesListPrimary.ItemsSource);

                        if (isNewSongLive)
                        {
                            SlidesListSecondary.ItemsSource = SlidesListPrimary.ItemsSource;
                        }
                        
                        _isSyncing = true;
                        SlidesListSecondary.SelectedIndex = SlidesListPrimary.SelectedIndex;
                        if (SlidesListSecondary.SelectedItem != null)
                            SlidesListSecondary.ScrollIntoView(SlidesListSecondary.SelectedItem);
                        _isSyncing = false;
                        
                        var slide = SlidesListPrimary.SelectedItem;
                        var text = slide.GetType().GetProperty("Text")?.GetValue(slide) as string;
                        if (text != null)
                        {
                            SendToOutputRequested?.Invoke(text, GetSelectedColor(), GetSelectedFontSize());

                            if (isNewSongLive)
                            {
                                int queueIdx = -1;
                                if (QueueList.SelectedItem is QueueItem qi && qi.Song.Id == _selected.Id)
                                {
                                    queueIdx = Queue.IndexOf(qi);
                                }
                                else
                                {
                                    queueIdx = Queue.ToList().FindIndex(q => q.Song.Id == _selected.Id);
                                }

                                if (queueIdx >= 0)
                                {
                                    UpdateQueueMarkers(queueIdx);
                                    int nextIdx = queueIdx + 1;
                                    if (nextIdx < Queue.Count)
                                    {
                                        QueueList.SelectedIndex = nextIdx;
                                    }
                                }
                            }
                        }
                    }
                    e.Handled = true;
                }
            }
        }
    }
}
