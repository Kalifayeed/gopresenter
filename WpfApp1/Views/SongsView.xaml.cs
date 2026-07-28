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
    ///   • "Send to Screen" pushes the topmost queue song to the secondary monitor
    ///     and shows the *next* song in the queue on the primary-monitor preview.
    ///   • After sending, the active item is marked LIVE and the following item NEXT.
    /// </summary>
    public partial class SongsView : UserControl
    {
        // ── Events ────────────────────────────────────────────────────────────

        /// <summary>
        /// Raised when a song should go live on the secondary (audience) monitor.
        /// Argument: full lyrics text.
        /// </summary>
        public event Action<string>? SendToOutputRequested;

        /// <summary>
        /// Raised to preview the *next* song on the primary (operator) monitor.
        /// Argument: full lyrics text, or null when queue is exhausted.
        /// </summary>
        public event Action<string?>? PreviewNextRequested;

        /// <summary>
        /// Raised when the output screen should be cleared.
        /// </summary>
        public event Action? ClearOutputRequested;

        // ── State ─────────────────────────────────────────────────────────────

        private Song? _selected;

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

            if (song == null)
            {
                PanelEmpty.Visibility  = Visibility.Visible;
                PanelDetail.Visibility = Visibility.Collapsed;
                return;
            }

            TbDetailTitle.Text  = song.Title;
            TbDetailArtist.Text = string.IsNullOrWhiteSpace(song.Artist) ? string.Empty : song.Artist;

            var slides = song.GetSlides();
            TbDetailSlideCount.Text = slides.Count == 1 ? "1 slide" : $"{slides.Count} slides";

            var slidesList = slides
                .Select((text, i) => new { Number = $"#{i + 1}", Text = text })
                .ToList();

            SlidesListPrimary.ItemsSource = slidesList;
            SlidesListSecondary.ItemsSource = slidesList;

            PanelEmpty.Visibility  = Visibility.Collapsed;
            PanelDetail.Visibility = Visibility.Visible;
        }

        private void SlidesListPrimary_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (SlidesListPrimary.SelectedItem is not { } slide) return;
            var text = slide.GetType().GetProperty("Text")?.GetValue(slide) as string;
            if (text != null)
            {
                TbPrimaryPreviewContent.Text = text;
                PreviewNextRequested?.Invoke(text);
            }
        }

        private void SlidesListSecondary_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (SlidesListSecondary.SelectedItem is not { } slide) return;
            var text = slide.GetType().GetProperty("Text")?.GetValue(slide) as string;
            if (text != null)
            {
                TbSecondaryPreviewContent.Text = text;
                SendToOutputRequested?.Invoke(text);
            }
        }

        private void BtnClearPrimary_Click(object sender, RoutedEventArgs e)
        {
            TbPrimaryPreviewContent.Text = "No slide selected";
        }

        private void BtnLivePrimary_Click(object sender, RoutedEventArgs e)
        {
            if (SlidesListPrimary.SelectedItem is not { } slide) return;
            var text = slide.GetType().GetProperty("Text")?.GetValue(slide) as string;
            if (text != null)
            {
                TbSecondaryPreviewContent.Text = text;
                SendToOutputRequested?.Invoke(text);
            }
        }

        private void BtnClearSecondary_Click(object sender, RoutedEventArgs e)
        {
            TbSecondaryPreviewContent.Text = "Secondary output clear";
            ClearOutputRequested?.Invoke();
        }

        private void BtnLiveSecondary_Click(object sender, RoutedEventArgs e)
        {
            if (SlidesListSecondary.SelectedItem is not { } slide) return;
            var text = slide.GetType().GetProperty("Text")?.GetValue(slide) as string;
            if (text != null)
            {
                SendToOutputRequested?.Invoke(text);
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

        /// <summary>Direct send (bypasses queue) — sends selected song immediately.</summary>
        private void BtnSendToOutput_Click(object sender, RoutedEventArgs e)
        {
            if (_selected != null)
                SendToOutputRequested?.Invoke(_selected.Lyrics);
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
        /// Sends the first LIVE (or first) queue item to the secondary monitor,
        /// then advances: next item becomes LIVE, the one after becomes NEXT,
        /// and the primary-monitor preview shows the NEXT song.
        /// </summary>
        private void BtnSendQueue_Click(object sender, RoutedEventArgs e)
        {
            if (Queue.Count == 0) return;

            // Find current live item (or default to index 0)
            int liveIdx = Queue.ToList().FindIndex(q => q.IsActive);
            if (liveIdx < 0) liveIdx = 0;

            // Send live song to secondary monitor
            var liveSong = Queue[liveIdx];
            SendToOutputRequested?.Invoke(liveSong.Song.Lyrics);

            // Advance markers
            UpdateQueueMarkers(liveIdx);

            // Preview the next song on the primary monitor
            int nextIdx = liveIdx + 1;
            if (nextIdx < Queue.Count)
                PreviewNextRequested?.Invoke(Queue[nextIdx].Song.Lyrics);
            else
                PreviewNextRequested?.Invoke(null);   // queue exhausted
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
            BtnSendQueue.IsEnabled = Queue.Count > 0;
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

        private void SongList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (_selected != null)
                OpenEditDialog(_selected);
        }

        private void TbSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            RefreshList(TbSearch.Text);
        }
    }
}
