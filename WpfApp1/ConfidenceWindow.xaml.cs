using System;
using System.Windows;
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
    }
}
