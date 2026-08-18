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
        private LibVLC? _libVLC;
        private LibVLCSharp.Shared.MediaPlayer? _vlcMediaPlayer;

        public OutputWindow()
        {
            InitializeComponent();
            BlackScreenService.SettingsChanged += OnBlackScreenSettingsChanged;
            Closed += (_, _) => BlackScreenService.SettingsChanged -= OnBlackScreenSettingsChanged;

            try
            {
                Core.Initialize();
                _libVLC = new LibVLC();
                _vlcMediaPlayer = new LibVLCSharp.Shared.MediaPlayer(_libVLC);
                VlcVideoView.MediaPlayer = _vlcMediaPlayer;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to initialize LibVLC: {ex.Message}");
            }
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

        public void ShowText(string? text, string? colorHex = null, double fontSize = 40, string? referenceText = null, string? referenceColorHex = null, double referenceFontSize = 40)
        {
            EnsureNotBlackout();

            if (string.IsNullOrEmpty(text) && string.IsNullOrEmpty(referenceText))
            {
                TextLayer.Visibility = Visibility.Collapsed;
                return;
            }

            MainTextBlock.Inlines.Clear();
            MainTextBlock.Text = string.Empty;
            MainTextBlock.FontSize = fontSize;

            SolidColorBrush mainBrush;
            try
            {
                mainBrush = !string.IsNullOrEmpty(colorHex) ? new SolidColorBrush((Color)ColorConverter.ConvertFromString(colorHex)) : Brushes.White;
            }
            catch
            {
                mainBrush = Brushes.White;
            }

            if (string.IsNullOrEmpty(referenceText))
            {
                MainTextBlock.Foreground = mainBrush;
                MainTextBlock.Text = text ?? string.Empty;
            }
            else
            {
                MainTextBlock.Foreground = mainBrush;
                if (!string.IsNullOrEmpty(text))
                    MainTextBlock.Inlines.Add(new System.Windows.Documents.Run(text));

                SolidColorBrush refBrush;
                try
                {
                    refBrush = !string.IsNullOrEmpty(referenceColorHex) ? new SolidColorBrush((Color)ColorConverter.ConvertFromString(referenceColorHex)) : Brushes.White;
                }
                catch
                {
                    refBrush = Brushes.White;
                }
                MainTextBlock.Inlines.Add(new System.Windows.Documents.Run("\n\n" + referenceText) { Foreground = refBrush, FontSize = referenceFontSize });
            }

            // Do not stop video or hide video view here to allow text overlay
            BackgroundLayer.Visibility = Visibility.Visible;
            TextLayer.Visibility       = Visibility.Visible;
        }

        public void SetTextAlignment(VerticalAlignment alignment)
        {
            TextBox.VerticalAlignment = alignment;
        }

        /// <summary>When true the output video restarts automatically on end.</summary>
        public bool LoopEnabled { get; set; }

        /// <summary>Plays a video file on the output screen.</summary>
        public void PlayVideo(string filePath)
        {
            EnsureNotBlackout();
            
            if (filePath.StartsWith("dshow://", StringComparison.OrdinalIgnoreCase))
            {
                VideoView.Visibility = Visibility.Collapsed;
                if (_libVLC != null && _vlcMediaPlayer != null)
                {
                    VlcVideoView.Visibility = Visibility.Visible;
                    var media = new Media(_libVLC, filePath, FromType.FromLocation);
                    
                    // For DirectShow, ensure we specify the video device if possible
                    if (filePath.Equals("dshow://", StringComparison.OrdinalIgnoreCase))
                    {
                        media.AddOption(":dshow-vdev=Blackmagic Design");
                    }
                    // Optimize feed to reduce lag
                    media.AddOption(":network-caching=0");
                    media.AddOption(":live-caching=0");
                    media.AddOption(":file-caching=0");
                    media.AddOption(":clock-jitter=0");
                    media.AddOption(":clock-synchro=0");

                    _vlcMediaPlayer.Play(media);
                }
            }
            else
            {
                VlcVideoView.Visibility = Visibility.Collapsed;
                VideoView.Visibility  = Visibility.Visible;
                VideoView.Source = new Uri(filePath, UriKind.Absolute);
                VideoView.MediaEnded -= VideoView_MediaEnded; // avoid duplicate subscription
                VideoView.MediaEnded += VideoView_MediaEnded;
                VideoView.Play();
            }
        }

        private void VideoView_MediaEnded(object sender, RoutedEventArgs e)
        {
            if (LoopEnabled)
            {
                VideoView.Position = TimeSpan.Zero;
                VideoView.Play();
            }
        }

        public void PauseVideo() 
        { 
            VideoView.Pause(); 
            _vlcMediaPlayer?.Pause();
        }
        public void ResumeVideo() 
        { 
            VideoView.Play(); 
            if (_vlcMediaPlayer?.State == VLCState.Paused) _vlcMediaPlayer?.Play();
        }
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
                
                if (_vlcMediaPlayer != null && _vlcMediaPlayer.IsPlaying)
                {
                    _vlcMediaPlayer.Stop();
                }
                VlcVideoView.Visibility = Visibility.Collapsed;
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
