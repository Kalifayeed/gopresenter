using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Collections.Generic;
using GoPresenter.Models;
using GoPresenter.Repositories;

namespace GoPresenter.Views
{
    public class SlideItem
    {
        public string ImagePath { get; set; } = "";
        public string SlideName { get; set; } = "";
    }
    /// <summary>
    /// Two-pane Media view: list (left) + detail/preview (right).
    /// Exposes <see cref="SendToOutputRequested"/> so MainWindow can push
    /// a media file path to the output screen.
    /// </summary>
    public partial class PresentationsView : UserControl, IViewProvider
    {
        // ── Events ────────────────────────────────────────────────────────────

        /// <summary>
        /// Raised when the user clicks "Send to Screen".
        /// The argument is the full file path of the selected media item.
        /// </summary>
        public event Action<string>? SendToOutputRequested;
        public event Action<string>? PreviewOutputRequested;
        public event Action<bool>? SelectionStateChanged;
        public event Action<object>? ItemWentLive;

        // ── State ─────────────────────────────────────────────────────────────

        private MediaItem? _selected;

        public void OpenDropdown(UIElement target)
        {
            PopupEdit.IsEnabled = _selected != null;
            PopupDelete.IsEnabled = _selected != null;
            ActionsPopup.PlacementTarget = target;
            ActionsPopup.IsOpen = true;
        }

        public void AddPresentation() => BtnAdd_Click(this, new RoutedEventArgs());
        public void EditPresentation() => BtnDetailEdit_Click(this, new RoutedEventArgs());
        public void DeletePresentation() => BtnDelete_Click(this, new RoutedEventArgs());

        public MediaItem? SelectedMedia => _selected;

        /// <summary>Focuses the presentation list so keyboard Enter triggers go-live.</summary>
        public void FocusList() => MediaList.Focus();

        /// <summary>Focuses the preview slides so the arrow keys step slides and Enter sends the slide live.</summary>
        public void FocusPreview() => GoPresenter.Helpers.ListFocus.FocusSelected(ListPrimarySlides);
        
        public void SelectMedia(MediaItem item)
        {
            // If the list hasn't loaded yet (view just created, Loaded event pending),
            // force a refresh so we can find the item.
            if (MediaList.Items.Count == 0)
                RefreshList();

            var match = MediaList.Items.Cast<MediaItem>().FirstOrDefault(m => m.Id == item.Id);
            if (match == null)
            {
                RefreshList();
                match = MediaList.Items.Cast<MediaItem>().FirstOrDefault(m => m.Id == item.Id);
            }
            if (match != null)
            {
                _selected = match;
                MediaList.SelectedItem = match;
                MediaList.ScrollIntoView(match);

                // Always call ShowDetail so slides are loaded and PreviewOutputRequested fires.
                // The wasSelected guard caused preview to be skipped on cross-type transitions.
                ShowDetail(match);
            }
        }


        public ObservableCollection<SlideItem> Slides { get; set; } = new();
        public ObservableCollection<SlideItem> LiveSlides { get; set; } = new();

        // ── Construction ──────────────────────────────────────────────────────

        public PresentationsView()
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
                if (PrimaryPanelGrid.Child is Grid childGrid)
                {
                    childGrid.Children.Add(PanelEmpty);
                }
            }

