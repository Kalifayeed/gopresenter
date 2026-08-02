using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GoPresenter.Models;
using GoPresenter.Repositories;
using WpfScreenHelper;

namespace GoPresenter.Views
{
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

            var primaryModels = new List<ScreenModel>();
            var secondaryModels = new List<ScreenModel>();

            for (int i = 0; i < screens.Count; i++)
            {
                var s = screens[i];
                var primaryTag = s.Primary ? " (Primary Display)" : "";

                var model = new ScreenModel
                {
                    DeviceName = s.DeviceName,
                    DisplayName = $"Screen {i + 1}{primaryTag}",
                    IsPrimary = s.Primary,
                    Width = s.WpfBounds.Width,
                    Height = s.WpfBounds.Height
                };

                primaryModels.Add(model);
                secondaryModels.Add(new ScreenModel
                {
                    DeviceName = s.DeviceName,
                    DisplayName = $"Screen {i + 1}{primaryTag}",
                    IsPrimary = s.Primary,
                    Width = s.WpfBounds.Width,
                    Height = s.WpfBounds.Height
                });
            }

            primaryModels.Insert(0, new ScreenModel
            {
                DeviceName = "",
                DisplayName = "Auto (Default Primary Screen)"
            });

            secondaryModels.Insert(0, new ScreenModel
            {
                DeviceName = "",
                DisplayName = "Auto (Default Secondary Screen)"
            });

            secondaryModels.Add(new ScreenModel
            {
                DeviceName = "NONE",
                DisplayName = "Disabled (No Live Output)"
            });

            CbControlMonitor.ItemsSource = primaryModels;
            CbOutputMonitor.ItemsSource = secondaryModels;

            var configuredControl = SettingsRepository.GetValue("ControlMonitorName") ?? "";
            var configuredOutput = SettingsRepository.GetValue("OutputMonitorName") ?? "";

            var selectedPrimary = primaryModels.FirstOrDefault(m => !string.IsNullOrEmpty(configuredControl) && m.DeviceName == configuredControl)
                                  ?? primaryModels.FirstOrDefault(m => m.IsPrimary)
                                  ?? primaryModels.FirstOrDefault(m => m.DeviceName != "")
                                  ?? primaryModels[0];

            var selectedSecondary = secondaryModels.FirstOrDefault(m => !string.IsNullOrEmpty(configuredOutput) && m.DeviceName == configuredOutput)
                                    ?? secondaryModels.FirstOrDefault(m => !m.IsPrimary && m.DeviceName != "" && m.DeviceName != "NONE")
                                    ?? secondaryModels.FirstOrDefault(m => m.DeviceName == "")
                                    ?? secondaryModels[0];

            CbControlMonitor.SelectedItem = selectedPrimary;
            CbOutputMonitor.SelectedItem = selectedSecondary;

            if (screens.Count == 0)
            {
                TbScreenStatusInfo.Text = "⚠️ No active monitors detected.";
            }
            else if (screens.Count == 1)
            {
                TbScreenStatusInfo.Text = "💡 1 display detected. You can select Screen 1 for both primary and secondary, or connect a second screen/projector.";
            }
            else
            {
                TbScreenStatusInfo.Text = $"✓ {screens.Count} displays detected and ready for presentation.";
            }

            BorderSettingsSaved.Visibility = Visibility.Collapsed;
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

            BorderSettingsSaved.Visibility = Visibility.Visible;

            // Trigger main window repositioning if available
            if (Application.Current.MainWindow is MainWindow mw)
            {
                mw.Dispatcher.Invoke(() =>
                {
                    // Reload monitors in main window popup and update output
                    mw.ApplySavedMonitorConfiguration();
                });
            }

            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            timer.Tick += (s, args) =>
            {
                timer.Stop();
                BorderSettingsSaved.Visibility = Visibility.Collapsed;
            };
            timer.Start();
        }
    }
}
