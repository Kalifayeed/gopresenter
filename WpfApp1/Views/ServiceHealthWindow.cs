using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GoPresenter.Data;
using GoPresenter.Helpers;
using GoPresenter.Repositories;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace GoPresenter.Views;

public sealed class ServiceHealthWindow : Window
{
    private readonly Func<string> _outputStatus;
    private readonly Func<bool> _isLive;
    private readonly Func<string>? _musicStatus;
    private readonly TextBox _report;
    private readonly WrapPanel _actions;
    private bool _busy;

    public ServiceHealthWindow(Func<string> outputStatus, Func<bool> isLive, Func<string>? musicStatus = null)
    {
        _outputStatus = outputStatus;
        _isLive = isLive;
        _musicStatus = musicStatus;
        Title = "GoPresenter — Service Health";
        Width = 820;
        Height = 620;
        MinWidth = 650;
        MinHeight = 450;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "Console.Navy");
        Foreground = Brushes.White;
        var layout = new DockPanel { Margin = new Thickness(20) };
        var heading = new TextBlock
        {
            Text = "Check readiness, protect your library, and collect support diagnostics.",
            FontSize = 16, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14)
        };
        DockPanel.SetDock(heading, Dock.Top);
        layout.Children.Add(heading);
        _actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(_actions, Dock.Top);
        layout.Children.Add(_actions);
        AddAction("Run checks", RunChecksAsync);
        AddAction("Back up now", BackupAsync);
        AddAction("Verify backup", VerifyBackupAsync);
        AddAction("Restore on restart", RestoreAsync);
        AddAction("Export diagnostics", ExportAsync);
        AddAction("Open backups", OpenBackupsAsync);
        _report = new TextBox
        {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = new SolidColorBrush(Color.FromRgb(13, 17, 23)), Foreground = Brushes.LightGray,
            BorderThickness = new Thickness(0), Padding = new Thickness(12), FontSize = 13
        };
        layout.Children.Add(_report);
        Content = layout;
        Loaded += async (_, _) => await RunOperationAsync(RunChecksAsync);
        Closing += (_, args) => args.Cancel = _busy;
    }

    private void AddAction(string label, Func<Task> action)
    {
        var button = new Button { Content = label, Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 8) };
        button.Click += async (_, _) => await RunOperationAsync(action);
        _actions.Children.Add(button);
    }

    private async Task RunOperationAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        _actions.IsEnabled = false;
        try { await action(); }
        catch (Exception exception)
        {
            AppLog.Write("health", "Maintenance operation failed.", exception);
            _report.AppendText("\n\nOperation failed: " + AppLog.Redact(exception.Message));
        }
        finally
        {
            _busy = false;
            _actions.IsEnabled = true;
        }
    }

    private async Task RunChecksAsync()
    {
        _report.Text = "Checking files and runtime availability…";
        var text = new StringBuilder();
        text.AppendLine($"GoPresenter {AppPaths.Version} | {DateTimeOffset.Now:g}");
        text.AppendLine("Output: " + _outputStatus());
        text.AppendLine(_musicStatus?.Invoke() ?? "Music: not initialized");
        text.AppendLine("Connected displays: " + WpfScreenHelper.Screen.AllScreens.Count());
        var displays = await Task.Run(DisplayService.GetDisplays);
        foreach (var display in displays)
        {
            text.AppendLine($"• {display.FriendlyName}: {display.PixelBounds.Width:0}×{display.PixelBounds.Height:0}, {display.RefreshRate:0.#} Hz, {display.Connection}");
            if (display.IsWireless)
                text.AppendLine("  Wireless projection compresses the desktop. If both local and online videos look blocky, compare the same video over HDMI to isolate the wireless link.");
        }
        text.AppendLine("Network: " + (NetworkInterface.GetIsNetworkAvailable() ? "Available (online playback still requires rehearsal)" : "Offline"));
        text.AppendLine("Cloud sync: " + SongSyncService.Status);
        text.AppendLine("Last successful sync: " + (SongSyncService.LastSuccessUtc?.ToLocalTime().ToString("g") ?? "None this session"));
        try { text.AppendLine("Web player runtime: " + CoreWebView2Environment.GetAvailableBrowserVersionString()); }
        catch (Exception) { text.AppendLine("Web player runtime: unavailable — YouTube playback needs WebView2"); }
        text.AppendLine("YouTube player asset: " + (File.Exists(Path.Combine(AppContext.BaseDirectory, "Assets", "YouTubePlayer.html")) ? "Present" : "MISSING"));
        using (var process = Process.GetCurrentProcess())
            text.AppendLine($"Application memory: {process.WorkingSet64 / 1024 / 1024} MB (browser subprocesses excluded)");
        var items = MediaRepository.GetAll();
        var checks = await Task.Run(() => MediaPreflight.Inspect(items));
        text.AppendLine($"\nMedia library: {checks.Count} entries; {checks.Count(check => check.NeedsAttention)} need review.");
        foreach (var check in checks.Where(check => check.NeedsAttention)) text.AppendLine($"• {check.Label}: {check.Result}");
        text.AppendLine("File checks do not certify codecs, internet access, or embedded playback permissions.");
        string? latest = LibraryBackup.Latest(AppPaths.DataDirectory);
        text.AppendLine("\nLatest backup: " + (latest == null ? "None — use Back up now" : Path.GetFileName(latest)));
        text.AppendLine("Backups include songs, scripture, settings, media references and the saved schedule. Original media files must be backed up separately.");
        text.AppendLine("\nBefore going live: check the audience display, play a sample, listen to the selected audio device, and rehearse every online link.");
        _report.Text = text.ToString();
    }

    private async Task BackupAsync()
    {
        _report.AppendText("\n\nCreating and verifying a library backup…");
        using var lease = await SongSyncService.PauseForMaintenanceAsync();
        string backup = await Task.Run(() => LibraryBackup.Create(AppPaths.DataDirectory, DatabaseService.LiteDb));
        _report.AppendText("\nVerified backup: " + backup);
    }

    private string? ChooseBackup()
    {
        var dialog = new OpenFolderDialog { Title = "Choose a GoPresenter backup folder", InitialDirectory = AppPaths.BackupDirectory };
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    private async Task VerifyBackupAsync()
    {
        string? selected = ChooseBackup();
        if (selected == null) return;
        var manifest = await Task.Run(() => LibraryBackup.Verify(selected));
        _report.AppendText($"\n\nBackup verified: {manifest.CreatedUtc.ToLocalTime():g}; version {manifest.Version}.");
    }

    private async Task RestoreAsync()
    {
        if (_isLive())
        {
            _report.AppendText("\n\nClear the live audience output before scheduling a restore.");
            return;
        }
        string? selected = ChooseBackup();
        if (selected == null) return;
        var manifest = await Task.Run(() => LibraryBackup.Verify(selected));
        if (MessageBox.Show(this,
            $"Restore the library from {manifest.CreatedUtc.ToLocalTime():g} on the next restart?\n\n" +
            "This replaces the local library, settings and saved schedule. A safety copy of the current library is retained. Original media files are not changed.",
            "Restore library", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        LibraryBackup.QueueRestore(AppPaths.DataDirectory, selected);
        _report.AppendText("\n\nRestore scheduled. Close GoPresenter and open it again when ready. Cloud changes already synchronized are not undone.");
    }

    private async Task ExportAsync()
    {
        var dialog = new SaveFileDialog { Filter = "Diagnostics archive (*.zip)|*.zip", FileName = $"GoPresenter-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip" };
        if (dialog.ShowDialog(this) != true) return;
        string report = _report.Text;
        await Task.Run(() => AppLog.Export(dialog.FileName, report));
        _report.AppendText("\n\nDiagnostics saved. Review the archive before sharing; it includes media labels and error details, but no library databases or browser profile.");
    }

    private Task OpenBackupsAsync()
    {
        Directory.CreateDirectory(AppPaths.BackupDirectory);
        Process.Start(new ProcessStartInfo { FileName = AppPaths.BackupDirectory, UseShellExecute = true });
        return Task.CompletedTask;
    }
}
