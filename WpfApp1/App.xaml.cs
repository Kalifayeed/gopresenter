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

            // Default ShutdownMode is OnLastWindowClose, which fires the instant the open-window count
            // hits zero — including the brief gap between OrganizationSetupWindow closing (on a
            // successful create/join, not just Skip) and MainWindow being created a few lines later.
            // That race silently shut the whole app down right after a successful first-run login,
            // before the dashboard ever appeared — the user had to relaunch to see it, because the
            // *second* launch skips the setup dialog entirely (already configured) and never hits the
            // zero-window gap. Shutdown is now always explicit; see MainWindow's Closed handler for the
            // one place that must (and does) still call it on a normal quit.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;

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

            // Headless one-off: exercises the main-organization login, branch creation (main-org only),
            // and branch-key verification (correct and incorrect) against the live database, cleaning up
            // its temporary test branch and restoring the prior login afterward.
            if (e.Args.Contains("--test-tenant-model", StringComparer.OrdinalIgnoreCase))
            {
                RunTenantModelTestAndExit();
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
                var setup = new OrganizationSetupWindow(null, required: true);
                setup.ShowDialog();

                // Belonging to an organization or branch is mandatory to reach the dashboard — if the
                // user skipped or closed the dialog without completing setup, there is nothing left to
                // show them.
                if (!TenantService.IsConfigured)
                {
                    Shutdown();
                    return;
                }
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

                var orgId = TenantService.DefaultOrganizationId;
                var (listResult, branches) = TenantService.ListBranchesAsync(orgId).GetAwaiter().GetResult();
                if (!listResult.Ok)
                {
                    Console.WriteLine($"List branches failed: {listResult.Message}");
                    return;
                }
                Console.WriteLine($"RATC has {branches.Count} branch(es): {string.Join(", ", branches.Select(b => b.Name))}");

                var targetBranch = branches.FirstOrDefault(b => b.Name == "TGC Rongai");
                if (targetBranch.Id == Guid.Empty)
                {
                    Console.WriteLine("Branch \"TGC Rongai\" not found in the list — cannot simulate selecting it.");
                    return;
                }

                var joinResult = TenantService.JoinOrganizationAsync(orgId, "RATC", targetBranch.Id, "TGCR").GetAwaiter().GetResult();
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
                var orgId = TenantService.DefaultOrganizationId;
                var (listResult, branches) = TenantService.ListBranchesAsync(orgId).GetAwaiter().GetResult();
                var rongai = branches.FirstOrDefault(b => b.Name == "TGC Rongai");
                var joinResult = listResult.Ok && rongai.Id != Guid.Empty
                    ? TenantService.JoinOrganizationAsync(orgId, "RATC", rongai.Id, "TGCR").GetAwaiter().GetResult()
                    : TenantService.Result.Failure("Could not find RATC/TGC Rongai to restore into.");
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

        private void RunTenantModelTestAndExit()
        {
            const string testBranchName = "ZZ Headless Test Branch";
            const string testBranchKey = "ZZTESTKEY";

            try
            {
                DatabaseService.Initialize();
                Console.WriteLine($"Before: configured={TenantService.IsConfigured}, org={TenantService.OrganizationName}, branch={TenantService.BranchName}");

                var orgId = TenantService.DefaultOrganizationId;

                // 0. Wrong organization code should be rejected (browsing orgs needs no code; logging in does).
                var wrongCode = TenantService.JoinOrganizationAsync(orgId, "WRONG-CODE", null).GetAwaiter().GetResult();
                Console.WriteLine($"Wrong org code (expect failure): ok={wrongCode.Ok}, message=\"{wrongCode.Message}\"");

                // 1. Log in as the main organization (no branch).
                var mainLogin = TenantService.JoinOrganizationAsync(orgId, "RATC", null).GetAwaiter().GetResult();
                Console.WriteLine(mainLogin.Ok ? $"Main-org login: {mainLogin.Message}" : $"Main-org login FAILED: {mainLogin.Message}");
                Console.WriteLine($"  -> IsConfigured={TenantService.IsConfigured}, BranchId={TenantService.BranchId}, BranchName=\"{TenantService.BranchName}\"");

                // 2. Create a branch from the main-org login.
                var create = TenantService.CreateBranchAsync(testBranchName, testBranchKey).GetAwaiter().GetResult();
                Console.WriteLine(create.Ok ? $"Create branch: {create.Message}" : $"Create branch FAILED: {create.Message}");

                // 3. Creating the same name again should fail.
                var createDup = TenantService.CreateBranchAsync(testBranchName, "OTHERKEY").GetAwaiter().GetResult();
                Console.WriteLine($"Duplicate create (expect failure): ok={createDup.Ok}, message=\"{createDup.Message}\"");

                var (listResult, branches) = TenantService.ListBranchesAsync(orgId).GetAwaiter().GetResult();
                if (!listResult.Ok) Console.WriteLine($"List branches failed: {listResult.Message}");
                var testBranch = branches.FirstOrDefault(b => b.Name == testBranchName);
                var rongai = branches.FirstOrDefault(b => b.Name == "TGC Rongai");

                // 4. Wrong key against an existing branch should be rejected.
                if (rongai.Id != Guid.Empty)
                {
                    var wrongKey = TenantService.JoinOrganizationAsync(orgId, "RATC", rongai.Id, "WRONG-KEY").GetAwaiter().GetResult();
                    Console.WriteLine($"Wrong key against TGC Rongai (expect failure): ok={wrongKey.Ok}, message=\"{wrongKey.Message}\"");
                }

                // 5. Correct key against the new test branch should succeed.
                if (testBranch.Id != Guid.Empty)
                {
                    var rightKey = TenantService.JoinOrganizationAsync(orgId, "RATC", testBranch.Id, testBranchKey).GetAwaiter().GetResult();
                    Console.WriteLine(rightKey.Ok ? $"Correct key against test branch: {rightKey.Message}" : $"Correct key against test branch FAILED: {rightKey.Message}");
                }

                // Cleanup: remove the temporary test branch so it doesn't linger in the shared database.
                var connectionString = RemoteConnection.Resolve();
                if (connectionString != null && testBranch.Id != Guid.Empty)
                {
                    using var remote = new Npgsql.NpgsqlConnection(connectionString);
                    remote.Open();
                    using var del = new Npgsql.NpgsqlCommand("DELETE FROM branches WHERE id = @id", remote);
                    del.Parameters.AddWithValue("id", testBranch.Id);
                    int deleted = del.ExecuteNonQuery();
                    Console.WriteLine($"Cleanup: deleted {deleted} test branch row(s).");
                }

                // Restore: log back in as TGC Rongai so this machine isn't left on the test branch/main org.
                var restore = rongai.Id != Guid.Empty
                    ? TenantService.JoinOrganizationAsync(orgId, "RATC", rongai.Id, "TGCR").GetAwaiter().GetResult()
                    : TenantService.Result.Failure("Could not find TGC Rongai to restore into.");
                Console.WriteLine(restore.Ok ? $"Restored: {restore.Message}" : $"Restore FAILED: {restore.Message}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Tenant model test failed: {ex}");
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
