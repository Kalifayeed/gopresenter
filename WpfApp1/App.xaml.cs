using System.Linq;
using System.Windows;
using GoPresenter.Data;
using GoPresenter.Helpers;
using GoPresenter.Views;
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

        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            AppIdentity.Initialize();

            // Default ShutdownMode is OnLastWindowClose, which fires the instant the open-window count
            // hits zero — including the brief gap between OrganizationSetupWindow closing (on a
            // successful create/join, not just Skip) and MainWindow being created a few lines later.
            // That race silently shut the whole app down right after a successful first-run login,
            // before the dashboard ever appeared — the user had to relaunch to see it, because the
            // *second* launch skips the setup dialog entirely (already configured) and never hits the
            // zero-window gap. Shutdown is now always explicit; see MainWindow's Closed handler for the
            // one place that must (and does) still call it on a normal quit.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;


            if (e.Args.Any(argument => argument.StartsWith("--test-", StringComparison.OrdinalIgnoreCase) ||
                argument.Equals("--migrate-remote-schema", StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show("Maintenance tests are disabled in the desktop application. Use the isolated test project.",
                    "GoPresenter", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }


            // A second copy would fail on the locked databases and fight over the output screens;
            // hand over to the copy that is already running instead.
            if (!SingleInstance.TryClaim(() => Dispatcher.BeginInvoke(BringMainWindowToFront)))
            {
                SingleInstance.ActivateExisting();
                Shutdown();
                return;
            }

            DispatcherUnhandledException += (sender, args) =>
            {
                WriteCrashLog(args.Exception);
                try
                {
                    MessageBox.Show(
                        "An operation failed. Check the audience output before continuing. Details are available in Service Health diagnostics.",
                        "GoPresenter Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                catch { }
                // Keep the app alive during a live service instead of terminating.
                args.Handled = true;
            };

            AppDomain.CurrentDomain.UnhandledException += (sender, args) =>
            {
                if (args.ExceptionObject is Exception ex)
                    WriteCrashLog(ex);
            };

            TaskScheduler.UnobservedTaskException += (sender, args) =>
            {
                WriteCrashLog(args.Exception);
                args.SetObserved();
            };

            var processStarted = System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime();
            void RecordStartup(string stage) => AppLog.Write("startup",
                $"{stage}: {(DateTime.UtcNow - processStarted).TotalMilliseconds:F0} ms since process start.");
            var startupWindow = new StartupWindow();
            startupWindow.ContentRendered += (_, _) => RecordStartup("Loading window visible");
            startupWindow.Show();
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);

            // Initialize databases on startup
            try
            {
                await Task.Run(() =>
                {
                    LibraryBackup.ApplyPendingRestore(AppPaths.DataDirectory);
                    LibraryBackup.CreateIfDue(AppPaths.DataDirectory);
                });
                RecordStartup("Recovery and backup checked");
                DatabaseService.Initialize();
                RecordStartup("Library opened");
                AppLog.Write("startup", "Library initialized.");
            }
            catch (Exception exception)
            {
                AppLog.Write("startup", "Library initialization failed.", exception);
                MessageBox.Show("GoPresenter could not safely open the library. No live output has started.\n\n" +
                    exception.Message + "\n\nLibrary and recovery files: " + AppPaths.DataDirectory,
                    "Library recovery", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown();
                return;
            }

            // Installs that were already syncing songs before organizations/branches existed are folded
            // into the default organization automatically; everyone else is asked to set one up.
            TenantService.AdoptDefaultOrganizationIfUpgrading();
            if (!TenantService.IsConfigured && RemoteConnection.Resolve() != null)
            {
                var setup = new OrganizationSetupWindow(null, required: true);
                startupWindow.Hide();
                setup.ShowDialog();

                // Belonging to an organization or branch is mandatory to reach the dashboard — if the
                // user skipped or closed the dialog without completing setup, there is nothing left to
                // show them.
                if (!TenantService.IsConfigured)
                {
                    Shutdown();
                    return;
                }
                startupWindow.Show();
            }

            // Push local song changes and pull songs added at other branches (quietly skipped when offline
            // or when no organization has been set up yet).

            _outputWindow = new OutputWindow();
            _confidenceWindow = new ConfidenceWindow();
            
            var screens = Screen.AllScreens.ToList();
            
            // Launch the operator (control) window
            if (int.TryParse(Repositories.SettingsRepository.GetValue("OperatorScale"), out int operatorScale))
                ConsoleAppearance.SetScale(operatorScale);
            _mainWindow = new MainWindow(_outputWindow, _confidenceWindow);
            RecordStartup("Main window constructed");
            MainWindow = _mainWindow;
            EventHandler? rendered = null;
            rendered = (_, _) =>
            {
                _mainWindow.ContentRendered -= rendered;
                RecordStartup("Main window visible");
                startupWindow.Close();
                SongSyncService.Start();
            };
            _mainWindow.ContentRendered += rendered;
            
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

        // The install directory (Program Files) is not writable, so logs go to AppData.
        private static readonly string CrashLogPath = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GoPresenter", "crash.log");

        private static void WriteCrashLog(Exception ex)
        {
            AppLog.Write("error", "Unhandled application error.", ex);
            try
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(CrashLogPath)!);
                if (System.IO.File.Exists(CrashLogPath) && new System.IO.FileInfo(CrashLogPath).Length > 1024 * 1024)
                    System.IO.File.Move(CrashLogPath, CrashLogPath + ".previous", true);
                System.IO.File.AppendAllText(CrashLogPath, $"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} ====\n{AppLog.Redact(ex.ToString())}\n\n");
            }
            catch { }
        }


        /// <summary>Shows the operator window on top of everything, restoring it if minimised.</summary>
        private void BringMainWindowToFront()
        {
            if (_mainWindow == null) return;   // still starting up — it will appear by itself
            if (!_mainWindow.IsVisible) _mainWindow.Show();
            SingleInstance.BringToFront(_mainWindow);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            VideoAudioRouting.RestoreProcessPolicies();
            SongSyncService.Stop();
            DatabaseService.Shutdown();
            SingleInstance.Release();
            base.OnExit(e);
        }
    }
}
