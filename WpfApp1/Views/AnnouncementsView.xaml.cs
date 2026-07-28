using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GoPresenter.Models;
using GoPresenter.Repositories;

namespace GoPresenter.Views
{
    /// <summary>
    /// Two-pane Announcements view: list (left) + detail preview (right).
    /// Exposes <see cref="SendToOutputRequested"/> so MainWindow can push
    /// announcement body text to the <see cref="OutputWindow"/>.
    /// </summary>
    public partial class AnnouncementsView : UserControl
    {
        // ── Events ────────────────────────────────────────────────────────────

        /// <summary>
        /// Raised when the user requests to send the selected announcement to the screen.
        /// </summary>
        public event Action<Announcement>? SendToOutputRequested;

        public event Action<Announcement>? PreviewOutputRequested;

        // ── State ─────────────────────────────────────────────────────────────

        private Announcement? _selected;

        // ── Construction ──────────────────────────────────────────────────────

        public AnnouncementsView()
        {
            InitializeComponent();
            Loaded += (_, _) => RefreshList();
        }

        // ── List management ───────────────────────────────────────────────────

        private void RefreshList(string? query = null)
        {
            var announcements = string.IsNullOrWhiteSpace(query)
                ? AnnouncementRepository.GetAll()
                : AnnouncementRepository.Search(query);

            AnnList.ItemsSource = announcements;
            TbAnnCount.Text     = announcements.Count == 1
                ? "1 announcement"
                : $"{announcements.Count} announcements";

            // Re-select previously selected item if it still exists
            if (_selected != null)
            {
                var match = announcements.FirstOrDefault(a => a.Id == _selected.Id);
                AnnList.SelectedItem = match;
            }
        }

        private void ShowDetail(Announcement? ann)
        {
            _selected = ann;

            BtnEdit.IsEnabled   = ann != null;
            BtnDelete.IsEnabled = ann != null;

            if (ann == null)
            {
                PanelEmpty.Visibility  = Visibility.Visible;
                PanelDetail.Visibility = Visibility.Collapsed;
                return;
            }

            // Header
            TbDetailTitle.Text = ann.Title;

            // Status badge colour + text
            if (ann.IsActive)
            {
                TbDetailStatus.Background      = new System.Windows.Media.SolidColorBrush(
                    (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#276749"));
                TbDetailStatusText.Text = "Active";
            }
            else
            {
                TbDetailStatus.Background      = new System.Windows.Media.SolidColorBrush(
                    (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#742A2A"));
                TbDetailStatusText.Text = "Inactive";
            }

            // Toggle-active button label
            BtnToggleActive.Content = ann.IsActive ? "⏸  Deactivate" : "▶  Activate";

            // Body
            TbDetailBody.Text = ann.Body;

            // Date range
            TbDetailDateRange.Text = ann.DateRangeDisplay;

            // Image preview
            if (!string.IsNullOrWhiteSpace(ann.ImagePath) && System.IO.File.Exists(ann.ImagePath))
            {
                try
                {
                    ImgDetailPreview.Source = new System.Windows.Media.Imaging.BitmapImage(new Uri(ann.ImagePath));
                    ImgDetailPreview.Visibility = Visibility.Visible;
                }
                catch
                {
                    ImgDetailPreview.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                ImgDetailPreview.Visibility = Visibility.Collapsed;
            }

            PanelEmpty.Visibility  = Visibility.Collapsed;
            PanelDetail.Visibility = Visibility.Visible;

            PreviewOutputRequested?.Invoke(ann);
        }

        // ── CRUD handlers ─────────────────────────────────────────────────────

        private void BtnAdd_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new AnnouncementEditDialog(Window.GetWindow(this));
            if (dlg.ShowDialog() != true || dlg.Result is not { } newAnn) return;

            try
            {
                AnnouncementRepository.Insert(newAnn);  // sets newAnn.Id

                // Mark the new announcement as "selected" BEFORE RefreshList so the
                // re-selection logic inside RefreshList picks it up automatically.
                _selected = newAnn;
                RefreshList(TbSearch.Text);

                // Scroll the new entry into view.
                AnnList.ScrollIntoView(AnnList.SelectedItem);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to save announcement.\n\n{ex.Message}",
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
                AnnouncementRepository.Delete(_selected.Id);
                _selected = null;
                ShowDetail(null);
                RefreshList(TbSearch.Text);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to delete announcement.\n\n{ex.Message}",
                    "Delete Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnToggleActive_Click(object sender, RoutedEventArgs e)
        {
            if (_selected == null) return;

            try
            {
                _selected.IsActive = !_selected.IsActive;
                AnnouncementRepository.Update(_selected);

                // Refresh list; ShowDetail will be triggered via SelectionChanged or direct call.
                RefreshList(TbSearch.Text);

                // Re-render the detail pane from the freshly fetched record.
                var refreshed = AnnouncementRepository.GetById(_selected.Id);
                if (refreshed != null)
                {
                    _selected = refreshed;
                    ShowDetail(refreshed);
                }
            }
            catch (Exception ex)
            {
                // Roll back the in-memory change on failure.
                _selected.IsActive = !_selected.IsActive;
                MessageBox.Show($"Failed to update announcement.\n\n{ex.Message}",
                    "Update Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnSendToScreen_Click(object sender, RoutedEventArgs e)
        {
            if (_selected == null) return;
            SendToOutputRequested?.Invoke(_selected);
        }

        private void OpenEditDialog(Announcement ann)
        {
            var dlg = new AnnouncementEditDialog(Window.GetWindow(this), ann);
            if (dlg.ShowDialog() != true || dlg.Result is not { } updated) return;

            try
            {
                AnnouncementRepository.Update(updated);

                // Keep _selected pointing at this announcement so RefreshList re-selects it.
                _selected = updated;
                RefreshList(TbSearch.Text);

                // Refresh detail pane from the database to reflect the saved state.
                ShowDetail(AnnouncementRepository.GetById(updated.Id));
                AnnList.ScrollIntoView(AnnList.SelectedItem);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to update announcement.\n\n{ex.Message}",
                    "Save Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ── List events ───────────────────────────────────────────────────────

        private void AnnList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ShowDetail(AnnList.SelectedItem as Announcement);
        }

        private void AnnList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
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
