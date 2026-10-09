using System.Windows;
using GoPresenter.Helpers;
using GoPresenter.Models;
using GoPresenter.Repositories;

namespace GoPresenter.Views
{
    /// <summary>Renames a theme and/or swaps its background image.</summary>
    public partial class ThemeEditDialog : Window
    {
        private readonly Theme _theme;
        private string? _imagePath;

        public ThemeEditDialog(Theme theme)
        {
            InitializeComponent();
            DialogLayout.KeepOnScreen(this);
            _theme = theme;
            TbName.Text = theme.Name;
            TbName.SelectAll();
            SetImage(theme.BackgroundImagePath);
        }

        private void SetImage(string? path)
        {
            _imagePath = path;
            TbImage.Text = string.IsNullOrWhiteSpace(path) ? "None" : path;
            ImgPreview.Source = Thumbnails.Load(path);
        }

        private void BtnBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title  = "Select Background Image",
                Filter = "Images|*.jpg;*.jpeg;*.png;*.bmp;*.gif",
            };
            if (dlg.ShowDialog(this) == true) SetImage(dlg.FileName);
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            var name = TbName.Text.Trim();
            if (name.Length == 0)
            {
                MessageBox.Show(this, "Please enter a name for the theme.", "Edit Theme",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                TbName.Focus();
                return;
            }

            // Theme names are a unique index.
            bool taken = ThemeRepository.GetAll().Any(t =>
                t.Id != _theme.Id && string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
            if (taken)
            {
                MessageBox.Show(this, $"A theme called \"{name}\" already exists.", "Edit Theme",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                TbName.Focus();
                return;
            }

            try
            {
                _theme.Name = name;
                _theme.BackgroundImagePath = _imagePath;
                ThemeRepository.Update(_theme);
                DialogResult = true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Failed to save theme.\n\n{ex.Message}", "Save Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
