using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GoPresenter.Helpers;

public static class AppLog
{
    private static readonly object Gate = new();
    private const long MaxBytes = 2 * 1024 * 1024;
    private static readonly string Session = Guid.NewGuid().ToString("N");

    public static string Redact(string text)
    {
        text = Regex.Replace(text, @"(?i)\b(?:https?|postgres(?:ql)?)://[^\s\""<>]+", "[address removed]");
        text = Regex.Replace(text, @"(?i)\b(password|pwd|token|secret|authorization|username|user id|host|database)\s*[=:]\s*(?:\""[^\""\r\n]*\""|'[^'\r\n]*'|[^;\r\n,]+)", "$1=[removed]");
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrEmpty(profile) ? text : text.Replace(profile, "[user]", StringComparison.OrdinalIgnoreCase);
    }

    public static void Write(string area, string message, Exception? exception = null)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.LogDirectory);
                string path = Path.Combine(AppPaths.LogDirectory, "application.jsonl");
                if (File.Exists(path) && new FileInfo(path).Length >= MaxBytes)
                {
                    for (int index = 3; index >= 1; index--)
                    {
                        string previous = index == 1 ? path : path + "." + (index - 1);
                        if (File.Exists(previous)) File.Move(previous, path + "." + index, true);
                    }
                }
                var entry = new
                {
                    utc = DateTimeOffset.UtcNow,
                    session = Session,
                    version = AppPaths.Version,
                    area,
                    message = Redact(message),
                    error = exception == null ? null : Redact(exception.ToString())
                };
                File.AppendAllText(path, JsonSerializer.Serialize(entry) + Environment.NewLine);
            }
        }
        catch (Exception) { }
    }

    public static string Export(string destination, string healthReport)
    {
        using var stream = new FileStream(destination, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create);
        var report = archive.CreateEntry("health.txt");
        using (var writer = new StreamWriter(report.Open())) writer.Write(Redact(healthReport));
        lock (Gate)
        {
            if (Directory.Exists(AppPaths.LogDirectory))
            {
                foreach (string path in Directory.EnumerateFiles(AppPaths.LogDirectory, "application.jsonl*"))
                {
                    var entry = archive.CreateEntry(Path.GetFileName(path));
                    using var writer = new StreamWriter(entry.Open());
                    writer.Write(File.ReadAllText(path));
                }
            }
        }
        return destination;
    }
}
