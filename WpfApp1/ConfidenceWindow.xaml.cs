using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using GoPresenter.Helpers;

namespace GoPresenter
{
    /// <summary>
    /// Stage / confidence display. Mirrors what is live on the audience output,
    /// shows what is queued next, and carries operator alerts (emergency banner,
    /// blackout / cleared status).
    /// </summary>
    public partial class ConfidenceWindow : Window
    {
        private readonly DispatcherTimer _clockTimer;

        private const double StageFontSize = 60;
        private static readonly Brush ReferenceBrush = new SolidColorBrush(Color.FromRgb(0xA0, 0xAE, 0xC0));
        private string? _text;
        private string? _reference;

        private bool _allowClose;
        private double _startSeconds;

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

        public ConfidenceWindow()
        {
            InitializeComponent();
            VideoView.MediaOpened += (_, _) =>
            {
                if (_startSeconds > 0) VideoView.Position = TimeSpan.FromSeconds(_startSeconds);
            };
            ClockText.Text = DateTime.Now.ToString("HH:mm:ss");
            _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _clockTimer.Tick += (s, e) => ClockText.Text = DateTime.Now.ToString("HH:mm:ss");
            _clockTimer.Start();
            Closed += (_, _) => _clockTimer.Stop();
            TextHost.SizeChanged += (_, _) => LayoutText();
        }

        public bool IsEmergencyActive => EmergencyOverlay.Visibility == Visibility.Visible;

        public void ShowText(string? text, string? referenceText = null)
        {
            _text = text;
            _reference = referenceText;
            LayoutText();
        }

        /// <summary>Removes the live text (background/video are handled separately).</summary>
        public void Clear()
        {
            _text = _reference = null;
            MainTextBlock.Inlines.Clear();
            MainTextBlock.Text = string.Empty;
        }

        /// <summary>
        /// Fits the live text to the free area (it changes when the NEXT strip or an alert appears).
        /// Text may grow up to 1.5× so short lines stay readable from the stage.
        /// </summary>
        private void LayoutText()
        {
            if (string.IsNullOrEmpty(_text) && string.IsNullOrEmpty(_reference)) return;
            SlideTextLayout.Apply(MainTextBlock, _text, StageFontSize, _reference, StageFontSize * 0.6, ReferenceBrush,
                                  new Size(TextHost.ActualWidth, TextHost.ActualHeight), maxScale: 1.5);
        }

        /// <summary>Shows what the operator has queued next. Pass null/empty to hide the strip.</summary>
        public void ShowNext(string? text)
        {
            var single = string.IsNullOrWhiteSpace(text)
                ? null
                : text.Replace("\r", "").Replace("\n", " ").Trim();

            NextTextBlock.Text = single ?? string.Empty;
            NextPanel.Visibility = single == null ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>Shows a status badge (e.g. "BLACKOUT") in the header. Null hides it.</summary>
        public void SetStatus(string? status)
        {
            StatusText.Text = status ?? string.Empty;
            StatusBadge.Visibility = string.IsNullOrEmpty(status) ? Visibility.Collapsed : Visibility.Visible;
        }

        public void ShowEmergency(string message)
        {
            EmergencyText.Text = message;
            EmergencyOverlay.Visibility = Visibility.Visible;

            // Pulse a few times to draw attention, then settle fully opaque.
            var pulse = new DoubleAnimation(1.0, 0.35, TimeSpan.FromMilliseconds(450))
            {
                AutoReverse = true,
                RepeatBehavior = new RepeatBehavior(4),
                FillBehavior = FillBehavior.Stop
            };
            EmergencyOverlay.BeginAnimation(OpacityProperty, pulse);
        }

        public void HideEmergency()
        {
            EmergencyOverlay.BeginAnimation(OpacityProperty, null);
            EmergencyOverlay.Opacity = 1.0;
            EmergencyText.Text = string.Empty;
            EmergencyOverlay.Visibility = Visibility.Collapsed;
        }

        public void SetBackground(ImageSource? source, Stretch stretch = Stretch.UniformToFill)
        {
            StopVideo();
            if (source == null)
            {
                BackgroundImage.Source = null;
                BackgroundImage.Visibility = Visibility.Collapsed;
            }
            else
            {
                BackgroundImage.Source = source;
                BackgroundImage.Stretch = stretch;
                BackgroundImage.Visibility = Visibility.Visible;
            }
        }

        public void PlayVideo(string filePath, double startSeconds = 0)
        {
            _startSeconds = Math.Max(0, startSeconds);
            SetBackground(null);
            // Live capture feeds (dshow://) are rendered by VLC on the output only.
            if (filePath.StartsWith("dshow://", StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                VideoView.Source = new Uri(filePath, UriKind.Absolute);
                VideoView.Visibility = Visibility.Visible;
                VideoView.Play();
            }
            catch { }
        }

        public void PauseVideo()  { try { VideoView.Pause(); } catch { } }
        public void ResumeVideo() { try { VideoView.Play(); } catch { } }
        public void SetVideoPosition(TimeSpan position)
        {
            try { VideoView.Position = position < TimeSpan.Zero ? TimeSpan.Zero : position; } catch { }
        }

        public void StopVideo()
        {
            try
            {
                VideoView.Stop();
                VideoView.Close();
            }
            catch { }
            VideoView.Visibility = Visibility.Collapsed;
            VideoView.Source = null;
        }
    }
}
