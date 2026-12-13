using System.IO;

namespace GoPresenter.Helpers;

public static class AppPaths
{
    public static string DataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GoPresenter");

    public static string LogDirectory => Path.Combine(DataDirectory, "Logs");
    public static string BackupDirectory => Path.Combine(DataDirectory, "Backups");
    public static string Version => typeof(AppPaths).Assembly.GetName().Version?.ToString() ?? "unknown";
}
