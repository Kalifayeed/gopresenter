using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GoPresenter.Models;
using GoPresenter.Repositories;

namespace GoPresenter.Views
{
    public partial class ThemesView : UserControl, IViewProvider
    {
        public event Action<Theme>? ThemeSelectedForOutput;
        public event Action<Theme?>? SelectionStateChanged;

        private Theme? _selected;

        public ThemesView()
        {
            InitializeComponent();
            
            if (ThemesRightPanel.Parent is Grid parentGrid)
            {
                parentGrid.Children.Remove(ThemesRightPanel);
            }
            
            Loaded += (_, _) => RefreshList();
        }

        public UIElement? PreviewPanel => ThemesRightPanel;
        public UIElement? LivePanel => null;

        public void OpenDropdown(UIElement target)
        {
            PopupDelete.IsEnabled = _selected != null;
            PopupSetDefault.IsEnabled = _selected != null && !_selected.IsDefault;
            PopupApplyTheme.IsEnabled = _selected != null;
            ThemesPopup.PlacementTarget = target;
            ThemesPopup.IsOpen = true;
        }

        public void UploadImage() => BtnAdd_Click(this, new RoutedEventArgs());

        /// <summary>Re-reads the themes, e.g. after the default was changed from the header.</summary>
        public void Reload() => RefreshList(TbSearch.Text);
        public void DeleteTheme() => BtnDelete_Click(this, new RoutedEventArgs());
        public void SetDefaultTheme() => BtnSetDefault_Click(this, new RoutedEventArgs());
        public void ApplyTheme() => BtnApplyTheme_Click(this, new RoutedEventArgs());

        private void RefreshList(string? query = null)
        {
            var themes = string.IsNullOrWhiteSpace(query)
                ? ThemeRepository.GetAll()
                : ThemeRepository.GetAll().Where(t => t.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

            // Swapping the source clears the selection, which resets _selected — remember it first
            // so the item survives (e.g. one just picked from the schedule before this view appeared).
            var keep = _selected;
            ThemeList.ItemsSource = themes;
            TbThemeCount.Text = themes.Count == 1 ? "1 theme" : $"{themes.Count} themes";

            if (keep != null)
            {
                ThemeList.SelectedItem = themes.FirstOrDefault(t => t.Id == keep.Id);
            }
        }

        private void ShowDetail(Theme? theme)
        {
            _selected = theme;
            bool hasSelection = theme != null;

            PopupDelete.IsEnabled = hasSelection;
            PopupSetDefault.IsEnabled = hasSelection && !theme!.IsDefault;
            PopupApplyTheme.IsEnabled = hasSelection;
            SelectionStateChanged?.Invoke(theme);

            if (!hasSelection)
            {
                PanelEmpty.Visibility = Visibility.Visible;
                PanelDetail.Visibility = Visibility.Collapsed;
                return;
            }

            PanelEmpty.Visibility = Visibility.Collapsed;
            PanelDetail.Visibility = Visibility.Visible;

            if (!string.IsNullOrWhiteSpace(theme!.BackgroundImagePath) && System.IO.File.Exists(theme.BackgroundImagePath))
            {
                try
                {
                    DetailPreviewBorder.Background = new ImageBrush(new System.Windows.Media.Imaging.BitmapImage(new Uri(theme.BackgroundImagePath)));
                }
                catch
                {
                    DetailPreviewBorder.Background = Brushes.Black;
                }
            }
            else
            {
                DetailPreviewBorder.Background = Brushes.Black;
            }

            // Detail fields
            TbDetailName.Text = theme.Name;
            DetailDefaultBadge.Visibility = theme.IsDefault ? Visibility.Visible : Visibility.Collapsed;
            
            DetailBgImage.Text = string.IsNullOrWhiteSpace(theme.BackgroundImagePath) ? "None" : theme.BackgroundImagePath;
        }

        private void BtnAdd_Click(object sender, RoutedEventArgs e)
        {
            ThemesPopup.IsOpen = false;
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title  = "Select Background Image",
                Filter = "Images|*.jpg;*.jpeg;*.png;*.bmp;*.gif",
            };
            if (dlg.ShowDialog() == true)
            {
                try
                {
                    // Theme names are a unique index; "background.jpg" from two folders must not collide.
                    var baseName = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName);
                    var existing = ThemeRepository.GetAll().Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var name = baseName;
                    for (int n = 2; existing.Contains(name); n++) name = $"{baseName} ({n})";

                    var newTheme = new Theme
                    {
                        Name = name,
                        BackgroundImagePath = dlg.FileName,
                        IsDefault = false
                    };
                    ThemeRepository.Insert(newTheme);
                    _selected = newTheme;
                    RefreshList(TbSearch.Text);
                    ThemeList.ScrollIntoView(ThemeList.SelectedItem);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Failed to save theme.\n\n{ex.Message}", "Save Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void BtnEdit_Click(object sender, RoutedEventArgs e)
        {
            ThemesPopup.IsOpen = false;
            if (_selected == null) return;

            // Edit a fresh copy so cancelling leaves the listed theme untouched.
            var theme = ThemeRepository.GetById(_selected.Id);
            if (theme == null) return;

            var dlg = new ThemeEditDialog(theme) { Owner = Window.GetWindow(this) };
            if (dlg.ShowDialog() != true) return;

            _selected = theme;
            RefreshList(TbSearch.Text);
            ShowDetail(theme);
        }

        private void BtnDelete_Click(object sender, RoutedEventArgs e)
        {
            ThemesPopup.IsOpen = false;
            if (_selected == null) return;
            var confirm = MessageBox.Show($"Delete \"{_selected.Name}\"?\n\nThis action cannot be undone.", "Confirm Delete", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;
            try
            {
                ThemeRepository.Delete(_selected.Id);
                _selected = null;
                ShowDetail(null);
                RefreshList(TbSearch.Text);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to delete theme.\n\n{ex.Message}", "Delete Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnSetDefault_Click(object sender, RoutedEventArgs e)
        {
            ThemesPopup.IsOpen = false;
            if (_selected == null) return;
            try
            {
                _selected.IsDefault = true;
                ThemeRepository.Update(_selected);
                RefreshList(TbSearch.Text);
                ShowDetail(ThemeRepository.GetById(_selected.Id));
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to set default theme.\n\n{ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnApplyTheme_Click(object sender, RoutedEventArgs e)
        {
            ThemesPopup.IsOpen = false;
            if (_selected == null) return;
            ThemeSelectedForOutput?.Invoke(_selected);
        }

        private void ThemeList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ShowDetail(ThemeList.SelectedItem as Theme);
        }

        private void ThemeList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            BtnApplyTheme_Click(sender, e);
        }

        private void TbSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            RefreshList(TbSearch.Text);
        }
    }
}
