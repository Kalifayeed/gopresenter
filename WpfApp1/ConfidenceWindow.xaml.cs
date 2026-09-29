using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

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

        public ConfidenceWindow()
        {
            InitializeComponent();
            ClockText.Text = DateTime.Now.ToString("HH:mm:ss");
            _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _clockTimer.Tick += (s, e) => ClockText.Text = DateTime.Now.ToString("HH:mm:ss");
            _clockTimer.Start();
            Closed += (_, _) => _clockTimer.Stop();
        }

        public bool IsEmergencyActive => EmergencyOverlay.Visibility == Visibility.Visible;

        public void ShowText(string? text, string? referenceText = null)
        {
            MainTextBlock.Inlines.Clear();
            if (string.IsNullOrEmpty(referenceText))
            {
                MainTextBlock.Text = text ?? string.Empty;
            }
            else
            {
                MainTextBlock.Text = string.IsNullOrEmpty(text)
                    ? referenceText
                    : $"{text}\n\n{referenceText}";
            }
        }

        /// <summary>Removes the live text (background/video are handled separately).</summary>
        public void Clear()
        {
            MainTextBlock.Inlines.Clear();
            MainTextBlock.Text = string.Empty;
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

        public void PlayVideo(string filePath)
        {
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
