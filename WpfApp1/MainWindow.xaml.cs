using System.Windows;
using System.Windows.Media;
using GoPresenter.Views;
using GoPresenter.Models;
using Microsoft.Win32;

namespace GoPresenter
{
    /// <summary>
    /// Operator / control window – the presenter sees this on their laptop.
    /// It communicates with <see cref="OutputWindow"/> to push content to the
    /// secondary (audience-facing) display.
    /// </summary>
    public partial class MainWindow : Window
    {
        private readonly OutputWindow _output;
        private bool _isBlackout = false;
        private bool _isSecondaryCleared = false;

        // Keep the full text/content for the primary preview so we don't send truncated strings to live
        private string? _primaryFullContent;
        private string  _primaryColorHex = "#FFFFFF";
        private Announcement? _primaryAnnouncement;
        
        private string? _secondaryFullContent;
        private string  _secondaryColorHex = "#FFFFFF";
        private Announcement? _secondaryAnnouncement;

        // Cached view instances (created on first navigate)
        private SongsView?          _songsView;
        private ScriptureView?      _scriptureView;
        private AnnouncementsView?  _announcementsView;
        private MediaView?          _mediaView;
        private ThemesView?         _themesView;
        private PresentationsView?  _presentationsView;

        public MainWindow(OutputWindow output)
        {
            InitializeComponent();
            _output = output;

            Closed += (_, _) => 
            {
                SystemEvents.DisplaySettingsChanged -= SystemEvents_DisplaySettingsChanged;
                _output?.Close();
            };

            // Default to Songs section on startup
            Loaded += (_, _) => 
            {
                var defaultTheme = GoPresenter.Repositories.ThemeRepository.GetDefault();
                if (defaultTheme != null)
                {
                    OnThemeOutput(defaultTheme);
                }
                NavigateToSongs();
                UpdateOutputStatus();
            };

            SystemEvents.DisplaySettingsChanged += SystemEvents_DisplaySettingsChanged;
        }

        private void SystemEvents_DisplaySettingsChanged(object? sender, System.EventArgs e)
        {
            UpdateOutputStatus();
        }

        // ── Navigation ────────────────────────────────────────────────────────

        private void BtnSongs_Click(object sender, RoutedEventArgs e)
            => NavigateToSongs();

        private void BtnScripture_Click(object sender, RoutedEventArgs e)
            => NavigateToScripture();

        private void BtnAnnouncements_Click(object sender, RoutedEventArgs e)
            => NavigateToAnnouncements();

        private void BtnMedia_Click(object sender, RoutedEventArgs e)
            => NavigateToMedia();

        private void BtnPresentations_Click(object sender, RoutedEventArgs e)
            => NavigateToPresentations();

        private void BtnThemes_Click(object sender, RoutedEventArgs e)
            => NavigateToThemes();

        private void BtnSettings_Click(object sender, RoutedEventArgs e)
        {
            if (MonitorsPopup.IsOpen)
            {
                MonitorsPopup.IsOpen = false;
                return;
            }
            LoadMonitorsIntoPopup();
            MonitorsPopup.IsOpen = true;
        }

        private void NavigateToSongs()
        {
            TbCurrentSection.Text = "Songs";
            TbCurrentItem.Text    = "Add, edit or select a song";

            if (_songsView == null)
            {
                _songsView = new SongsView();
                _songsView.SendToOutputRequested  += text => OnSendToOutput(text);
                _songsView.PreviewNextRequested   += text => OnPreviewNext(text);
            }

            MainContentArea.Content = _songsView;
        }

        private void NavigateToScripture()
        {
            TbCurrentSection.Text = "Scripture";
            TbCurrentItem.Text    = "Browse or search the Bible";

            if (_scriptureView == null)
            {
                _scriptureView = new ScriptureView();
                _scriptureView.SendToOutputRequested += (text, color) => OnSendToOutput(text, color);
                _scriptureView.PreviewNextOutputRequested += (text, color) => OnPreviewNext(text, color);
            }

            MainContentArea.Content = _scriptureView;
        }

        private void NavigateToAnnouncements()
        {
            TbCurrentSection.Text = "Announcements";
            TbCurrentItem.Text    = "Manage announcements";

            if (_announcementsView == null)
            {
                _announcementsView = new AnnouncementsView();
                _announcementsView.SendToOutputRequested += OnAnnouncementOutput;
                _announcementsView.PreviewOutputRequested += OnAnnouncementPreview;
            }

            MainContentArea.Content = _announcementsView;
        }

