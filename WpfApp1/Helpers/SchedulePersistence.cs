using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using GoPresenter.Models;
using GoPresenter.Repositories;

namespace GoPresenter.Helpers
{
    /// <summary>
    /// Saves / loads a service schedule as JSON. Items are stored by reference (ids,
    /// scripture coordinates) and re-resolved from the library on load, so edits made
    /// to a song after saving are picked up. Items that no longer exist are skipped.
    /// </summary>
    public static class SchedulePersistence
    {
        public const string FileFilter = "GoPresenter Schedule (*.gpschedule)|*.gpschedule|JSON (*.json)|*.json";

        /// <summary>Location of the automatic crash/restart backup.</summary>
        public static readonly string AutoSavePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "GoPresenter", "last_schedule.json");

        private sealed class ScheduleFile
        {
            public int Version { get; set; } = 1;
            public List<Entry> Items { get; set; } = new();
        }

        private sealed class Entry
        {
            public string Type { get; set; } = string.Empty;   // song | scripture | announcement | media
            public string? Id { get; set; }
            public string? Book { get; set; }
            public int Chapter { get; set; }
            public int StartVerse { get; set; }
            public int EndVerse { get; set; }
            public int SelectedVerse { get; set; }
            public string? Translation { get; set; }
            public string? BackgroundImagePath { get; set; }
        }

        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

        public static void Save(string path, IEnumerable<ScheduleItem> items)
        {
            var file = new ScheduleFile();
            foreach (var item in items)
            {
                Entry? e = item.Item switch
                {
                    Song s              => new Entry { Type = "song", Id = s.Id.ToString() },
                    Announcement a      => new Entry { Type = "announcement", Id = a.Id.ToString() },
                    MediaItem m         => new Entry { Type = "media", Id = m.Id },
                    ScripturePassage p  => new Entry
                    {
                        Type = "scripture", Book = p.Book, Chapter = p.Chapter,
                        StartVerse = p.StartVerse, EndVerse = p.EndVerse,
                        SelectedVerse = p.SelectedVerseNumber, Translation = p.Translation
                    },
                    _ => null
                };
                if (e == null) continue;
                e.BackgroundImagePath = item.BackgroundImagePath;
                file.Items.Add(e);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // Write to a temp file first so a crash mid-write can't corrupt the saved schedule.
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(file, JsonOptions));
            File.Move(tmp, path, overwrite: true);
        }

        /// <summary>Loads a schedule. Returns the resolved items and how many entries were skipped.</summary>
        public static (List<ScheduleItem> items, int skipped) Load(string path)
        {
            var result = new List<ScheduleItem>();
            int skipped = 0;

            var file = JsonSerializer.Deserialize<ScheduleFile>(File.ReadAllText(path));
            if (file?.Items == null) return (result, 0);

            foreach (var e in file.Items)
            {
                object? resolved = null;
                try
                {
                    resolved = e.Type switch
                    {
                        "song"         => int.TryParse(e.Id, out var sid) ? SongRepository.GetById(sid) : null,
                        "announcement" => int.TryParse(e.Id, out var aid) ? AnnouncementRepository.GetById(aid) : null,
                        "media"        => string.IsNullOrEmpty(e.Id) ? null : MediaRepository.GetById(e.Id),
                        "scripture"    => ResolvePassage(e),
                        _ => null
                    };
                }
                catch
                {
                    resolved = null;
                }

                if (resolved == null) { skipped++; continue; }

                result.Add(new ScheduleItem(resolved)
                {
                    BackgroundImagePath = string.IsNullOrWhiteSpace(e.BackgroundImagePath) ? null : e.BackgroundImagePath
                });
            }
            return (result, skipped);
        }

        private static ScripturePassage? ResolvePassage(Entry e)
        {
            if (string.IsNullOrWhiteSpace(e.Book)) return null;
            var passage = ScriptureRepository.GetPassage(e.Book, e.Chapter, e.StartVerse, e.EndVerse, e.Translation ?? "KJV");
            if (passage.Verses.Count == 0) return null;
            passage.SelectedVerseNumber = e.SelectedVerse;
            return passage;
        }
    }
}
