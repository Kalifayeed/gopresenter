using System.Windows;
using System.Windows.Media;
using GoPresenter.Helpers;
using LibVLCSharp.Shared;

namespace GoPresenter
{
    /// <summary>
    /// Audience-facing output window.
    /// Designed to run borderless and fullscreen on a secondary display.
    /// Controlled entirely by <see cref="MainWindow"/>.
    /// </summary>
    public partial class OutputWindow : Window
    {
        public OutputWindow()
        {
            InitializeComponent();
            BlackScreenService.SettingsChanged += OnBlackScreenSettingsChanged;
            Closed += (_, _) => BlackScreenService.SettingsChanged -= OnBlackScreenSettingsChanged;
        }

        private void OnBlackScreenSettingsChanged()
        {
            Dispatcher.Invoke(() =>
            {
                if (BlackoutOverlay.Visibility == Visibility.Visible)
                {
                    ApplyBlackoutImage();
                }
            });
        }

        // ── Public API ────────────────────────────────────────────────────────

        public void ShowText(string text, string? colorHex = null, double fontSize = 40)
        {
            EnsureNotBlackout();
            StopVideo();

            MainTextBlock.Text = text;
            MainTextBlock.FontSize = fontSize;

            if (!string.IsNullOrEmpty(colorHex))
            {
                try
                {
                    MainTextBlock.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colorHex));
                }
                catch
                {
                    MainTextBlock.Foreground = Brushes.White;
                }
            }
            else
            {
                MainTextBlock.Foreground = Brushes.White;
            }

            BackgroundLayer.Visibility = Visibility.Visible;
            TextLayer.Visibility       = Visibility.Visible;
            VideoView.Visibility       = Visibility.Collapsed;
        }

        /// <summary>Plays a video file on the output screen.</summary>
        public void PlayVideo(string filePath)
        {
            EnsureNotBlackout();
            TextLayer.Visibility  = Visibility.Collapsed;
            VideoView.Visibility  = Visibility.Visible;
            VideoView.Source = new Uri(filePath, UriKind.Absolute);
            VideoView.Play();
        }

        public void PauseVideo() { VideoView.Pause(); }
        public void ResumeVideo() { VideoView.Play(); }
        public void SeekVideo(TimeSpan offset)
        {
            var newPos = VideoView.Position + offset;
            VideoView.Position = newPos < TimeSpan.Zero ? TimeSpan.Zero : newPos;
        }
        public void SetVideoPosition(TimeSpan position)
        {
            VideoView.Position = position < TimeSpan.Zero ? TimeSpan.Zero : position;
        }
        public TimeSpan VideoPosition => VideoView.Position;
        
        /// <summary>Sets the background image behind the text layer.</summary>
        public void SetBackground(ImageSource? source, Stretch stretch = Stretch.UniformToFill)
        {
            StopVideo();
            VideoView.Visibility = Visibility.Collapsed;
            BackgroundLayer.Visibility = Visibility.Visible;

            if (source is null)
            {
                BackgroundImage.Visibility = Visibility.Collapsed;
                BackgroundBrush.Color      = Colors.Black;
            }
            else
            {
                BackgroundImage.Source     = source;
                BackgroundImage.Stretch    = stretch;
                BackgroundImage.Visibility = Visibility.Visible;
            }
        }

        /// <summary>Clears all content layers.</summary>
        public void Clear()
        {
            StopVideo();
            MainTextBlock.Text         = string.Empty;
            TextLayer.Visibility       = Visibility.Collapsed;
            BackgroundImage.Visibility = Visibility.Collapsed;
            BackgroundBrush.Color      = Colors.Black;
            VideoView.Visibility       = Visibility.Collapsed;
            BlackoutOverlay.Visibility = Visibility.Collapsed;
            BlackoutImage.Source       = null;
            BlackoutImage.Visibility   = Visibility.Collapsed;
        }

        /// <summary>Activates the blackout overlay (instant blank screen or custom image/logo).</summary>
        public void Blackout()
        {
            ApplyBlackoutImage();
            BlackoutOverlay.Visibility = Visibility.Visible;
        }

        /// <summary>Removes the blackout overlay without changing any content.</summary>
        public void ResumeFromBlackout()
        {
            BlackoutOverlay.Visibility = Visibility.Collapsed;
            BlackoutImage.Source       = null;
            BlackoutImage.Visibility   = Visibility.Collapsed;
        }

        private void ApplyBlackoutImage()
        {
            var imageSource = BlackScreenService.GetBlackoutImageSource();
            if (imageSource != null)
            {
                BlackoutImage.Source     = imageSource;
                BlackoutImage.Stretch    = BlackScreenService.GetStretch();
                BlackoutImage.Visibility = Visibility.Visible;
            }
            else
            {
                BlackoutImage.Source     = null;
                BlackoutImage.Visibility = Visibility.Collapsed;
            }
        }

        // ── Helpers ───────────────────────────────────────────────────────────
        private void StopVideo()
        {
            try
            {
                VideoView.Stop();
                VideoView.Close();
                VideoView.Source = null;
                VideoView.Visibility = Visibility.Collapsed;
            }
            catch { }
        }

        private void EnsureNotBlackout()
        {
            if (BlackoutOverlay.Visibility == Visibility.Visible)
            {
                BlackoutOverlay.Visibility = Visibility.Collapsed;
                BlackoutImage.Source       = null;
                BlackoutImage.Visibility   = Visibility.Collapsed;
            }
        }

    }
}