        private void NavigateToMedia()
        {
            TbCurrentSection.Text = "Media";
            TbCurrentItem.Text    = "Manage images, audio, and video";

            if (_mediaView == null)
            {
                _mediaView = new MediaView();
                _mediaView.SendToOutputRequested += OnMediaOutput;
                _mediaView.PreviewOutputRequested += OnMediaPreview;
            }

            MainContentArea.Content = _mediaView;
        }

        private void NavigateToThemes()
        {
            TbCurrentSection.Text = "Themes";
            TbCurrentItem.Text    = "Manage presentation themes";

            if (_themesView == null)
            {
                _themesView = new ThemesView();
                _themesView.ThemeSelectedForOutput += OnThemeOutput;
            }

            MainContentArea.Content = _themesView;
        }

        private void NavigateToPresentations()
        {
            TbCurrentSection.Text = "PPT";
            TbCurrentItem.Text    = "Upload and project PPT files";

            if (_presentationsView == null)
            {
                _presentationsView = new PresentationsView();
                _presentationsView.SendToOutputRequested += OnPresentationOutput;
                _presentationsView.PreviewOutputRequested += OnPresentationPreview;
            }

            MainContentArea.Content = _presentationsView;
        }

        private void LoadMonitorsIntoPopup()
        {
            var screens = WpfScreenHelper.Screen.AllScreens.ToList();
            var screenModels = screens.Select((s, i) => new ScreenModel
            {
                DeviceName  = s.DeviceName,
                DisplayName = s.Primary
                    ? $"Screen {i + 1} (Primary)  {s.Bounds.Width}×{s.Bounds.Height}"
                    : $"Screen {i + 1}  {s.Bounds.Width}×{s.Bounds.Height}"
            }).ToList();

            screenModels.Insert(0, new ScreenModel { DeviceName = "", DisplayName = "Default" });

            CbPopupPrimary.ItemsSource   = screenModels;
            CbPopupSecondary.ItemsSource = screenModels;

            var ctrl   = GoPresenter.Repositories.SettingsRepository.GetValue("ControlMonitorName") ?? "";
            var output = GoPresenter.Repositories.SettingsRepository.GetValue("OutputMonitorName")  ?? "";

            CbPopupPrimary.SelectedItem   = screenModels.FirstOrDefault(m => m.DeviceName == ctrl)   ?? screenModels[0];
            CbPopupSecondary.SelectedItem = screenModels.FirstOrDefault(m => m.DeviceName == output) ?? screenModels[0];
            CbPopupSecondary.IsEnabled    = screens.Count >= 2;
        }

        private void BtnSaveMonitors_Click(object sender, RoutedEventArgs e)
        {
            if (CbPopupPrimary.SelectedItem is ScreenModel primary)
                GoPresenter.Repositories.SettingsRepository.SetValue("ControlMonitorName", primary.DeviceName);

            if (CbPopupSecondary.SelectedItem is ScreenModel secondary)
                GoPresenter.Repositories.SettingsRepository.SetValue("OutputMonitorName", secondary.DeviceName);

            MonitorsPopup.IsOpen = false;
            UpdateOutputStatus();
        }

        private void NavigatePlaceholder(string section)
        {
            TbCurrentSection.Text = section;
            TbCurrentItem.Text    = $"Coming soon…";
            MainContentArea.Content = null;
        }

        private void RestorePrimaryPreviewBackground()
        {
            try
            {
                var defaultTheme = GoPresenter.Repositories.ThemeRepository.GetDefault();
                if (defaultTheme != null && !string.IsNullOrWhiteSpace(defaultTheme.BackgroundImagePath))
                {
                    var bmp = new System.Windows.Media.Imaging.BitmapImage(new Uri(defaultTheme.BackgroundImagePath, UriKind.Absolute));
                    var brush = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
                    PrimaryPreviewBorder.Background = brush;
                }
                else
                {
                    var blackBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0D1117"));
                    PrimaryPreviewBorder.Background = blackBrush;
                }
            }
            catch { }
        }

        private void RestoreDefaultBackground()
        {
            try
            {
                var defaultTheme = GoPresenter.Repositories.ThemeRepository.GetDefault();
                if (defaultTheme != null && !string.IsNullOrWhiteSpace(defaultTheme.BackgroundImagePath))
                {
                    var bmp = new System.Windows.Media.Imaging.BitmapImage(new Uri(defaultTheme.BackgroundImagePath, UriKind.Absolute));
                    _output.SetBackground(bmp);
                    var brush = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
                    PrimaryPreviewBorder.Background = brush;
                    SecondaryPreviewBorder.Background = brush;
                }
                else
                {
                    _output.SetBackground(null);
                    var blackBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0D1117"));
                    PrimaryPreviewBorder.Background = blackBrush;
                    SecondaryPreviewBorder.Background = blackBrush;
                }
            }
            catch { }
        }

