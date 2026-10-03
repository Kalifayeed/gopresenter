using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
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

        // Ticker state
        private DoubleAnimation? _tickerAnim;
        private bool _scrollModeActive;

        // Current slide, kept so it can be laid out again when the window is resized or moved to another screen
        private string? _slideText;
        private string? _slideReference;
        private double  _slideFontSize = 40;
        private double  _slideReferenceFontSize = 40;
        private Brush?  _slideReferenceBrush;
        private bool    _isOverlay;

        private bool _allowClose;

        /// <summary>
        /// Closes the window for good (application exit). Any other close request — Alt+F4 or a stray
        /// system close — is refused, because a closed window can never be shown again mid-service.
        /// </summary>
        public void CloseForShutdown()
        {
            _allowClose = true;
            Close();
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (!_allowClose) e.Cancel = true;
            base.OnClosing(e);
        }

        public OutputWindow()
        {
            InitializeComponent();
            BlackScreenService.SettingsChanged += OnBlackScreenSettingsChanged;
            Closed += (_, _) => BlackScreenService.SettingsChanged -= OnBlackScreenSettingsChanged;

            // Default text position to Bottom
            TextBox.VerticalAlignment = VerticalAlignment.Bottom;
            SizeChanged += (_, _) => LayoutSlideText();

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

            SolidColorBrush mainBrush;
            try
            {
                mainBrush = !string.IsNullOrEmpty(colorHex) ? new SolidColorBrush((Color)ColorConverter.ConvertFromString(colorHex)) : Brushes.White;
            }
            catch
            {
                mainBrush = Brushes.White;
            }

            SolidColorBrush refBrush;
            try
            {
                refBrush = !string.IsNullOrEmpty(referenceColorHex) ? new SolidColorBrush((Color)ColorConverter.ConvertFromString(referenceColorHex)) : Brushes.White;
            }
            catch
            {
                refBrush = Brushes.White;
            }

            MainTextBlock.Foreground = mainBrush;
            _slideText              = text;
            _slideReference         = referenceText;
            _slideFontSize          = fontSize;
            _slideReferenceFontSize = referenceFontSize;
            _slideReferenceBrush    = refBrush;
            LayoutSlideText();

            // Do not stop video or hide video view here to allow text overlay
            BackgroundLayer.Visibility = Visibility.Visible;
            TextLayer.Visibility       = Visibility.Visible;
        }

        /// <summary>
        /// Fits the current slide into its safe box: the operator's font size when it fits, smaller only
        /// when needed (so even the largest font never spills off screen), with balanced line lengths.
        /// Full-screen text stays inside a title-safe margin (projectors often crop the edges); overlay text
        /// is limited to the upper/lower part of the screen.
        /// </summary>
        private void LayoutSlideText()
        {
            if (string.IsNullOrEmpty(_slideText) && string.IsNullOrEmpty(_slideReference)) return;

            double w = ActualWidth  > 0 ? ActualWidth  : 1920;
            double h = ActualHeight > 0 ? ActualHeight : 1080;

            if (!_isOverlay)
                TextBox.Padding = SlideTextLayout.SafeArea(new Size(w, h));

            var pad    = TextBox.Padding;
            var margin = TextBox.Margin;
            double areaHeight = _isOverlay ? h * 0.4 : h;
            var box = new Size(
                Math.Min(w, TextBox.MaxWidth) - pad.Left - pad.Right - margin.Left - margin.Right,
                areaHeight - pad.Top - pad.Bottom - margin.Top - margin.Bottom);

            SlideTextLayout.Apply(MainTextBlock, _slideText, _slideFontSize,
                                  _slideReference, _slideReferenceFontSize, _slideReferenceBrush, box);
        }

        public void SetTextAlignment(VerticalAlignment alignment)
        {
            TextBox.VerticalAlignment = alignment;
            if (TextBox.Background != Brushes.Transparent)
            {
                if (alignment == VerticalAlignment.Top)
                    TextBox.Margin = new Thickness(0, 60, 0, 0);
                else if (alignment == VerticalAlignment.Bottom)
                    TextBox.Margin = new Thickness(0, 0, 0, 60);
                else
                    TextBox.Margin = new Thickness(0);
            }
        }

        public void SetOverlayStyle(bool isOverlay)
        {
            _isOverlay = isOverlay;
            if (isOverlay)
            {
                TextBox.Background = new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)); // Translucent black
                TextBox.CornerRadius = new CornerRadius(12);
                TextBox.HorizontalAlignment = HorizontalAlignment.Center;
                if (TextBox.VerticalAlignment == VerticalAlignment.Top)
                    TextBox.Margin = new Thickness(0, 60, 0, 0);
                else if (TextBox.VerticalAlignment == VerticalAlignment.Bottom)
                    TextBox.Margin = new Thickness(0, 0, 0, 60);
                else
                    TextBox.Margin = new Thickness(0);
                TextBox.Padding = new Thickness(40, 20, 40, 20);
                TextBox.MaxWidth = ActualWidth > 0 ? ActualWidth * 0.8 : 1200; // Limit width
            }
            else
            {
                TextBox.Background = Brushes.Transparent;
                TextBox.CornerRadius = new CornerRadius(0);
                TextBox.HorizontalAlignment = HorizontalAlignment.Stretch;
                TextBox.Margin = new Thickness(0);
                TextBox.Padding = new Thickness(96, 64, 96, 64); // refined to a title-safe margin per screen in LayoutSlideText
                TextBox.MaxWidth = double.PositiveInfinity;
            }
        }

        // ── Ticker / scrolling text ───────────────────────────────────────────

        /// <summary>
        /// Starts a right-to-left scrolling ticker at the bottom of the screen.
        /// Loops continuously until <see cref="StopScrolling"/> is called.
        /// </summary>
        public void ShowScrollingText(string text, string? colorHex = null)
        {
            EnsureNotBlackout();

            if (string.IsNullOrWhiteSpace(text))
            {
                StopScrolling();
                return;
            }

            TickerTextBlock.Text = "   " + text + "   ";   // padding so text enters/exits cleanly

            SolidColorBrush brush;
            try { brush = !string.IsNullOrEmpty(colorHex) ? new SolidColorBrush((Color)ColorConverter.ConvertFromString(colorHex)) : Brushes.White; }
            catch { brush = Brushes.White; }
            TickerTextBlock.Foreground = brush;

            TickerLayer.Visibility = Visibility.Visible;

            // Force layout so we can measure the text width
            TickerTextBlock.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double textWidth = TickerTextBlock.DesiredSize.Width;
            double canvasWidth = ActualWidth > 0 ? ActualWidth : 1920;

            // Start from right edge, scroll to fully off the left edge
            double fromX = canvasWidth;
            double toX   = -textWidth;

            // Pixels per second — scale with length for readability (200–350 px/s)
            double speed  = Math.Clamp(textWidth / 12.0, 200, 350);
            double duration = Math.Abs(fromX - toX) / speed;

            // Kill previous animation cleanly
            TickerTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            TickerTranslate.X = fromX;

            _tickerAnim = new DoubleAnimation
            {
                From           = fromX,
                To             = toX,
                Duration       = TimeSpan.FromSeconds(duration),
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = null
            };

            TickerTranslate.BeginAnimation(TranslateTransform.XProperty, _tickerAnim);
        }

        /// <summary>Stops and hides the scrolling ticker.</summary>
        public void StopScrolling()
        {
            TickerTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            _tickerAnim = null;
            TickerLayer.Visibility = Visibility.Collapsed;
            // Note: _scrollModeActive mirrors the operator's "Scroll" checkbox and is
            // intentionally left untouched so the next overlay honours it.
        }

        /// <summary>
        /// Convenience toggle: when <paramref name="scroll"/> is true the next
        /// <see cref="ShowText"/> call will be redirected to <see cref="ShowScrollingText"/>.
        /// </summary>
        public bool ScrollModeActive
        {
            get => _scrollModeActive;
            set => _scrollModeActive = value;
        }

        /// <summary>
        /// Smart dispatcher: sends to scrolling ticker when scroll mode is on,
        /// otherwise shows static text at the current alignment position.
        /// </summary>
        public void ShowOverlayText(string text, string? colorHex = null)
        {
            if (_scrollModeActive)
                ShowScrollingText(text, colorHex);
            else
                ShowText(text, colorHex);
        }

        /// <summary>Clears both static overlay and ticker.</summary>
        public void ClearOverlay()
        {
            TextLayer.Visibility = Visibility.Collapsed;
            StopScrolling();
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
                    ReparentOverlays(true);
                    var media = new Media(_libVLC, filePath, FromType.FromLocation);
                    
                    // For DirectShow, ensure we specify the video device if possible
                    if (filePath.Equals("dshow://", StringComparison.OrdinalIgnoreCase))
                    {
                        media.AddOption(":dshow-vdev=Blackmagic Design");
                    }

                    // Aggressive low-latency options to eliminate feed lag
                    media.AddOption(":network-caching=0");
                    media.AddOption(":live-caching=0");
                    media.AddOption(":file-caching=0");
                    media.AddOption(":clock-jitter=0");
                    media.AddOption(":clock-synchro=0");
                    media.AddOption(":no-audio");               // suppress audio from capture card
                    media.AddOption(":drop-late-frames");        // drop frames instead of buffering late ones
                    media.AddOption(":skip-frames");             // skip non-reference frames under load
                    media.AddOption(":real-rtsp-time-offset=0"); // no offset in real-time mode
                    media.AddOption(":avcodec-hw=any");          // enable hardware decoding if available

                    _vlcMediaPlayer.Play(media);
                }
            }
            else
            {
                VlcVideoView.Visibility = Visibility.Collapsed;
                ReparentOverlays(false);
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

        /// <summary>
        /// Clears all content layers. The blackout overlay is deliberately left alone:
        /// blackout is toggled independently by the operator and must stay in sync with
        /// the Blackout button state.
        /// </summary>
        public void Clear()
        {
            StopVideo();
            StopScrolling();
            _slideText = _slideReference = null;
            MainTextBlock.Inlines.Clear();
            MainTextBlock.Text         = string.Empty;
            TextLayer.Visibility       = Visibility.Collapsed;
            BackgroundImage.Visibility = Visibility.Collapsed;
            BackgroundBrush.Color      = Colors.Black;
            VideoView.Visibility       = Visibility.Collapsed;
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
                ReparentOverlays(false);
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

        private void ReparentOverlays(bool toVlc)
        {
            if (OverlayContainer == null) return;
            
            if (toVlc)
            {
                if (OverlayContainer.Parent == RootGrid)
                {
                    RootGrid.Children.Remove(OverlayContainer);
                    VlcVideoView.Content = OverlayContainer;
                }
            }
            else
            {
                if (OverlayContainer.Parent == VlcVideoView)
                {
                    VlcVideoView.Content = null;
                    RootGrid.Children.Add(OverlayContainer);
                    System.Windows.Controls.Panel.SetZIndex(OverlayContainer, 999);
                }
            }
        }
    }
}
