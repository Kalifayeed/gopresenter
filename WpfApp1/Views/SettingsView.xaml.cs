using System.Linq;
using System.Windows;
using System.Windows.Controls;
using GoPresenter.Repositories;
using WpfScreenHelper;

namespace GoPresenter.Views
{
    public class ScreenModel
    {
        public string DeviceName { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
    }

    public partial class SettingsView : UserControl
    {
        public SettingsView()
        {
            InitializeComponent();
            LoadDisplays();
        }

        private void LoadDisplays()
        {
            var screens = Screen.AllScreens.ToList();
            var screenModels = screens.Select((s, index) => new ScreenModel
            {
                DeviceName = s.DeviceName,
                DisplayName = s.Primary ? $"Screen {index + 1} (Primary) - {s.Bounds.Width}x{s.Bounds.Height}" : $"Screen {index + 1} - {s.Bounds.Width}x{s.Bounds.Height}"
            }).ToList();

            screenModels.Insert(0, new ScreenModel { DeviceName = "", DisplayName = "Default" });

            CbControlMonitor.ItemsSource = screenModels;
            CbOutputMonitor.ItemsSource = screenModels;

            var configuredControl = SettingsRepository.GetValue("ControlMonitorName") ?? "";
            var configuredOutput = SettingsRepository.GetValue("OutputMonitorName") ?? "";

            CbControlMonitor.SelectedItem = screenModels.FirstOrDefault(m => m.DeviceName == configuredControl) ?? screenModels[0];
            CbOutputMonitor.SelectedItem = screenModels.FirstOrDefault(m => m.DeviceName == configuredOutput) ?? screenModels[0];

            if (screens.Count < 2)
            {
                CbOutputMonitor.IsEnabled = false;
            }
            else
            {
                CbOutputMonitor.IsEnabled = true;
            }
        }

        private void BtnSaveDisplays_Click(object sender, RoutedEventArgs e)
        {
            if (CbControlMonitor.SelectedItem is ScreenModel controlModel)
            {
                SettingsRepository.SetValue("ControlMonitorName", controlModel.DeviceName);
            }
            
            if (CbOutputMonitor.SelectedItem is ScreenModel outputModel)
            {
                SettingsRepository.SetValue("OutputMonitorName", outputModel.DeviceName);
            }

            TbRestartNotice.Visibility = Visibility.Visible;
            BtnRestartApp.Visibility = Visibility.Visible;
        }

        private void BtnRestartApp_Click(object sender, RoutedEventArgs e)
        {
            var currentExe = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
            if (currentExe != null)
            {
                System.Diagnostics.Process.Start(currentExe);
            }
            Application.Current.Shutdown();
        }
    }
}
