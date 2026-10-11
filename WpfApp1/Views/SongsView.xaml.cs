using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GoPresenter.Models;
using GoPresenter.Repositories;

namespace GoPresenter.Views
{
    /// <summary>
    /// Two-pane Songs view: library (left) + schedule (center) + slide preview (right).
    ///
    /// Schedule behaviour:
    ///   • Songs can be added to the schedule from the library or detail panel.
    ///   • Schedule order is adjustable via ▲/▼ buttons or drag-and-drop.
    /// </summary>
    public partial class SongsView : UserControl, IViewProvider
    {
        // ── Events ────────────────────────────────────────────────────────────

        /// <summary>
        /// Raised when a song should go live on the secondary (audience) monitor.
        /// Argument: full lyrics text, font color, font size, reference text, reference color.
        /// </summary>
        public event Action<string, string, double, string?, string?, double>? SendToOutputRequested;

        /// <summary>
        /// Raised to preview the *next* song on the primary (operator) monitor.
        /// Argument: full lyrics text, or null when schedule is exhausted, font color, font size, reference text, reference color.
        /// </summary>
        public event Action<string?, string, double, string?, string?, double>? PreviewNextRequested;

        /// <summary>
        /// Raised when selection state changes.
        /// </summary>
        public event Action<bool>? SelectionStateChanged;
        public event Action<object>? ItemWentLive;

        /// <summary>
        /// Set by MainWindow: true while this view's slide is the text currently on the
        /// audience output. Style/translation changes only re-push to the output when set,
        /// so they can't bring back content that was cleared or replaced.
        /// </summary>
        public bool OwnsLiveOutput { get; set; }

        // ── State ─────────────────────────────────────────────────────────────

        public Song? SelectedSong => _selected;

        /// <summary>Focuses the song list so keyboard Enter triggers go-live.</summary>
        public void FocusList() => SongList.Focus();

        /// <summary>Focuses the preview slides so the arrow keys step slides and Enter sends the slide live.</summary>
        public void FocusPreview() => GoPresenter.Helpers.ListFocus.FocusSelected(SlidesListPrimary);

        private Song? _selected;
        private Song? _liveSong;
        private bool  _isSyncing = false;

        // ── Construction ──────────────────────────────────────────────────────

        public SongsView()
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
                Grid.SetRow(PanelEmpty, 2);
                Grid.SetColumn(PanelEmpty, 0);
                PrimaryPanelGrid.Children.Add(PanelEmpty);
            }
            
