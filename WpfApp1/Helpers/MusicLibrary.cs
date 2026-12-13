using System.IO;

namespace GoPresenter.Helpers;

public static class MusicLibrary
{
    public static readonly string[] SupportedExtensions =
    [
        ".3gp", ".aac", ".aif", ".aiff", ".ape", ".flac", ".m4a", ".m4b", ".m4v",
        ".mp2", ".mp3", ".mp4", ".mpga", ".oga", ".ogg", ".opus", ".wav", ".webm", ".wma", ".wv"
    ];

    public static IReadOnlyList<string> Scan(string folder, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            throw new DirectoryNotFoundException("The selected music folder is no longer available.");
        var files = new List<string>();
        foreach (string file in Directory.EnumerateFiles(folder, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.System | FileAttributes.ReparsePoint
        }))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (SupportedExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)) files.Add(file);
        }
        return files.OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(path => path, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
