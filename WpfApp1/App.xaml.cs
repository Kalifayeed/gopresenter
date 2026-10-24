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

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // Headless one-off: apply the remote schema/backfill and exit, without touching the
            // single-instance mutex or opening any window. Used for maintenance, not normal launches.
            if (e.Args.Contains("--migrate-remote-schema", StringComparer.OrdinalIgnoreCase))
            {
                RunRemoteSchemaMigrationAndExit();
                return;
            }

            // Headless one-off: exercises the exact TenantService calls the "Join Existing Organization"
            // picker makes (find by code, list branches, log in as an existing one), without any UI.
            if (e.Args.Contains("--test-join-flow", StringComparer.OrdinalIgnoreCase))
            {
                RunJoinFlowTestAndExit();
                return;
            }

            // Headless one-off: exercises TenantService.LeaveOrganization() against the real local
            // database, then logs back in as the same organization/branch so this machine isn't left
            // logged out by the test.
            if (e.Args.Contains("--test-logout-flow", StringComparer.OrdinalIgnoreCase))
            {
                RunLogoutFlowTestAndExit();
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
                        $"Something went wrong, but GoPresenter will keep running so your service isn't interrupted.\n\n{args.Exception.Message}\n\nDetails were saved to:\n{CrashLogPath}",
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

            // Initialize databases on startup
            DatabaseService.Initialize();

            // Installs that were already syncing songs before organizations/branches existed are folded
            // into the default organization automatically; everyone else is asked to set one up.
            TenantService.AdoptDefaultOrganizationIfUpgrading();
            if (!TenantService.IsConfigured)
            {
                var setup = new OrganizationSetupWindow(null);
                setup.ShowDialog();
            }

            // Push local song changes and pull songs added at other branches (quietly skipped when offline
            // or when no organization has been set up yet).
            SongSyncService.Start();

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

        // The install directory (Program Files) is not writable, so logs go to AppData.
        private static readonly string CrashLogPath = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GoPresenter", "crash.log");

        private static void WriteCrashLog(Exception ex)
        {
            try
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(CrashLogPath)!);
                System.IO.File.AppendAllText(CrashLogPath, $"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} ====\n{ex}\n\n");
            }
            catch { }
        }

        private void RunRemoteSchemaMigrationAndExit()
        {
            try
            {
                DatabaseService.Initialize();
                var result = SongSyncService.MigrateRemoteSchemaOnceAsync().GetAwaiter().GetResult();
                Console.WriteLine(result);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Migration failed: {ex.Message}");
            }
            finally
            {
                DatabaseService.Shutdown();
                Shutdown();
            }
        }

        private void RunJoinFlowTestAndExit()
        {
            try
            {
                DatabaseService.Initialize();

                Console.WriteLine($"Before: configured={TenantService.IsConfigured}, org={TenantService.OrganizationName}, branch={TenantService.BranchName}");

                var (findResult, orgName, branches) = TenantService.FindOrganizationAsync("RATC-MAIN").GetAwaiter().GetResult();
                if (!findResult.Ok)
                {
                    Console.WriteLine($"Find organization failed: {findResult.Message}");
                    return;
                }
                Console.WriteLine($"Found organization \"{orgName}\" with {branches.Count} branch(es): {string.Join(", ", branches.Select(b => b.Name))}");

                var targetBranch = branches.FirstOrDefault(b => b.Name == "TGC Rongai");
                if (targetBranch.Id == Guid.Empty)
                {
                    Console.WriteLine("Branch \"TGC Rongai\" not found in the list — cannot simulate selecting it.");
                    return;
                }

                var joinResult = TenantService.JoinOrganizationAsync("RATC-MAIN", targetBranch.Id, "").GetAwaiter().GetResult();
                Console.WriteLine(joinResult.Ok ? $"Join succeeded: {joinResult.Message}" : $"Join failed: {joinResult.Message}");

                Console.WriteLine($"After: configured={TenantService.IsConfigured}, org={TenantService.OrganizationName}, branch={TenantService.BranchName}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Join flow test failed: {ex.Message}");
            }
            finally
            {
                DatabaseService.Shutdown();
                Shutdown();
            }
        }

        private void RunLogoutFlowTestAndExit()
        {
            try
            {
                DatabaseService.Initialize();

                Console.WriteLine($"Before: configured={TenantService.IsConfigured}, org={TenantService.OrganizationName}, branch={TenantService.BranchName}");

                using (var conn = DatabaseService.OpenConnection())
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT COUNT(*) FROM Songs WHERE Status = 'synced'";
                    Console.WriteLine($"Synced songs before logout: {cmd.ExecuteScalar()}");
                }

                TenantService.LeaveOrganization();
                Console.WriteLine("LeaveOrganization() completed without throwing.");
                Console.WriteLine($"After logout: configured={TenantService.IsConfigured}");

                using (var conn = DatabaseService.OpenConnection())
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT COUNT(*) FROM Songs WHERE Status = 'new' AND RemoteId IS NULL";
                    Console.WriteLine($"Songs reset to 'new' with RemoteId NULL: {cmd.ExecuteScalar()}");
                }

                // Restore: log back in as the same org/branch so this machine isn't left logged out.
                var joinResult = TenantService.JoinOrganizationAsync("RATC-MAIN", null, "TGC Rongai").GetAwaiter().GetResult();
                Console.WriteLine(joinResult.Ok ? $"Restored: {joinResult.Message}" : $"Restore failed: {joinResult.Message}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Logout flow test failed: {ex}");
            }
            finally
            {
                DatabaseService.Shutdown();
                Shutdown();
            }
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
            DatabaseService.Shutdown();
            SingleInstance.Release();
            base.OnExit(e);
        }
    }
}
