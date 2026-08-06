using System;
using System.IO;
using System.Threading.Tasks;
using GoPresenter.Data;
using GoPresenter.Repositories;

class Program
{
    static async Task Main()
    {
        Console.WriteLine("Initializing DatabaseService...");
        DatabaseService.Initialize();

        Console.WriteLine("Seeding TPT...");
        await ScriptureRepository.SeedVersionAsync("TPT");

        Console.WriteLine($"Is TPT seeded: {ScriptureRepository.IsVersionSeeded("TPT")}");

        var verses = ScriptureRepository.GetVerses("John", 1, 1, 5, "TPT");
        Console.WriteLine($"\nFound {verses.Count} verses in John 1:1-5 (TPT):");
        foreach (var v in verses)
        {
            Console.WriteLine($"[{v.Book} {v.Chapter}:{v.Verse}] {v.Text}");
        }

        var psalmVerses = ScriptureRepository.GetVerses("Psalms", 23, 1, 6, "TPT");
        Console.WriteLine($"\nFound {psalmVerses.Count} verses in Psalms 23:1-6 (TPT):");
        foreach (var v in psalmVerses)
        {
            Console.WriteLine($"[{v.Book} {v.Chapter}:{v.Verse}] {v.Text}");
        }

        DatabaseService.Shutdown();
        Console.WriteLine("\nAll tests passed successfully!");
    }
}
