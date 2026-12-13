using System.IO;
using System.Text;

namespace GoPresenter.Helpers;

public static class MusicPlaylistFile
{
    public static bool Supported(string path) => MusicLibrary.SupportedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
    public static IReadOnlyList<string> Read(string path)
    {
        string root = Path.GetDirectoryName(Path.GetFullPath(path))!;
        return File.ReadLines(path).Where(line => !string.IsNullOrWhiteSpace(line) && !line.TrimStart().StartsWith('#'))
            .Select(line => Path.GetFullPath(Path.Combine(root, line.Trim())))
            .Where(file => File.Exists(file) && Supported(file)).ToArray();
    }
    public static void Write(string path, IEnumerable<string> files) =>
        File.WriteAllLines(path, new[] { "#EXTM3U" }.Concat(files.Select(Path.GetFullPath)), new UTF8Encoding(false));
}
