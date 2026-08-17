using System.Windows;
using GoPresenter.Data;
using WpfScreenHelper;

namespace GoPresenter
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        private OutputWindow? _outputWindow;
        private MainWindow? _mainWindow;

        private ConfidenceWindow? _confidenceWindow;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            DispatcherUnhandledException += (sender, args) =>
            {
                try
                {
                    System.IO.File.WriteAllText("crash.log", args.Exception.ToString());
                    MessageBox.Show($"Unhandled Exception:\n\n{args.Exception.Message}\n\n{args.Exception.StackTrace}", "GoPresenter Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                catch { }
            };

            AppDomain.CurrentDomain.UnhandledException += (sender, args) =>
            {
                try
                {
                    if (args.ExceptionObject is Exception ex)
                    {
                        System.IO.File.WriteAllText("crash.log", ex.ToString());
                    }
                }
                catch { }
            };

            // Initialize databases on startup
            DatabaseService.Initialize();

            _outputWindow = new OutputWindow();
            _confidenceWindow = new ConfidenceWindow();
            
            var screens = Screen.AllScreens.ToList();
            
            // Launch the operator (control) window
            _mainWindow = new MainWindow(_outputWindow, _confidenceWindow);
            MainWindow = _mainWindow;
            
            var configuredControlMonitor = GoPresenter.Repositories.SettingsRepository.GetValue("ControlMonitorName");
            var controlScreen = (!string.IsNullOrEmpty(configuredControlMonitor) ? screens.FirstOrDefault(s => s.DeviceName == configuredControlMonitor) : null)
                                ?? screens.FirstOrDefault(s => s.Primary)
                                ?? screens.FirstOrDefault();
            
            if (controlScreen != null)
            {
                _mainWindow.WindowStartupLocation = WindowStartupLocation.Manual;
                _mainWindow.Left = controlScreen.WpfBounds.Left + (controlScreen.WpfBounds.Width - _mainWindow.Width) / 2;
                _mainWindow.Top = controlScreen.WpfBounds.Top + (controlScreen.WpfBounds.Height - _mainWindow.Height) / 2;
            }

            _mainWindow.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            DatabaseService.Shutdown();
            base.OnExit(e);
        }
    }
}