        private void OnSendToOutput(string text, string colorHex = "#FFFFFF")
        {
            _isSecondaryCleared = false;
            _secondaryFullContent = text;
            _secondaryColorHex = colorHex;
            RestoreDefaultBackground();

            _output.ShowText(text, colorHex);
            string display = text.Length > 120 ? text[..120] + "\u2026" : text;
            // Secondary preview = what is now live on screen
            TbSecondaryPreviewContent.Text = display;
            // Primary preview is updated separately by OnPreviewNext (queue mode),
            // but keep it in sync for direct (non-queue) sends.
            TbPrimaryPreviewContent.Text = display;

            try 
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colorHex));
                TbSecondaryPreviewContent.Foreground = brush;
                TbPrimaryPreviewContent.Foreground = brush;
            } 
            catch 
            {
                TbSecondaryPreviewContent.Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x94, 0x9E));
                TbPrimaryPreviewContent.Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x94, 0x9E));
            }
        }

        /// <summary>
        /// Called by SongsView when the queue advances; shows the next song
        /// on the primary (operator) monitor preview bar.
        /// </summary>
        private void OnPreviewNext(string? nextLyrics, string colorHex = "#FFFFFF")
        {
            RestorePrimaryPreviewBackground();
            _primaryFullContent = nextLyrics;
            _primaryColorHex = colorHex;
            if (nextLyrics == null)
            {
                TbPrimaryPreviewContent.Text = "End of queue";
            }
            else
            {
                string preview = nextLyrics.Length > 120
                    ? nextLyrics[..120] + "\u2026"
                    : nextLyrics;
                TbPrimaryPreviewContent.Text = preview;
            }

            try 
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colorHex));
                TbPrimaryPreviewContent.Foreground = brush;
            } 
            catch 
            {
                TbPrimaryPreviewContent.Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x94, 0x9E));
            }
        }

        private void OnAnnouncementPreview(Announcement ann)
        {
            _primaryFullContent = "ANN:" + ann.Id;
            _primaryAnnouncement = ann;
            TbPrimaryPreviewContent.Text = "";
            TbPrimaryPreviewContent.Foreground = Brushes.White;

            try
            {
                if (!string.IsNullOrWhiteSpace(ann.ImagePath) && System.IO.File.Exists(ann.ImagePath))
                {
                    var bmp = new System.Windows.Media.Imaging.BitmapImage(new Uri(ann.ImagePath, UriKind.Absolute));
                    var brush = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
                    PrimaryPreviewBorder.Background = brush;
                }
                else
                {
                    RestorePrimaryPreviewBackground();
                }
            }
            catch { }
        }

        private void OnAnnouncementOutput(Announcement ann)
        {
            _isSecondaryCleared = false;
            _secondaryFullContent = "ANN:" + ann.Id;
            _secondaryAnnouncement = ann;
            try
            {
                if (!string.IsNullOrWhiteSpace(ann.ImagePath) && System.IO.File.Exists(ann.ImagePath))
                {
                    var bmp = new System.Windows.Media.Imaging.BitmapImage(new Uri(ann.ImagePath, UriKind.Absolute));
                    _output.SetBackground(bmp);
                    var brush = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
                    PrimaryPreviewBorder.Background = brush;
                    SecondaryPreviewBorder.Background = brush;
                }
                else
                {
                    RestoreDefaultBackground();
                }
            }
            catch { }

            _output.ShowText(ann.Body ?? string.Empty);
            
            TbPrimaryPreviewContent.Text = "";
            TbSecondaryPreviewContent.Text = "";
            TbPrimaryPreviewContent.Foreground = Brushes.White;
            TbSecondaryPreviewContent.Foreground = Brushes.White;
        }

        private void OnMediaPreview(string filePath)
        {
            _primaryFullContent = "MEDIA:" + filePath;
            TbPrimaryPreviewContent.Text = "";
            
            var ext = System.IO.Path.GetExtension(filePath).ToLower();
            if (ext is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".gif")
            {
                try
                {
                    var brush = new ImageBrush(new System.Windows.Media.Imaging.BitmapImage(new Uri(filePath, UriKind.Absolute))) { Stretch = Stretch.UniformToFill };
                    PrimaryPreviewBorder.Background = brush;
                }
                catch { }
            }
            else
            {
                PrimaryPreviewBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0D1117"));
            }
        }

        private void OnMediaOutput(string filePath)
        {
            _isSecondaryCleared = false;
            _secondaryFullContent = "MEDIA:" + filePath;
            var ext = System.IO.Path.GetExtension(filePath).ToLower();
            if (ext is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".gif")
            {
                // Background image
                try
                {
                    var bmp = new System.Windows.Media.Imaging.BitmapImage(new Uri(filePath, UriKind.Absolute));
                    _output.SetBackground(bmp);
                    _output.ShowText(""); // Clear any left over text

                    var brush = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
                    PrimaryPreviewBorder.Background = brush;
                    SecondaryPreviewBorder.Background = brush;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Error showing image: {ex.Message}");
                }
                
                TbPrimaryPreviewContent.Text = "";
                TbSecondaryPreviewContent.Text = "";
            }
            else if (ext is ".ppt" or ".pptx")
            {
                // Launch PowerPoint presentation
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = filePath,
                        UseShellExecute = true
                    });
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Failed to launch presentation: {ex.Message}");
                }
                TbPrimaryPreviewContent.Text = "";
                TbSecondaryPreviewContent.Text = "";
            }
            else
            {
                // Video/audio
                _output.PlayVideo(filePath);
                PrimaryPreviewBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0D1117"));
                SecondaryPreviewBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0D1117"));
                TbPrimaryPreviewContent.Text = "";
                TbSecondaryPreviewContent.Text = "";
            }
        }

        private void OnPresentationPreview(string slidePath)
        {
            _primaryFullContent = "PPT:" + slidePath;
            TbPrimaryPreviewContent.Text = "";
            
            try
            {
                var brush = new ImageBrush(new System.Windows.Media.Imaging.BitmapImage(new Uri(slidePath, UriKind.Absolute))) { Stretch = Stretch.UniformToFill };
                PrimaryPreviewBorder.Background = brush;
            }
            catch { }
        }

        private void OnPresentationOutput(string slidePath)
        {
            _isSecondaryCleared = false;
            _secondaryFullContent = "PPT:" + slidePath;
            try
            {
                var bmp = new System.Windows.Media.Imaging.BitmapImage(new Uri(slidePath, UriKind.Absolute));
                _output.SetBackground(bmp);
                _output.ShowText(""); 

                var brush = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
                SecondaryPreviewBorder.Background = brush;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error showing slide: {ex.Message}");
            }
            
            TbSecondaryPreviewContent.Text = "";
        }

        private void OnThemeOutput(Theme theme)
        {
            // Set the output window styling based on the theme
            try
            {
                if (!string.IsNullOrWhiteSpace(theme.BackgroundImagePath))
                {
                    var brush = new ImageBrush(new System.Windows.Media.Imaging.BitmapImage(new Uri(theme.BackgroundImagePath))) { Stretch = Stretch.UniformToFill };
                    _output.SetBackground(new System.Windows.Media.Imaging.BitmapImage(new Uri(theme.BackgroundImagePath)));
                    PrimaryPreviewBorder.Background = brush;
                    SecondaryPreviewBorder.Background = brush;
                }
                else
                {
                    _output.SetBackground(null);
                    var defaultBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0D1117"));
                    PrimaryPreviewBorder.Background = defaultBrush;
                    SecondaryPreviewBorder.Background = defaultBrush;
                }
                
                string display = $"Theme applied: {theme.Name}";
                TbPrimaryPreviewContent.Text = display;
                TbSecondaryPreviewContent.Text = display;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error applying theme: {ex.Message}");
            }
        }

        // ── Preview-bar controls ──────────────────────────────────────────────

        private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                if (e.OriginalSource is System.Windows.Controls.TextBox)
                    return;

                if (MainContentArea.Content is MediaView || 
                    MainContentArea.Content is AnnouncementsView || 
                    MainContentArea.Content is SongsView)
                    return;

                BtnLivePrimary_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (e.Key == System.Windows.Input.Key.C && (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) == System.Windows.Input.ModifierKeys.Control)
            {
                if (e.OriginalSource is System.Windows.Controls.TextBox)
                    return;

                if (_isSecondaryCleared)
                {
                    BtnLiveSecondary_Click(this, new RoutedEventArgs());
                }
                else
                {
                    BtnClearSecondary_Click(this, new RoutedEventArgs());
                }
                e.Handled = true;
            }
        }

        private void BtnLivePrimary_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_primaryFullContent)) return;

            if (_primaryFullContent.StartsWith("MEDIA:"))
            {
                OnMediaOutput(_primaryFullContent.Substring(6));
            }
            else if (_primaryFullContent.StartsWith("ANN:"))
            {
                if (_primaryAnnouncement != null)
                {
                    OnAnnouncementOutput(_primaryAnnouncement);
                }
            }
            else if (_primaryFullContent.StartsWith("PPT:"))
            {
                string slidePath = _primaryFullContent.Substring(4);
                OnPresentationOutput(slidePath);
                _presentationsView?.MakeLive(slidePath);
            }
            else
            {
                OnSendToOutput(_primaryFullContent, _primaryColorHex);
            }
        }

        private void BtnClearPrimary_Click(object sender, RoutedEventArgs e)
        {
            _primaryFullContent = null;
            TbPrimaryPreviewContent.Text = "No slide selected";
        }

        private void BtnLiveSecondary_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_secondaryFullContent)) return;

            if (_secondaryFullContent.StartsWith("MEDIA:"))
            {
                OnMediaOutput(_secondaryFullContent.Substring(6));
            }
            else if (_secondaryFullContent.StartsWith("ANN:"))
            {
                if (_secondaryAnnouncement != null)
                {
                    OnAnnouncementOutput(_secondaryAnnouncement);
                }
            }
            else if (_secondaryFullContent.StartsWith("PPT:"))
            {
                string slidePath = _secondaryFullContent.Substring(4);
                OnPresentationOutput(slidePath);
                _presentationsView?.MakeLive(slidePath);
            }
            else
            {
                OnSendToOutput(_secondaryFullContent, _secondaryColorHex);
            }
        }

        private void BtnClearSecondary_Click(object sender, RoutedEventArgs e)
        {
            _isSecondaryCleared = true;
            _output.Clear();
            
            // Re-apply primary theme to output screen
            try
            {
                var defaultTheme = GoPresenter.Repositories.ThemeRepository.GetDefault();
                if (defaultTheme != null)
                {
                    if (!string.IsNullOrWhiteSpace(defaultTheme.BackgroundImagePath))
                    {
                        var bmp = new System.Windows.Media.Imaging.BitmapImage(new Uri(defaultTheme.BackgroundImagePath, UriKind.Absolute));
                        _output.SetBackground(bmp);
                    }
                    else
                    {
                        _output.SetBackground(null);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error applying theme: {ex.Message}");
            }
            
            TbSecondaryPreviewContent.Text = "Secondary output clear";
        }

        private void BtnBlackout_Click(object sender, RoutedEventArgs e)
        {
            _isBlackout = !_isBlackout;
            if (_isBlackout)
            {
                _output.Blackout();
                BtnBlackout.Background = new SolidColorBrush(Color.FromRgb(0x27, 0xAE, 0x60));
                BtnBlackout.Content    = "Resume";
            }
            else
            {
                _output.ResumeFromBlackout();
                BtnBlackout.Background = new SolidColorBrush(Color.FromRgb(0xE5, 0x3E, 0x3E));
                BtnBlackout.Content    = "Blackout";
            }
            UpdateOutputStatus();
        }

        private void UpdateOutputStatus()
        {
            Dispatcher.Invoke(() =>
            {
                var screens = WpfScreenHelper.Screen.AllScreens.ToList();
                bool isConnected = screens.Count > 1;

                if (isConnected)
                {
                    // Reposition _output to the secondary screen
                    var configuredMonitorName = GoPresenter.Repositories.SettingsRepository.GetValue("OutputMonitorName");
                    var selectedScreen = screens.FirstOrDefault(s => s.DeviceName == configuredMonitorName);

                    if (selectedScreen == null)
                    {
                        selectedScreen = screens.FirstOrDefault(s => !s.Primary) ?? screens.Last();
                    }

                    _output.Left = selectedScreen.WpfBounds.Left;
                    _output.Top = selectedScreen.WpfBounds.Top;
                    _output.Width = selectedScreen.WpfBounds.Width;
                    _output.Height = selectedScreen.WpfBounds.Height;
                    _output.Show();

                    if (_isBlackout)
                    {
                        OutputStatusDot.Fill = new SolidColorBrush(Color.FromRgb(0xE5, 0x3E, 0x3E));
                        OutputStatusText.Text = "Blackout";
                    }
                    else
                    {
                        OutputStatusDot.Fill = new SolidColorBrush(Color.FromRgb(0x48, 0xBB, 0x78)); // Green
                        OutputStatusText.Text = "Connected";
                    }
                }
                else
                {
                    _output.Hide();
                    OutputStatusDot.Fill = new SolidColorBrush(Color.FromRgb(0x71, 0x80, 0x96)); // Gray
                    OutputStatusText.Text = "Disconnected";
                }
            });
        }
    }
}

