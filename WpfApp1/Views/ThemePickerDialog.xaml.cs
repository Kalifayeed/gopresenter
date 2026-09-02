using System.Linq;
using System.Windows;
using System.Windows.Controls;
using GoPresenter.Models;
using GoPresenter.Repositories;

namespace GoPresenter.Views
{
    /// <summary>
    /// Modal dialog that lets the user pick a background from their saved themes.
    /// After ShowDialog(), inspect <see cref="DialogResult"/>:
    ///   - true  → <see cref="SelectedImagePath"/> has a path (or null if "Clear" was chosen)
    ///   - false → user cancelled, ignore result
    /// <see cref="Cleared"/> is true when the user explicitly chose to remove the override.
    /// </summary>
    public partial class ThemePickerDialog : Window
    {
        /// <summary>The image path the user selected, or null if they cleared the override.</summary>
        public string? SelectedImagePath { get; private set; }

        /// <summary>True when the user clicked "Use global theme" to remove the override.</summary>
        public bool Cleared { get; private set; }

        public ThemePickerDialog()
        {
            InitializeComponent();
            Loaded += OnLoaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            var themes = ThemeRepository.GetAll()
                .Where(t => !string.IsNullOrWhiteSpace(t.BackgroundImagePath) &&
                            System.IO.File.Exists(t.BackgroundImagePath))
                .ToList();

            if (themes.Count == 0)
            {
                ThemeList.Visibility  = Visibility.Collapsed;
                PanelEmpty.Visibility = Visibility.Visible;
            }
            else
            {
                ThemeList.ItemsSource = themes;
                ThemeList.Visibility  = Visibility.Visible;
                PanelEmpty.Visibility = Visibility.Collapsed;
            }
        }

        private void ThemeList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            BtnSelect.IsEnabled = ThemeList.SelectedItem != null;
        }

        private void ThemeList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (ThemeList.SelectedItem is Theme) Commit();
        }

        private void BtnSelect_Click(object sender, RoutedEventArgs e) => Commit();

        private void BtnClearBg_Click(object sender, RoutedEventArgs e)
        {
            SelectedImagePath = null;
            Cleared           = true;
            DialogResult      = true;
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        private void Commit()
        {
            if (ThemeList.SelectedItem is not Theme theme) return;
            SelectedImagePath = theme.BackgroundImagePath;
            Cleared           = false;
            DialogResult      = true;
        }
    }
}
