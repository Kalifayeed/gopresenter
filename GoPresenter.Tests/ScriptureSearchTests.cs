using GoPresenter.Models;
using GoPresenter.Repositories;
using GoPresenter.Data;
using Microsoft.Data.Sqlite;
using Xunit;

namespace GoPresenter.Tests;

public class ScriptureSearchTests
{
    [Fact]
    public void RepairMakesLegacyPhilippiansAvailableAndPreservesCanonicalRows()
    {
        using var database = new SqliteConnection("Data Source=:memory:");
        database.Open();
        using var command = database.CreateCommand();
        command.CommandText = """
            CREATE TABLE ScriptureVerses (Book TEXT, Chapter INTEGER, Verse INTEGER, Translation TEXT, Text TEXT,
                UNIQUE(Book, Chapter, Verse, Translation));
            INSERT INTO ScriptureVerses VALUES
                ('php', 1, 1, 'AMP', 'Legacy first verse'),
                ('Php', 4, 23, 'AMP', 'Legacy last verse'),
                ('php', 4, 23, 'KJV', 'Legacy King James'),
                ('Philippians', 4, 23, 'KJV', 'Existing King James'),
                ('Phm', 1, 1, 'AMP', 'Unrelated book');
            """;
        command.ExecuteNonQuery();

        Assert.True(DatabaseService.RepairPhilippiansBookName(database));
        Assert.False(DatabaseService.RepairPhilippiansBookName(database));
        command.CommandText = "SELECT COUNT(*) FROM ScriptureVerses WHERE Book = 'Philippians' AND Translation = 'AMP'";
        Assert.Equal(2L, command.ExecuteScalar());
        command.CommandText = "SELECT Text FROM ScriptureVerses WHERE Book = 'Philippians' AND Translation = 'KJV'";
        Assert.Equal("Existing King James", command.ExecuteScalar());
        command.CommandText = "SELECT Text FROM ScriptureVerses WHERE Book = 'Phm'";
        Assert.Equal("Unrelated book", command.ExecuteScalar());
    }

    private static readonly ScriptureSearchIndex Index = new(
    [
        Verse(1, "For God so loved the world, that he gave his only begotten Son."),
        Verse(2, "The world God loved, and he gave freely."),
        Verse(3, "In the beginning, God created the heaven and the earth."),
        Verse(4, "Love one another as I have loved you.")
    ], _ => 0);

    [Fact]
    public void SentenceFindsContiguousWordsAndExcludesOutOfOrderVerses()
    {
        var result = Index.Search("For God so loved the world", 20);
        Assert.True(result.IsPhraseMatch);
        Assert.False(result.IsApproximate);
        Assert.Equal([1], result.Verses.Select(verse => verse.Verse));
    }

    [Fact]
    public void QuotedPhraseIgnoresCaseAndPunctuationButRequiresWordOrder()
    {
        var result = Index.Search("\"THE beginning god created\"", 20);
        Assert.True(result.IsPhraseMatch);
        Assert.Equal([3], result.Verses.Select(verse => verse.Verse));
        Assert.Equal([2], Index.Search("\"world God loved\"", 20).Verses.Select(verse => verse.Verse));
        Assert.Empty(Index.Search("\"God world loved\"", 20).Verses);
    }

    [Fact]
    public void UnquotedWordsRemainSearchableWhenNoExactPhraseExists()
    {
        var result = Index.Search("God world loved", 20);
        Assert.False(result.IsPhraseMatch);
        Assert.Contains(result.Verses, verse => verse.Verse == 1);
        Assert.Contains(result.Verses, verse => verse.Verse == 2);
        Assert.Contains(Index.Search("beginning", 20).Verses, verse => verse.Verse == 3);
    }

    private static ScriptureVerse Verse(int number, string text) => new()
    {
        Id = number, Book = "John", Chapter = 1, Verse = number, Text = text, Translation = "KJV"
    };
}
