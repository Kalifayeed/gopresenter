using System.Windows;
using System.Windows.Controls;

namespace GoPresenter.Views
{
    public partial class PreviewBarView : UserControl
    {
        public event RoutedEventHandler? ClearPrimaryClicked;
        public event RoutedEventHandler? LivePrimaryClicked;
        public event RoutedEventHandler? ClearSecondaryClicked;
        public event RoutedEventHandler? LiveSecondaryClicked;

        public PreviewBarView()
        {
            InitializeComponent();
        }

        private void BtnClearPrimary_Click(object sender, RoutedEventArgs e)
        {
            ClearPrimaryClicked?.Invoke(sender, e);
        }

        private void BtnLivePrimary_Click(object sender, RoutedEventArgs e)
        {
            LivePrimaryClicked?.Invoke(sender, e);
        }

        private void BtnClearSecondary_Click(object sender, RoutedEventArgs e)
        {
            ClearSecondaryClicked?.Invoke(sender, e);
        }

        private void BtnLiveSecondary_Click(object sender, RoutedEventArgs e)
        {
            LiveSecondaryClicked?.Invoke(sender, e);
        }
    }
}
