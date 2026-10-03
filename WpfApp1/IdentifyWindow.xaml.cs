using System;
using System.Windows;
using System.Windows.Threading;

namespace GoPresenter
{
    public partial class IdentifyWindow : Window
    {
        private readonly DispatcherTimer _closeTimer;

        public IdentifyWindow(string screenName, string details = "", string role = "")
        {
            InitializeComponent();
            TxtScreenName.Text = screenName;
            TxtScreenDetails.Text = details;
            TxtScreenRole.Text = role;
            TxtScreenDetails.Visibility = string.IsNullOrEmpty(details) ? Visibility.Collapsed : Visibility.Visible;
            TxtScreenRole.Visibility = string.IsNullOrEmpty(role) ? Visibility.Collapsed : Visibility.Visible;

            // Auto-close after 4 seconds
            _closeTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(4)
            };
            _closeTimer.Tick += (s, e) =>
            {
                _closeTimer.Stop();
                Close();
            };
            _closeTimer.Start();
        }

        protected override void OnClosed(EventArgs e)
        {
            _closeTimer?.Stop();
            base.OnClosed(e);
        }
    }
}
