using GoPresenter.Models;
using GoPresenter.Repositories;
using Xunit;

namespace GoPresenter.Tests;

public class ScriptureSearchTests
{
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
