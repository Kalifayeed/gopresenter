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
    public partial class AnnouncementsView : UserControl, IViewProvider
    {
        // ── Events ────────────────────────────────────────────────────────────

        /// <summary>
        /// Raised when the user requests to send the selected announcement to the screen.
        /// </summary>
        public event Action<Announcement>? SendToOutputRequested;

        public event Action<Announcement>? PreviewOutputRequested;

        public event Action<bool>? SelectionStateChanged;
        public event Action<object>? ItemWentLive;

        // ── State ─────────────────────────────────────────────────────────────

        private Announcement? _selected;
        private long _previewedId = -1;

        // ── Construction ──────────────────────────────────────────────────────

        public AnnouncementsView()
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
            AnnouncementsPopup.PlacementTarget = target;
            AnnouncementsPopup.IsOpen = true;
        }

        public void AddAnnouncement() => BtnAdd_Click(this, new RoutedEventArgs());
        public void EditAnnouncement() => BtnEdit_Click(this, new RoutedEventArgs());
        public void DeleteAnnouncement() => BtnDelete_Click(this, new RoutedEventArgs());
        
        public Announcement? SelectedAnnouncement => _selected;

        /// <summary>Focuses the announcement list so keyboard Enter triggers go-live.</summary>
        public void FocusList() => AnnList.Focus();

        public void SelectAnnouncement(Announcement ann)
        {
            // If the list hasn't loaded yet (view just created, Loaded event pending),
            // force a refresh so we can find the item.
            if (AnnList.Items.Count == 0)
            {
                if (string.IsNullOrEmpty(ann.ImagePath) && RbTabText != null) RbTabText.IsChecked = true;
                else if (!string.IsNullOrEmpty(ann.ImagePath) && RbTabPicture != null) RbTabPicture.IsChecked = true;
                RefreshList();
            }

            var match = AnnList.Items.Cast<Announcement>().FirstOrDefault(a => a.Id == ann.Id);
            if (match == null)
            {
                if (string.IsNullOrEmpty(ann.ImagePath) && RbTabText != null) RbTabText.IsChecked = true;
                else if (!string.IsNullOrEmpty(ann.ImagePath) && RbTabPicture != null) RbTabPicture.IsChecked = true;

                RefreshList();
                match = AnnList.Items.Cast<Announcement>().FirstOrDefault(a => a.Id == ann.Id);
            }
            if (match != null)
            {
                _selected = match;
                AnnList.SelectedItem = match;
                AnnList.ScrollIntoView(match);

                // Always invoke preview — AnnList_SelectionChanged only fires when the
                // item actually changes, so if it was already selected we need to fire
                // manually. If it wasn't selected, this is a harmless second fire.
                PreviewOutputRequested?.Invoke(match);
                _previewedId = match.Id;
            }
        }

        public void MakeLive(Announcement? ann = null)
        {
            var item = ann ?? _selected ?? AnnList.SelectedItem as Announcement;
            if (item != null)
            {
                ShowLiveDetail(item);
                ItemWentLive?.Invoke(item);
            }
        }

        // ── List management ───────────────────────────────────────────────────

        private void RefreshList(string? query = null)
        {
            var announcements = string.IsNullOrWhiteSpace(query)
                ? AnnouncementRepository.GetAll()
                : AnnouncementRepository.Search(query);

            if (RbTabText?.IsChecked == true)
            {
                announcements = announcements.Where(a => string.IsNullOrEmpty(a.ImagePath)).ToList();
            }
            else
            {
                announcements = announcements.Where(a => !string.IsNullOrEmpty(a.ImagePath)).ToList();
            }

            // Swapping the source clears the selection, which resets _selected — remember it first
            // so the item survives (e.g. one just picked from the schedule before this view appeared).
            var keep = _selected;
            AnnList.ItemsSource = announcements;
            TbAnnCount.Text     = announcements.Count == 1
                ? "1 announcement"
                : $"{announcements.Count} announcements";

            // Re-select previously selected item if it still exists
            if (keep != null)
            {
                var match = announcements.FirstOrDefault(a => a.Id == keep.Id);
                AnnList.SelectedItem = match;
            }
        }

        private void ShowDetail(Announcement? ann)
        {
            _selected = ann;

            BtnEdit.IsEnabled   = ann != null;
            BtnDelete.IsEnabled = ann != null;
            SelectionStateChanged?.Invoke(ann != null);

            if (ann == null)
            {
                PanelEmpty.Visibility  = Visibility.Visible;
                PanelDetail.Visibility = Visibility.Collapsed;
                return;
            }


            // Toggle-active button label
            //BtnToggleActive.Content = ann.IsActive ? "⏸  Deactivate" : "▶  Activate";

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

        private void ShowLiveDetail(Announcement? ann)
        {
            if (ann == null)
            {
                TbDetailBodySecondary.Text = "";
                TbDetailDateRangeSecondary.Text = "";
                ImgDetailPreviewSecondary.Visibility = Visibility.Collapsed;
                return;
            }

            TbDetailBodySecondary.Text = ann.Body;
            TbDetailDateRangeSecondary.Text = ann.DateRangeDisplay;

            if (!string.IsNullOrWhiteSpace(ann.ImagePath) && System.IO.File.Exists(ann.ImagePath))
            {
                try
                {
                    ImgDetailPreviewSecondary.Source = new System.Windows.Media.Imaging.BitmapImage(new Uri(ann.ImagePath));
                    ImgDetailPreviewSecondary.Visibility = Visibility.Visible;
                }
                catch
                {
                    ImgDetailPreviewSecondary.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                ImgDetailPreviewSecondary.Visibility = Visibility.Collapsed;
            }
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

        public void RefreshPreview()
        {
            if (_selected != null)
            {
                PreviewOutputRequested?.Invoke(_selected);
                _previewedId = _selected.Id;
            }
            else if (AnnList.Items.Count > 0 && AnnList.SelectedItem is Announcement ann)
            {
                PreviewOutputRequested?.Invoke(ann);
                _previewedId = ann.Id;
            }
        }

        // ── List events ───────────────────────────────────────────────────────

        private void AnnList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ShowDetail(AnnList.SelectedItem as Announcement);
            if (_selected != null)
            {
                PreviewOutputRequested?.Invoke(_selected);
                _previewedId = _selected.Id;
            }
        }

        private void AnnList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var item = ItemsControl.ContainerFromElement(AnnList, e.OriginalSource as DependencyObject) as ListBoxItem;
            if (item != null && item.DataContext is Announcement ann)
            {
                if (AnnList.SelectedItem == ann)
                {
                    ShowDetail(ann);
                }
            }
        }

        private void UserControl_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && e.OriginalSource is not TextBox)
            {
                if (_selected != null)
                {
                    ShowLiveDetail(_selected);
                    SendToOutputRequested?.Invoke(_selected);
                    ItemWentLive?.Invoke(_selected);
                    e.Handled = true;
                }
                else if (AnnList.SelectedItem is Announcement ann)
                {
                    ShowLiveDetail(ann);
                    SendToOutputRequested?.Invoke(ann);
                    ItemWentLive?.Invoke(ann);
                    e.Handled = true;
                }
                else if (AnnList.Items.Count > 0)
                {
                    AnnList.SelectedIndex = 0;
                    if (AnnList.SelectedItem is Announcement firstAnn)
                    {
                        ShowLiveDetail(firstAnn);
                        SendToOutputRequested?.Invoke(firstAnn);
                        ItemWentLive?.Invoke(firstAnn);
                        e.Handled = true;
                    }
                }
            }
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

        private void RbMediaType_Checked(object sender, RoutedEventArgs e)
        {
            if (IsLoaded)
            {
                RefreshList(TbSearch.Text);
            }
        }
    }
}