            Loaded += (_, _) => RefreshList();
            ListPrimarySlides.ItemsSource = Slides;
            ListSecondarySlides.ItemsSource = LiveSlides;
        }

        public UIElement PreviewPanel => PrimaryPanelGrid;
        public UIElement LivePanel => SecondaryPanelGrid;

        public void MakeLive(string? liveSlidePath = null)
        {
            // Update secondary list to match primary list when sent live
            if (Slides.Count > 0 && (LiveSlides.Count == 0 || LiveSlides[0].ImagePath != Slides[0].ImagePath))
            {
                LiveSlides.Clear();
                foreach (var s in Slides)
                {
                    LiveSlides.Add(s);
                }
            }
            
            if (_selected != null)
            {
                ItemWentLive?.Invoke(_selected);
            }
            
            if (LiveSlides.Count > 0)
            {
                int indexToSelect = -1;
                if (!string.IsNullOrEmpty(liveSlidePath))
                {
                    var matchedSlide = LiveSlides.FirstOrDefault(s => s.ImagePath == liveSlidePath);
                    if (matchedSlide != null)
                    {
                        indexToSelect = LiveSlides.IndexOf(matchedSlide);
                    }
                }
                else if (ListPrimarySlides.SelectedIndex >= 0)
                {
                    indexToSelect = ListPrimarySlides.SelectedIndex;
                }
                
                if (indexToSelect >= 0)
                {
                    ListSecondarySlides.SelectionChanged -= ListSecondarySlides_SelectionChanged;
                    ListSecondarySlides.SelectedIndex = indexToSelect;
                    ListSecondarySlides.SelectionChanged += ListSecondarySlides_SelectionChanged;
                }
            }
        }

        // ── List management ───────────────────────────────────────────────────

        private void RefreshList(string? query = null)
        {
            var items = string.IsNullOrWhiteSpace(query)
                ? MediaRepository.GetAll().Where(m => m.MediaType == "presentation").ToList()
                : MediaRepository.Search(query).Where(m => m.MediaType == "presentation").ToList();

            MediaList.ItemsSource = items;
            TbMediaCount.Text     = items.Count == 1 ? "1 item" : $"{items.Count} items";

            // Re-select previously selected item if it still exists
            if (_selected != null)
            {
                var match = items.FirstOrDefault(m => m.Id == _selected.Id);
                MediaList.SelectedItem = match;
            }
        }

        private async void ShowDetail(MediaItem? item)
        {
            _selected = item;
            SelectionStateChanged?.Invoke(item != null);

            if (item == null)
            {
                PanelEmpty.Visibility  = Visibility.Visible;
                PanelDetail.Visibility = Visibility.Collapsed;
                return;
            }

            PanelEmpty.Visibility  = Visibility.Collapsed;
            PanelDetail.Visibility = Visibility.Visible;

            await LoadSlidesAsync(item.FilePath);
        }

        private int _loadVersion;

        private async Task LoadSlidesAsync(string pptPath)
        {
            // ShowDetail can fire twice for one click (selection + re-click); only the most
            // recent load may populate the list, otherwise slides get duplicated.
            int version = ++_loadVersion;
            Slides.Clear();
            LoadingOverlay.Visibility = Visibility.Visible;

            try
            {
                var slides = await Task.Run(() => ExtractSlides(pptPath));
                if (version != _loadVersion) return;
                Slides.Clear();
                foreach (var s in slides) Slides.Add(s);
                
                if (Slides.Count > 0)
                {
                    ListPrimarySlides.SelectedIndex = 0;
                    PreviewOutputRequested?.Invoke(Slides[0].ImagePath);
                }
            }
            catch (Exception ex)
            {
                if (version == _loadVersion)
                    MessageBox.Show("Error loading presentation: " + ex.Message, "Presentation", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                if (version == _loadVersion)
                    LoadingOverlay.Visibility = Visibility.Collapsed;
            }
        }

        private List<SlideItem> ExtractSlides(string path)
        {
            var result = new List<SlideItem>();
            string tempDir = Path.Combine(Path.GetTempPath(), "GoPresenter_Slides");
            Directory.CreateDirectory(tempDir);
            
            // string.GetHashCode() is randomised per process in .NET, so it can't key a disk
            // cache. Use a stable hash of the path + last write time, which also invalidates
            // the cache when the presentation is edited.
            string cacheKey = $"{Path.GetFullPath(path).ToLowerInvariant()}|{File.GetLastWriteTimeUtc(path).Ticks}";
            string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(cacheKey)))[..16];
            string cacheFolder = Path.Combine(tempDir, Path.GetFileNameWithoutExtension(path) + "_" + hash);
            Directory.CreateDirectory(cacheFolder);

            // Fast path: slides already exported for this exact file version.
            string doneMarker = Path.Combine(cacheFolder, ".complete");
            if (File.Exists(doneMarker))
            {
                var cached = Directory.GetFiles(cacheFolder, "slide_*.jpg")
                    .Select(f => (file: f, n: int.TryParse(Path.GetFileNameWithoutExtension(f).Substring(6), out var n) ? n : 0))
                    .Where(x => x.n > 0)
                    .OrderBy(x => x.n)
                    .Select(x => new SlideItem { ImagePath = x.file, SlideName = $"Slide {x.n}" })
                    .ToList();
                if (cached.Count > 0) return cached;
            }
            
            Type? pptType = Type.GetTypeFromProgID("PowerPoint.Application");
            if (pptType == null) throw new Exception("PowerPoint is not installed on this system.");
            
            dynamic? pptApp = null;
            dynamic? presentation = null;
            bool pptWasAlreadyRunning = false;
            try
            {
                // PowerPoint is single-instance: if the user already has it open we attach to
                // that instance, and must not Quit() it afterwards.
                pptWasAlreadyRunning = System.Diagnostics.Process.GetProcessesByName("POWERPNT").Length > 0;
                pptApp = Activator.CreateInstance(pptType);
                if (pptApp == null) throw new Exception("Failed to start PowerPoint.");
                
                // msoFalse = 0 (WithWindow = false)
                presentation = pptApp.Presentations.Open(path, 0, 0, 0);
                int count = presentation.Slides.Count;
                
                for (int i = 1; i <= count; i++)
                {
                    string outPath = Path.Combine(cacheFolder, $"slide_{i}.jpg");
                    if (!File.Exists(outPath))
                    {
                        presentation.Slides[i].Export(outPath, "JPG", 1280, 720);
                    }
                    result.Add(new SlideItem { ImagePath = outPath, SlideName = $"Slide {i}" });
                }
                File.WriteAllText(doneMarker, count.ToString());
            }
            finally
            {
                try { if (presentation != null) presentation.Close(); } catch { }
                try
                {
                    if (pptApp is { } app && !pptWasAlreadyRunning && (int)app.Presentations.Count == 0)
                        app.Quit();
                }
                catch { }
            }
            
            return result;
        }

        public void RefreshPreview()
        {
            if (ListPrimarySlides.SelectedItem is SlideItem slide)
            {
                PreviewOutputRequested?.Invoke(slide.ImagePath);
            }
            else if (ListPrimarySlides.Items.Count > 0)
            {
                ListPrimarySlides.SelectedIndex = 0;
                if (ListPrimarySlides.SelectedItem is SlideItem firstSlide)
                {
                    PreviewOutputRequested?.Invoke(firstSlide.ImagePath);
                }
            }
        }

        private void ListPrimarySlides_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ListPrimarySlides.SelectedItem is SlideItem slide)
            {
                PreviewOutputRequested?.Invoke(slide.ImagePath);
            }
        }

        private void ListPrimarySlides_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var item = ItemsControl.ContainerFromElement(ListPrimarySlides, e.OriginalSource as DependencyObject) as ListBoxItem;
            if (item != null && item.DataContext is SlideItem slide)
            {
                ListPrimarySlides.SelectedItem = slide;
                PreviewOutputRequested?.Invoke(slide.ImagePath);
            }
        }

        private void ListSecondarySlides_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ListSecondarySlides.SelectedItem is SlideItem slide)
            {
                SendToOutputRequested?.Invoke(slide.ImagePath);
            }
        }

        private void ListSecondarySlides_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var item = ItemsControl.ContainerFromElement(ListSecondarySlides, e.OriginalSource as DependencyObject) as ListBoxItem;
            if (item != null && item.DataContext is SlideItem slide)
            {
                ListSecondarySlides.SelectedItem = slide;
                SendToOutputRequested?.Invoke(slide.ImagePath);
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
                }
            }
        }

        // ── CRUD handlers ─────────────────────────────────────────────────────

        private void BtnAdd_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new MediaEditDialog(Window.GetWindow(this), forPresentation: true);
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
            var dlg = new MediaEditDialog(Window.GetWindow(this), item, forPresentation: true);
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

        // ── List events ───────────────────────────────────────────────────────

        private void MediaList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ShowDetail(MediaList.SelectedItem as MediaItem);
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
                MakePrimarySlideLive();
                e.Handled = true;
            }
        }

        // The preview slides sit in the shared preview panel, outside this view, so they need their own Enter handler.
        private void ListPrimarySlides_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                MakePrimarySlideLive();
                e.Handled = true;
            }
        }

        private void ListPrimarySlides_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            MakePrimarySlideLive();
            e.Handled = true;
        }

        private void MakePrimarySlideLive()
        {
            if (Slides.Count > 0)
            {
                if (ListPrimarySlides.SelectedIndex < 0)
                {
                    ListPrimarySlides.SelectedIndex = 0;
                }

                if (ListPrimarySlides.SelectedItem is SlideItem selectedSlide)
                {
                    MakeLive(selectedSlide.ImagePath);
                    SendToOutputRequested?.Invoke(selectedSlide.ImagePath);
                }
            }
        }
    }
}
