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
    public partial class ThemesView : UserControl
    {
        public event Action<Theme>? ThemeSelectedForOutput;
        private Theme? _selected;

        public ThemesView()
        {
            InitializeComponent();
            Loaded += (_, _) => RefreshList();
        }

        private void RefreshList(string? query = null)
        {
            var themes = string.IsNullOrWhiteSpace(query)
                ? ThemeRepository.GetAll()
                : ThemeRepository.GetAll().Where(t => t.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

            ThemeList.ItemsSource = themes;
            TbThemeCount.Text = themes.Count == 1 ? "1 theme" : $"{themes.Count} themes";

            if (_selected != null)
            {
                ThemeList.SelectedItem = themes.FirstOrDefault(t => t.Id == _selected.Id);
            }
        }

        private void ShowDetail(Theme? theme)
        {
            _selected = theme;
            bool hasSelection = theme != null;

            BtnEdit.IsEnabled = hasSelection;
            BtnDelete.IsEnabled = hasSelection;

            if (!hasSelection)
            {
                PanelEmpty.Visibility = Visibility.Visible;
                PanelDetail.Visibility = Visibility.Collapsed;
                return;
            }

            PanelEmpty.Visibility = Visibility.Collapsed;
            PanelDetail.Visibility = Visibility.Visible;

            DetailPreviewBorder.Background = new SolidColorBrush(TryParseColor(theme!.BackgroundColor, Colors.Black));
            DetailPreviewText.Foreground = new SolidColorBrush(TryParseColor(theme.FontColor, Colors.White));
            DetailPreviewText.FontFamily = new FontFamily(theme.FontFamily);
            DetailPreviewText.FontSize = Math.Max(8, Math.Min(theme.FontSize * 0.38, 48));

            // Detail fields
            TbDetailName.Text = theme.Name;
            DetailDefaultBadge.Visibility = theme.IsDefault ? Visibility.Visible : Visibility.Collapsed;
            
            DetailBgColor.Text = theme.BackgroundColor;
            DetailFont.Text = theme.FontFamily;
            DetailSize.Text = $"{theme.FontSize}px";
            DetailFontColor.Text = theme.FontColor;
            DetailBgImage.Text = string.IsNullOrWhiteSpace(theme.BackgroundImagePath) ? "None" : theme.BackgroundImagePath;

            BtnDetailEdit.IsEnabled = true;
            BtnDetailDelete.IsEnabled = true;
            BtnSetDefault.IsEnabled = !theme.IsDefault;
        }

        private Color TryParseColor(string hex, Color fallback)
        {
            try
            {
                if (ColorConverter.ConvertFromString(hex) is Color color)
                    return color;
            }
            catch { }
            return fallback;
        }

        private void BtnAdd_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new ThemeEditDialog(Window.GetWindow(this));
            if (dlg.ShowDialog() == true && dlg.Result is { } newTheme)
            {
                try
                {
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
            if (_selected == null) return;
            var dlg = new ThemeEditDialog(Window.GetWindow(this), _selected);
            if (dlg.ShowDialog() == true && dlg.Result is { } updated)
            {
                try
                {
                    ThemeRepository.Update(updated);
                    _selected = updated;
                    RefreshList(TbSearch.Text);
                    ShowDetail(ThemeRepository.GetById(updated.Id));
                    ThemeList.ScrollIntoView(ThemeList.SelectedItem);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Failed to update theme.\n\n{ex.Message}", "Save Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void BtnDelete_Click(object sender, RoutedEventArgs e)
        {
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
            if (_selected == null) return;
            ThemeSelectedForOutput?.Invoke(_selected);
        }

        private void ThemeList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ShowDetail(ThemeList.SelectedItem as Theme);
        }

        private void ThemeList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            BtnEdit_Click(sender, e);
        }

        private void TbSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            RefreshList(TbSearch.Text);
        }
    }
}