            Loaded += (_, _) => RefreshList();
            // Songs pulled from the remote library arrive on a background thread.
            GoPresenter.Data.SongSyncService.SongsChanged += () =>
                Dispatcher.BeginInvoke(() => { if (IsLoaded) RefreshList(TbSearch.Text); });
            CbFontColor.SelectedIndex = 0;
            CbReferenceFontSize.SelectedIndex = 6;
            CbReferenceColor.SelectedIndex = 2;
        }

        public UIElement PreviewPanel => PrimaryPanelGrid;
        public UIElement LivePanel => SecondaryPanelGrid;

        public void SelectSong(Song song)
        {
            if (song == null) return;
            var match = SongList.Items.Cast<Song>().FirstOrDefault(s => s.Id == song.Id);
            if (match == null)
            {
                // The song may be hidden by a search — clear it so the list and search box agree.
                if (!string.IsNullOrEmpty(TbSearch.Text)) TbSearch.Text = string.Empty;
                else RefreshList();
                match = SongList.Items.Cast<Song>().FirstOrDefault(s => s.Id == song.Id);
            }
            if (match != null)
            {
                _selected = match;
                SongList.SelectedItem = match;
                SongList.ScrollIntoView(match);
            }
        }

        public void MakeLive(string? text = null)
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

                    _liveSong = _selected;
                    TbSecondaryItemName.Text = _liveSong?.Title ?? "—";

                    if (isNewSongLive)
                    {
                        SlidesListSecondary.ItemsSource = SlidesListPrimary.ItemsSource;
                    }
                    
                    _isSyncing = true;
                    if (text != null)
                    {
                        var match = SlidesListSecondary.Items.Cast<object>().FirstOrDefault(o => (o.GetType().GetProperty("Text")?.GetValue(o) as string) == text);
                        if (match != null) SlidesListSecondary.SelectedItem = match;
                    }
                    else 
                    {
                        SlidesListSecondary.SelectedIndex = SlidesListPrimary.SelectedIndex;
                    }
                    
                    if (SlidesListSecondary.SelectedItem != null)
                        SlidesListSecondary.ScrollIntoView(SlidesListSecondary.SelectedItem);
                    _isSyncing = false;
                    
                    ItemWentLive?.Invoke(_selected);
                }
            }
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

            // Swapping the source clears the selection, which resets _selected — remember it first
            // so the item survives (e.g. one just picked from the schedule before this view appeared).
            var keep = _selected;
            SongList.ItemsSource = songs;
            TbSongCount.Text     = songs.Count == 1 ? "1 song" : $"{songs.Count} songs";

            if (keep != null)
            {
                var match = songs.FirstOrDefault(s => s.Id == keep.Id);
                SongList.SelectedItem = match;
            }
        }

        private void ShowDetail(Song? song)
        {
            _selected = song;
            TbPrimaryItemName.Text = song?.Title ?? "—";

            BtnEdit.IsEnabled        = song != null;
            BtnDelete.IsEnabled      = song != null;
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
                PreviewNextRequested?.Invoke(text, GetSelectedColor(), GetSelectedFontSize(), _selected?.GetReferenceText(), GetSelectedReferenceColor(), GetSelectedReferenceFontSize());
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
                    PreviewNextRequested?.Invoke(text, GetSelectedColor(), GetSelectedFontSize(), _selected?.GetReferenceText(), GetSelectedReferenceColor(), GetSelectedReferenceFontSize());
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
                        PreviewNextRequested?.Invoke(text, GetSelectedColor(), GetSelectedFontSize(), _selected?.GetReferenceText(), GetSelectedReferenceColor(), GetSelectedReferenceFontSize());
                        return;
                    }
                }
            }

            PreviewNextRequested?.Invoke(null, GetSelectedColor(), GetSelectedFontSize(), null, GetSelectedReferenceColor(), GetSelectedReferenceFontSize());
        }

        private void SlidesListPrimary_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (SlidesListPrimary.SelectedItem is not { } slide) return;
            var text = slide.GetType().GetProperty("Text")?.GetValue(slide) as string;
            if (text != null)
                PreviewNextRequested?.Invoke(text, GetSelectedColor(), GetSelectedFontSize(), _selected?.GetReferenceText(), GetSelectedReferenceColor(), GetSelectedReferenceFontSize());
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
                        PreviewNextRequested?.Invoke(text, GetSelectedColor(), GetSelectedFontSize(), _selected?.GetReferenceText(), GetSelectedReferenceColor(), GetSelectedReferenceFontSize());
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
                    SendToOutputRequested?.Invoke(text, GetSelectedColor(), GetSelectedFontSize(), _liveSong?.GetReferenceText(), GetSelectedReferenceColor(), GetSelectedReferenceFontSize());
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
                        SendToOutputRequested?.Invoke(text, GetSelectedColor(), GetSelectedFontSize(), _liveSong?.GetReferenceText(), GetSelectedReferenceColor(), GetSelectedReferenceFontSize());
                }
            }
        }

        // ── Output Helpers ────────────────────────────────────────────────────

        private double GetSelectedReferenceFontSize()
        {
            if (CbReferenceFontSize?.SelectedItem is ComboBoxItem item)
            {
                string? val = item.Tag?.ToString() ?? item.Content?.ToString();
                if (!string.IsNullOrWhiteSpace(val) && double.TryParse(val, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double size))
                    return size;
            }
            else if (CbReferenceFontSize != null && !string.IsNullOrWhiteSpace(CbReferenceFontSize.Text))
            {
                if (double.TryParse(CbReferenceFontSize.Text, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double typedSize))
                    return typedSize;
            }
            return 40.0;
        }

        private string GetSelectedReferenceColor()
        {
            if (CbReferenceColor?.SelectedItem is ComboBoxItem item)
            {
                if (item.Tag != null) return item.Tag.ToString() ?? "#FFFF00";
                if (item.Content != null) return item.Content.ToString() ?? "#FFFF00";
            }
            else if (CbReferenceColor != null && !string.IsNullOrWhiteSpace(CbReferenceColor.Text))
            {
                return CbReferenceColor.Text;
            }
            return "#FFFF00";
        }

        public void SetReferenceFontSize(double size) { if (CbReferenceFontSize != null) { foreach (ComboBoxItem item in CbReferenceFontSize.Items) { if (item.Tag?.ToString() == size.ToString() || item.Content?.ToString() == size.ToString()) { CbReferenceFontSize.SelectedItem = item; break; } } } UpdateDisplays(); }

        public void SetReferenceColor(string hex)
        {
            if (CbReferenceColor != null)
            {
                foreach (ComboBoxItem item in CbReferenceColor.Items)
                {
                    if (item.Tag?.ToString() == hex)
                    {
                        CbReferenceColor.SelectedItem = item;
                        break;
                    }
                }
            }
            UpdateDisplays();
        }

        private void CbReferenceFontSize_SelectionChanged(object sender, SelectionChangedEventArgs e) { UpdateDisplays(); }

        private void CbReferenceColor_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateDisplays();
        }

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
                    PreviewNextRequested?.Invoke(text, GetSelectedColor(), GetSelectedFontSize(), _selected?.GetReferenceText(), GetSelectedReferenceColor(), GetSelectedReferenceFontSize());
            }

            if (OwnsLiveOutput && SlidesListSecondary?.SelectedItem is { } secondarySlide)
            {
                var text = secondarySlide.GetType().GetProperty("Text")?.GetValue(secondarySlide) as string;
                if (text != null)
                    SendToOutputRequested?.Invoke(text, GetSelectedColor(), GetSelectedFontSize(), _liveSong?.GetReferenceText(), GetSelectedReferenceColor(), GetSelectedReferenceFontSize());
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
                MakePrimarySlideLive();
                e.Handled = true;
            }
        }

        // The preview slides sit in the shared preview panel, outside this view, so they need their own Enter handler.
        private void SlidesListPrimary_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                MakePrimarySlideLive();
                e.Handled = true;
            }
        }

        private void SlidesListPrimary_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            MakePrimarySlideLive();
            e.Handled = true;
        }

        private void MakePrimarySlideLive()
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

                    _liveSong = _selected;
                    TbSecondaryItemName.Text = _liveSong?.Title ?? "—";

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
                        SendToOutputRequested?.Invoke(text, GetSelectedColor(), GetSelectedFontSize(), _liveSong?.GetReferenceText(), GetSelectedReferenceColor(), GetSelectedReferenceFontSize());

                        if (_selected != null)
                        {
                            ItemWentLive?.Invoke(_selected);
                        }
                    }
                }
            }
        }
    }
}


