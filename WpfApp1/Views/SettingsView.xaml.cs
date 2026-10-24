using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GoPresenter.Data;
using GoPresenter.Helpers;
using GoPresenter.Models;
using GoPresenter.Repositories;
using Microsoft.Win32;
using WpfScreenHelper;

namespace GoPresenter.Views
{
    public partial class SettingsView : UserControl
    {
        private string? _pendingImagePath;
        private bool _isInitializing = true;

        public SettingsView()
        {
            InitializeComponent();
            _isInitializing = true;
            LoadDisplays();
            LoadBlackScreenSettings();
            LoadOrganizationSettings();
            _isInitializing = false;
        }

        // ── Organization & Branches ──────────────────────────────────────────

        private void LoadOrganizationSettings()
        {
            if (TenantService.IsConfigured)
            {
                PanelOrgConfigured.Visibility = Visibility.Visible;
                PanelOrgNotConfigured.Visibility = Visibility.Collapsed;

                TbOrgName.Text = TenantService.OrganizationName;
                TbBranchName.Text = string.IsNullOrEmpty(TenantService.BranchName)
                    ? "(registering…)"
                    : TenantService.BranchName;
                TbJoinCodeValue.Text = TenantService.JoinCode;
            }
            else
            {
                PanelOrgConfigured.Visibility = Visibility.Collapsed;
                PanelOrgNotConfigured.Visibility = Visibility.Visible;
            }

            if (Application.Current.MainWindow is MainWindow mw) mw.RefreshBranchIndicator();
        }

        private void BtnCopyJoinCode_Click(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(TbJoinCodeValue.Text); } catch { /* clipboard can be locked by another app; not critical */ }
        }

        private void BtnSetUpOrg_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OrganizationSetupWindow(Window.GetWindow(this));
            dlg.ShowDialog();
            LoadOrganizationSettings();
        }

        private void BtnChangeOrg_Click(object sender, RoutedEventArgs e)
        {
            var answer = MessageBox.Show(
                $"Leave \"{TenantService.OrganizationName}\" and set up a different organization?\n\n" +
                "Songs already shared here stay on this computer and will be re-shared under whichever organization you set up next.",
                "Switch Organization", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;

            TenantService.LeaveOrganization();

            var dlg = new OrganizationSetupWindow(Window.GetWindow(this));
            dlg.ShowDialog();
            LoadOrganizationSettings();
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

        // ── Black Screen / Logo Configuration ────────────────────────────────

        private void LoadBlackScreenSettings()
        {
            var mode = BlackScreenService.GetMode();
            _pendingImagePath = BlackScreenService.GetImagePath();
            var stretch = BlackScreenService.GetStretch();

            if (mode == BlackScreenService.ModeImage && !string.IsNullOrEmpty(_pendingImagePath))
            {
                RbCustomImage.IsChecked = true;
            }
            else
            {
                RbSolidBlack.IsChecked = true;
            }

            // Select stretch item
            SelectStretchInCombo(stretch);

            UpdateBlackScreenPreview();
            BorderBlackScreenSaved.Visibility = Visibility.Collapsed;
        }

        private void SelectStretchInCombo(Stretch stretch)
        {
            string targetTag = stretch.ToString();
            foreach (ComboBoxItem item in CbBlackScreenStretch.Items)
            {
                if (item.Tag?.ToString() == targetTag)
                {
                    CbBlackScreenStretch.SelectedItem = item;
                    break;
                }
            }
            if (CbBlackScreenStretch.SelectedItem == null && CbBlackScreenStretch.Items.Count > 0)
            {
                CbBlackScreenStretch.SelectedIndex = 0;
            }
        }

        private Stretch GetSelectedStretch()
        {
            if (CbBlackScreenStretch.SelectedItem is ComboBoxItem item && item.Tag != null)
            {
                if (Enum.TryParse<Stretch>(item.Tag.ToString(), true, out var stretch))
                {
                    return stretch;
                }
            }
            return Stretch.UniformToFill;
        }

        private void UpdateBlackScreenPreview()
        {
            var stretch = GetSelectedStretch();
            ImgBlackScreenPreview.Stretch = stretch;

            if (!string.IsNullOrWhiteSpace(_pendingImagePath) && File.Exists(_pendingImagePath))
            {
                var bmp = BlackScreenService.LoadImageFromFile(_pendingImagePath);
                if (bmp != null)
                {
                    ImgBlackScreenPreview.Source = bmp;
                    ImgBlackScreenPreview.Visibility = Visibility.Visible;
                    PanelEmptyImagePrompt.Visibility = Visibility.Collapsed;
                    TbBlackScreenImagePath.Text = $"Selected file: {_pendingImagePath}";
                    BtnClearBlackScreenImage.IsEnabled = true;
                    return;
                }
            }

            ImgBlackScreenPreview.Source = null;
            ImgBlackScreenPreview.Visibility = Visibility.Collapsed;
            PanelEmptyImagePrompt.Visibility = Visibility.Visible;
            TbBlackScreenImagePath.Text = "No image selected (solid black mode active)";
            BtnClearBlackScreenImage.IsEnabled = false;
        }

        private void RbBlackScreenMode_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
        }

        private void CbBlackScreenStretch_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;
            ImgBlackScreenPreview.Stretch = GetSelectedStretch();
        }

        private void BtnUploadBlackScreenImage_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select Black Screen / Logo Image",
                Filter = "Image Files (*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.gif|All Files (*.*)|*.*"
            };

            if (dlg.ShowDialog() == true)
            {
                try
                {
                    string savedPath = BlackScreenService.SaveUploadedImage(dlg.FileName);
                    _pendingImagePath = savedPath;
                    RbCustomImage.IsChecked = true;
                    UpdateBlackScreenPreview();

                    // Save immediately for seamless user experience
                    SaveCurrentBlackScreenConfig();
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Failed to upload image: {ex.Message}", "Image Upload Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void BtnClearBlackScreenImage_Click(object sender, RoutedEventArgs e)
        {
            _pendingImagePath = string.Empty;
            RbSolidBlack.IsChecked = true;
            UpdateBlackScreenPreview();
            SaveCurrentBlackScreenConfig();
        }

        private void BtnSaveBlackScreen_Click(object sender, RoutedEventArgs e)
        {
            SaveCurrentBlackScreenConfig();
        }

        private void SaveCurrentBlackScreenConfig()
        {
            string mode = (RbCustomImage.IsChecked == true && !string.IsNullOrEmpty(_pendingImagePath))
                ? BlackScreenService.ModeImage
                : BlackScreenService.ModeSolidColor;

            var stretch = GetSelectedStretch();
            BlackScreenService.SaveConfig(mode, _pendingImagePath, stretch);

            BorderBlackScreenSaved.Visibility = Visibility.Visible;

            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            timer.Tick += (s, args) =>
            {
                timer.Stop();
                BorderBlackScreenSaved.Visibility = Visibility.Collapsed;
            };
            timer.Start();
        }
    }
}
