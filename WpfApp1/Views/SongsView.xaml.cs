using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GoPresenter.Models;
using GoPresenter.Repositories;

namespace GoPresenter.Views
{
    /// <summary>
    /// Two-pane Songs view: list (left) + slide preview (right).
    /// Exposes <see cref="SendToOutputRequested"/> so MainWindow can push
    /// a slide to the <see cref="OutputWindow"/>.
    /// </summary>
    public partial class SongsView : UserControl
    {
        // ── Events ────────────────────────────────────────────────────────────

        /// <summary>
        /// Raised when the user clicks "Send to Screen".
        /// The argument is the full lyrics text of the selected song.
        /// </summary>
        public event Action<string>? SendToOutputRequested;

        // ── State ─────────────────────────────────────────────────────────────

        private Song? _selected;

        // ── Construction ──────────────────────────────────────────────────────

        public SongsView()
        {
            InitializeComponent();
            Loaded += (_, _) => RefreshList();
        }

        // ── List management ───────────────────────────────────────────────────

        private void RefreshList(string? query = null)
        {
            var songs = string.IsNullOrWhiteSpace(query)
                ? SongRepository.GetAll()
                : SongRepository.Search(query);

            SongList.ItemsSource = songs;
            TbSongCount.Text     = songs.Count == 1 ? "1 song" : $"{songs.Count} songs";

            // Re-select previously selected item if it still exists
            if (_selected != null)
            {
                var match = songs.FirstOrDefault(s => s.Id == _selected.Id);
                SongList.SelectedItem = match;
            }
        }

        private void ShowDetail(Song? song)
        {
            _selected = song;

            BtnEdit.IsEnabled   = song != null;
            BtnDelete.IsEnabled = song != null;

            if (song == null)
            {
                PanelEmpty.Visibility  = Visibility.Visible;
                PanelDetail.Visibility = Visibility.Collapsed;
                return;
            }

            // Header
            TbDetailTitle.Text  = song.Title;
            TbDetailArtist.Text = string.IsNullOrWhiteSpace(song.Artist)
                ? string.Empty
                : song.Artist;

            // Build slide cards
            var slides = song.GetSlides();
            TbDetailSlideCount.Text = slides.Count == 1 ? "1 slide" : $"{slides.Count} slides";

            SlidesList.ItemsSource = slides
                .Select((text, i) => new { Number = $"#{i + 1}", Text = text })
                .ToList();

            PanelEmpty.Visibility  = Visibility.Collapsed;
            PanelDetail.Visibility = Visibility.Visible;
        }

        // ── CRUD handlers ─────────────────────────────────────────────────────

        private void BtnAdd_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SongEditDialog(Window.GetWindow(this));
            if (dlg.ShowDialog() != true || dlg.Result is not { } newSong) return;

            try
            {
                SongRepository.Insert(newSong);   // sets newSong.Id

                // Mark the new song as "selected" BEFORE RefreshList so the
                // re-selection logic inside RefreshList picks it up automatically.
                _selected = newSong;
                RefreshList(TbSearch.Text);

                // Scroll the new entry into view.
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
                SongRepository.Delete(_selected.Id);
                _selected = null;
                ShowDetail(null);
                RefreshList(TbSearch.Text);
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

                // Keep _selected pointing at this song so RefreshList re-selects it.
                _selected = updated;
                RefreshList(TbSearch.Text);

                // Refresh detail pane from the database to reflect the saved state.
                ShowDetail(SongRepository.GetById(updated.Id));
                SongList.ScrollIntoView(SongList.SelectedItem);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to update song.\n\n{ex.Message}",
                    "Save Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnSendToOutput_Click(object sender, RoutedEventArgs e)
        {
            if (_selected != null)
                SendToOutputRequested?.Invoke(_selected.Lyrics);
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

