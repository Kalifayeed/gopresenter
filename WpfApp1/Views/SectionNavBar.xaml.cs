using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GoPresenter.Views
{
    public partial class SectionNavBar : UserControl
    {
        public static readonly DependencyProperty ActiveSectionProperty =
            DependencyProperty.Register(
                nameof(ActiveSection),
                typeof(string),
                typeof(SectionNavBar),
                new PropertyMetadata(string.Empty, OnActiveSectionChangedStatic));

        public string ActiveSection
        {
            get => (string)GetValue(ActiveSectionProperty);
            set => SetValue(ActiveSectionProperty, value);
        }

        private static void OnActiveSectionChangedStatic(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is SectionNavBar navBar)
            {
                navBar.ApplyActiveSection();
            }
        }

        public SectionNavBar()
        {
            InitializeComponent();
            Loaded += (_, _) => ApplyActiveSection();
        }

        private void ApplyActiveSection()
        {
            ResetButton(BtnNavSongs);
            ResetButton(BtnNavScripture);
            ResetButton(BtnNavAnnouncements);
            ResetButton(BtnNavMedia);
            ResetButton(BtnNavPresentations);
            ResetButton(BtnNavThemes);

            switch (ActiveSection?.ToLowerInvariant())
            {
                case "songs":
                    SetActiveButton(BtnNavSongs);
                    break;
                case "scripture":
                    SetActiveButton(BtnNavScripture);
                    break;
                case "announcements":
                    SetActiveButton(BtnNavAnnouncements);
                    break;
                case "media":
                    SetActiveButton(BtnNavMedia);
                    break;
                case "presentations":
                case "ppt":
                    SetActiveButton(BtnNavPresentations);
                    break;
                case "themes":
                    SetActiveButton(BtnNavThemes);
                    break;
            }
        }

        private void ResetButton(Button btn)
        {
            btn.Background = Brushes.Transparent;
            btn.Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8));
            btn.BorderBrush = Brushes.Transparent;
            btn.BorderThickness = new Thickness(0);
        }

        private void SetActiveButton(Button btn)
        {
            btn.Background = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB));
            btn.Foreground = Brushes.White;
            btn.BorderBrush = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6));
            btn.BorderThickness = new Thickness(1);
        }

        private MainWindow? FindMainWindow()
        {
            if (Application.Current?.MainWindow is MainWindow mw)
                return mw;

            if (Window.GetWindow(this) is MainWindow w)
                return w;

            if (Application.Current != null)
            {
                foreach (Window win in Application.Current.Windows)
                {
                    if (win is MainWindow main)
                        return main;
                }
            }

            return null;
        }

        private void Navigate(string section)
        {
            var mainWindow = FindMainWindow();
            mainWindow?.NavigateToSection(section);
        }

        private void BtnNavSongs_Click(object sender, RoutedEventArgs e)
            => Navigate("Songs");

        private void BtnNavScripture_Click(object sender, RoutedEventArgs e)
            => Navigate("Scripture");

        private void BtnNavAnnouncements_Click(object sender, RoutedEventArgs e)
            => Navigate("Announcements");

        private void BtnNavMedia_Click(object sender, RoutedEventArgs e)
            => Navigate("Media");

        private void BtnNavPresentations_Click(object sender, RoutedEventArgs e)
            => Navigate("Presentations");

        private void BtnNavThemes_Click(object sender, RoutedEventArgs e)
            => Navigate("Themes");
    }
}
