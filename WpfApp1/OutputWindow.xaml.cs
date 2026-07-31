using System.Windows;
using System.Windows.Media;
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
        private LibVLC? _libVlc;
        private LibVLCSharp.Shared.MediaPlayer? _mediaPlayer;

        public OutputWindow()
        {
            InitializeComponent();
            InitializeVlc();
        }

        // ── VLC initialisation ────────────────────────────────────────────────
        private void InitializeVlc()
        {
            try
            {
                Core.Initialize();
                _libVlc      = new LibVLC();
                _mediaPlayer = new LibVLCSharp.Shared.MediaPlayer(_libVlc);
                VideoView.MediaPlayer = _mediaPlayer;
            }
            catch (Exception ex)
            {
                // VLC native libs may not be present during design-time; swallow.
                System.Diagnostics.Debug.WriteLine($"[VLC] Init failed: {ex.Message}");
            }
        }

        // ── Public API ────────────────────────────────────────────────────────

        public void ShowText(string text, string? colorHex = null, double fontSize = 12)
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

            TextLayer.Visibility      = Visibility.Visible;
            BackgroundLayer.Visibility = Visibility.Visible;
            VideoView.Visibility       = Visibility.Collapsed;
        }

        private Media? _currentMedia;

        /// <summary>Plays a video file on the output screen.</summary>
        public void PlayVideo(string filePath)
        {
            if (_libVlc == null || _mediaPlayer == null) return;
            EnsureNotBlackout();

            TextLayer.Visibility  = Visibility.Collapsed;
            VideoView.Visibility  = Visibility.Visible;

            if (_currentMedia != null)
            {
                _currentMedia.Dispose();
            }

            _currentMedia = new Media(_libVlc, filePath, FromType.FromPath);
            _mediaPlayer.Play(_currentMedia);
        }

        /// <summary>Sets the background image behind the text layer.</summary>
        public void SetBackground(ImageSource? source, Stretch stretch = Stretch.UniformToFill)
        {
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
        }

        /// <summary>Activates the blackout overlay (instant blank screen).</summary>
        public void Blackout()
        {
            BlackoutOverlay.Visibility = Visibility.Visible;
        }

        /// <summary>Removes the blackout overlay without changing any content.</summary>
        public void ResumeFromBlackout()
        {
            BlackoutOverlay.Visibility = Visibility.Collapsed;
        }

        // ── Helpers ───────────────────────────────────────────────────────────
        private void StopVideo()
        {
            if (_mediaPlayer?.IsPlaying == true)
                _mediaPlayer.Stop();
        }

        private void EnsureNotBlackout()
        {
            if (BlackoutOverlay.Visibility == Visibility.Visible)
                BlackoutOverlay.Visibility = Visibility.Collapsed;
        }

        protected override void OnClosed(EventArgs e)
        {
            _currentMedia?.Dispose();
            _mediaPlayer?.Dispose();
            _libVlc?.Dispose();
            base.OnClosed(e);
        }
    }
}
