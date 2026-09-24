using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace GoPresenter
{
    public partial class ConfidenceWindow : Window
    {
        private DispatcherTimer _clockTimer;

        public ConfidenceWindow()
        {
            InitializeComponent();
            _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _clockTimer.Tick += (s, e) => ClockText.Text = DateTime.Now.ToString("HH:mm:ss");
            _clockTimer.Start();
        }

        public void ShowText(string? text, string? referenceText = null)
        {
            if (string.IsNullOrEmpty(referenceText))
            {
                MainTextBlock.Text = text ?? string.Empty;
            }
            else
            {
                MainTextBlock.Text = $"{text}\n\n[{referenceText}]";
            }
        }

        public void Clear()
        {
            MainTextBlock.Text = string.Empty;
        }

        public void ShowEmergency(string message)
        {
            EmergencyText.Text = message;
            EmergencyOverlay.Visibility = Visibility.Visible;
        }

        public void HideEmergency()
        {
            EmergencyOverlay.Visibility = Visibility.Collapsed;
        }

        public void SetBackground(ImageSource? source, Stretch stretch = Stretch.UniformToFill)
        {
            StopVideo();
            if (source == null)
            {
                BackgroundImage.Source = null;
                BackgroundImage.Visibility = Visibility.Collapsed;
                BackgroundLayer.Visibility = Visibility.Collapsed;
            }
            else
            {
                BackgroundImage.Source = source;
                BackgroundImage.Stretch = stretch;
                BackgroundImage.Visibility = Visibility.Visible;
                BackgroundLayer.Visibility = Visibility.Visible;
            }
        }

        public void PlayVideo(string filePath)
        {
            SetBackground(null);
            try
            {
                VideoView.Source = new Uri(filePath, UriKind.Absolute);
                VideoView.Visibility = Visibility.Visible;
                VideoView.Play();
            }
            catch { }
        }

        public void StopVideo()
        {
            VideoView.Stop();
            VideoView.Visibility = Visibility.Collapsed;
            VideoView.Source = null;
        }
    }
}
