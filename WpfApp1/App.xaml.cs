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

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // Initialize databases on startup
            DatabaseService.Initialize();

            // Launch the borderless output window on the selected screen,
            // otherwise fallback to secondary screen (if available), or primary.
            _outputWindow = new OutputWindow();
            var screens = Screen.AllScreens.ToList();
            
            // Try to get configured output monitor name
            var configuredMonitorName = GoPresenter.Repositories.SettingsRepository.GetValue("OutputMonitorName");
            var selectedScreen = screens.FirstOrDefault(s => s.DeviceName == configuredMonitorName);

            // Fallback logic
            if (selectedScreen == null)
            {
                selectedScreen = screens.Count > 1 ? screens[1] : screens[0];
            }

            _outputWindow.Left   = selectedScreen.WpfBounds.Left;
            _outputWindow.Top    = selectedScreen.WpfBounds.Top;
            _outputWindow.Width  = selectedScreen.WpfBounds.Width;
            _outputWindow.Height = selectedScreen.WpfBounds.Height;
            
            _outputWindow.Show();

            // Launch the operator (control) window
            _mainWindow = new MainWindow(_outputWindow);
            
            var configuredControlMonitor = GoPresenter.Repositories.SettingsRepository.GetValue("ControlMonitorName");
            var controlScreen = screens.FirstOrDefault(s => s.DeviceName == configuredControlMonitor);
            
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
