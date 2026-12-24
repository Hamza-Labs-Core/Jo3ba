using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Services.Search;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// What the Library search box understands, and that nothing typed into it can break the full-text query.
/// </summary>
public sealed class LibrarySearchQueryTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = TestDatabase.InMemory();

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        foreach (var sql in new[]
                 {
                     "CREATE TABLE Videos (Id INTEGER PRIMARY KEY, Title TEXT, Description TEXT, Uploader TEXT)",
                     LibraryIndexSetup.SearchTableSql
                 })
        {
            await using var command = _connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    private async Task MatchAsync(string expression)
    {
        await using var command = _connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM videos_fts WHERE videos_fts MATCH $q";
        command.Parameters.AddWithValue("$q", expression);
        await command.ExecuteScalarAsync();
    }

    [Theory]
    [InlineData("\"")]
    [InlineData("\"\"")]
    [InlineData("\"unclosed phrase")]
    [InlineData("*")]
    [InlineData("**prefix*")]
    [InlineData(":")]
    [InlineData("title:")]
    [InlineData("title:\"\"")]
    [InlineData("(")]
    [InlineData("a) OR (b")]
    [InlineData("NEAR(a b)")]
    [InlineData("NEAR")]
    [InlineData("-")]
    [InlineData("- -- ---")]
    [InlineData("-\"\"")]
    [InlineData("AND")]
    [InlineData("OR")]
    [InlineData("NOT")]
    [InlineData("a OR")]
    [InlineData("OR b")]
    [InlineData("a NOT")]
    [InlineData("^start")]
    [InlineData("{Title}: x")]
    [InlineData("c++ & c#")]
    [InlineData("100% legit_name")]
    [InlineData("it's \"quoted \"\"inside\"\" text\"")]
    [InlineData("tag:")]
    [InlineData("uploader:-")]
    [InlineData("emoji 🎵🎶 only")]
    [InlineData("🎵")]
    [InlineData("'; DROP TABLE Videos; --")]
    [InlineData("\0 null")]
    public async Task AnyInput_ShouldGiveAValidQuery(string input)
    {
        var query = LibrarySearchQuery.Parse(input);

        if (query.MatchExpression is { } match)
            await MatchAsync(match);
        if (query.ExcludeExpression is { } exclude)
            await MatchAsync(exclude);
    }

    [Fact]
    public void Words_ShouldMatchAsPrefixesAndAllBeNeeded()
    {
        var query = LibrarySearchQuery.Parse("seed vid");

        query.MatchExpression.Should().Be("\"seed\"* AND \"vid\"*");
        query.ExcludeExpression.Should().BeNull();
    }

    [Fact]
    public void Phrase_ShouldMatchExactly()
    {
        LibrarySearchQuery.Parse("\"seeded video\" 07").MatchExpression.Should().Be("\"seeded video\" AND \"07\"*");
    }

    [Fact]
    public void Exclusions_ShouldBeKeptApart()
    {
        var query = LibrarySearchQuery.Parse("music -live NOT \"cover song\"");

        query.MatchExpression.Should().Be("\"music\"*");
        query.ExcludeExpression.Should().Be("\"live\"* OR \"cover song\"");
    }

    [Fact]
    public void OnlyExclusions_ShouldHaveNoMatch()
    {
        var query = LibrarySearchQuery.Parse("-live");

        query.MatchExpression.Should().BeNull();
        query.ExcludeExpression.Should().Be("\"live\"*");
        query.IsEmpty.Should().BeFalse();
    }

    [Fact]
    public void Fields_ShouldLimitTheColumn()
    {
        LibrarySearchQuery.Parse("title:cats uploader:\"Big Channel\" desc:dogs channel:x").MatchExpression.Should()
            .Be("Title : \"cats\"* AND Uploader : \"Big Channel\" AND Description : \"dogs\"* AND Uploader : \"x\"*");
    }

    [Fact]
    public void UnknownField_ShouldBeSearchedAsText()
    {
        LibrarySearchQuery.Parse("foo:bar").MatchExpression.Should().Be("\"foo:bar\"*");
    }

    [Fact]
    public void Or_ShouldJoinTheWordsBesideIt()
    {
        LibrarySearchQuery.Parse("cats OR dogs live").MatchExpression.Should().Be("(\"cats\"* OR \"dogs\"*) AND \"live\"*");
    }

    [Fact]
    public void Tags_ShouldNotBeInTheTextQuery()
    {
        var query = LibrarySearchQuery.Parse("tag:lecture -tag:old physics");

        query.MatchExpression.Should().Be("\"physics\"*");
        query.Tags.Should().Equal("lecture");
        query.ExcludedTags.Should().Equal("old");
    }

    [Fact]
    public void Quotes_ShouldBeDoubledInsideAToken()
    {
        LibrarySearchQuery.Parse("say\"hi").MatchExpression.Should().Be("\"say\"\"hi\"*");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("- * ( )")]
    public void NothingToSearchFor_ShouldBeEmpty(string? input)
    {
        LibrarySearchQuery.Parse(input).IsEmpty.Should().BeTrue();
    }

    [Theory]
    [InlineData("東京", true)]
    [InlineData("ひらがな", true)]
    [InlineData("カタカナ test", true)]
    [InlineData("Привет мир", false)]
    [InlineData("مرحبا", false)]
    [InlineData("plain", false)]
    public void ChineseAndJapanese_ShouldBeSearchedInsideASentenceEvenInQuotes(string input, bool expected)
    {
        LibrarySearchQuery.Parse($"\"{input}\"").Groups.Single().Single().SearchesInside.Should().Be(expected);
    }

    [Fact]
    public void TextTerms_ShouldBeAvailableForTheLikeSearch()
    {
        var query = LibrarySearchQuery.Parse("Seeded title:Video -x");

        query.Groups.SelectMany(g => g).Select(t => (t.Text, t.Field)).Should()
            .Equal(("Seeded", SearchField.Any), ("Video", SearchField.Title));
        query.Excluded.Select(t => t.Text).Should().Equal("x");
    }

    [Fact]
    public void Regex_BetweenSlashes_MayHoldSpacesAndSlashes()
    {
        var query = LibrarySearchQuery.Parse(@"cats re:/part \d+ a/b/ dogs");

        query.Patterns.Should().ContainSingle();
        query.Patterns[0].Regex.ToString().Should().Be(@"part \d+ a/b");
        query.Patterns[0].Field.Should().Be(SearchField.Any);
        query.Patterns[0].Excluded.Should().BeFalse();
        query.MatchExpression.Should().Be("\"cats\"* AND \"dogs\"*", "the words around the regex stay words");
        query.PatternError.Should().BeNull();
        query.IsEmpty.Should().BeFalse();
    }

    [Theory]
    [InlineData("re:/abc/", "abc")]
    [InlineData("regex:/abc/", "abc")]
    [InlineData("RE:abc", "abc")]
    [InlineData("re:\"a b\"", "a b")]
    [InlineData("re:/a\\/ b/", "a\\/ b")]
    [InlineData("re:/no closing slash", "no closing slash")]
    public void Regex_ShouldBeReadInEachForm(string input, string pattern)
    {
        LibrarySearchQuery.Parse(input).Patterns.Should().ContainSingle().Which.Regex.ToString().Should().Be(pattern);
    }

    [Fact]
    public void Regex_ShouldTakeAFieldAndAMinusOrNot()
    {
        var query = LibrarySearchQuery.Parse("title:re:/^a/ -re:/b/ NOT uploader:re:/c/");

        query.Patterns.Select(p => (p.Regex.ToString(), p.Field, p.Excluded)).Should().Equal(
            ("^a", SearchField.Title, false), ("b", SearchField.Any, true), ("c", SearchField.Uploader, true));
        query.Groups.Should().BeEmpty();
        query.MatchExpression.Should().BeNull();
    }

    [Fact]
    public void TagStartingWithRe_ShouldStayATag()
    {
        var query = LibrarySearchQuery.Parse("tag:re:x");

        query.Tags.Should().Equal("re:x");
        query.Patterns.Should().BeEmpty();
    }

    [Theory]
    [InlineData("re:/(unclosed/")]
    [InlineData("re:/[a-/")]
    [InlineData("re:/*x/")]
    public void InvalidRegex_ShouldBeLeftOutWithAMessage(string input)
    {
        var query = LibrarySearchQuery.Parse("word " + input);

        query.Patterns.Should().BeEmpty();
        query.PatternError.Should().StartWith("The regex /").And.Contain("is not valid");
        query.MatchExpression.Should().Be("\"word\"*", "the rest of the search still runs");
    }

    [Fact]
    public void TooLongRegex_ShouldBeLeftOutWithAMessage()
    {
        var query = LibrarySearchQuery.Parse("re:/" + new string('a', LibrarySearchQuery.MaxPatternLength + 1) + "/");

        query.Patterns.Should().BeEmpty();
        query.PatternError.Should().Contain("too long");
    }

    [Fact]
    public void MatchesPatterns_ShouldIgnoreCaseAndUseTheField()
    {
        var any = LibrarySearchQuery.Parse(@"re:/episode \d+/");
        any.MatchesPatterns("EPISODE 4", null, null).Should().BeTrue();
        any.MatchesPatterns("Intro", "Episode 9 uploads", null).Should().BeTrue();
        any.MatchesPatterns("Intro", null, "see episode 2").Should().BeTrue();
        any.MatchesPatterns("Intro", null, null).Should().BeFalse();

        var title = LibrarySearchQuery.Parse("title:re:/^intro$/");
        title.MatchesPatterns("Intro", null, null).Should().BeTrue();
        title.MatchesPatterns("Other", "intro", "intro").Should().BeFalse();

        var excluded = LibrarySearchQuery.Parse("-re:/live/");
        excluded.MatchesPatterns("Concert", null, null).Should().BeTrue();
        excluded.MatchesPatterns("Live concert", null, null).Should().BeFalse();

        LibrarySearchQuery.Parse("plain words").MatchesPatterns(null, null, null).Should().BeTrue();
    }

    [Fact]
    public void SlowRegex_ShouldTimeOutAsNoMatchInsteadOfHanging()
    {
        var query = LibrarySearchQuery.Parse("re:/^(a+)+$/");
        var text = new string('a', 40) + "!";

        var watch = System.Diagnostics.Stopwatch.StartNew();
        query.MatchesPatterns(text, null, null).Should().BeFalse();
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void CommentsField_ShouldBeLookedForOnlyInTheComments()
    {
        var query = LibrarySearchQuery.Parse("comments:\"great talk\" cats");

        query.UsesComments.Should().BeTrue();
        query.MatchExpression.Should().Be("\"cats\"*", "the comment words are matched in the comments' own index");
        query.Groups.Should().HaveCount(2);
        query.CommentExpression(query.Groups[0]).Should().Be("\"great talk\"");
        query.MainExpression(query.Groups[0]).Should().BeNull();
        query.CommentExpression(query.Groups[1]).Should().BeNull("comments are not chosen for words without a field");
        LibrarySearchQuery.Parse("comment:x").UsesComments.Should().BeTrue();
    }

    [Fact]
    public void WordsWithoutAField_ShouldBeLookedForInTheChosenParts()
    {
        LibrarySearchQuery.Parse("cats", SearchFields.Titles).MatchExpression.Should().Be("Title : \"cats\"*");
        LibrarySearchQuery.Parse("cats", SearchFields.Titles | SearchFields.Uploaders).MatchExpression.Should()
            .Be("{Title Uploader} : \"cats\"*");
        LibrarySearchQuery.Parse("cats", SearchFields.Default).MatchExpression.Should().Be("\"cats\"*");
        LibrarySearchQuery.Parse("cats", SearchFields.None).MatchExpression.Should().Be("\"cats\"*", "nothing chosen searches the video's own text");
        LibrarySearchQuery.Parse("title:cats", SearchFields.Comments).MatchExpression.Should().Be("Title : \"cats\"*", "a field name still picks its part");
    }

    [Fact]
    public void CommentsChosen_ShouldLookForEveryWordInTheCommentsToo()
    {
        var query = LibrarySearchQuery.Parse("cats -dogs", SearchFields.Default | SearchFields.Comments);

        query.UsesComments.Should().BeTrue();
        query.MainExpression(query.Groups[0]).Should().Be("\"cats\"*");
        query.CommentExpression(query.Groups[0]).Should().Be("\"cats\"*");
        query.ExcludeExpression.Should().Be("\"dogs\"*");
        query.ExcludeCommentExpression.Should().Be("\"dogs\"*");
        LibrarySearchQuery.Parse("cats").UsesComments.Should().BeFalse();
    }

    [Fact]
    public void Patterns_ShouldLookInTheCommentsWhenChosen()
    {
        var any = LibrarySearchQuery.Parse("re:/favou?rite/", SearchFields.Default | SearchFields.Comments);
        var comments = LibrarySearchQuery.Parse("comments:re:/favou?rite/");

        any.MatchesPatterns("Intro", null, null, "my favourite part").Should().BeTrue();
        comments.MatchesPatterns("favourite", null, null, "nothing").Should().BeFalse();
        comments.MatchesPatterns(null, null, null, "favorite").Should().BeTrue();
        comments.UsesComments.Should().BeTrue();
    }

    [Theory]
    [InlineData("cats", SearchFields.Titles | SearchFields.Descriptions)]
    [InlineData("\"a phrase\" OR b -c", SearchFields.Uploaders | SearchFields.Comments)]
    [InlineData("comments:\"\" title:x", SearchFields.Titles)]
    [InlineData("comment:'; DROP TABLE Videos; --", SearchFields.Default)]
    public async Task ChosenParts_ShouldGiveValidQueries_ForBothIndexes(string input, SearchFields fields)
    {
        foreach (var sql in new[]
                 {
                     "CREATE TABLE VideoCommentTexts (VideoId INTEGER PRIMARY KEY, Text TEXT)",
                     LibraryIndexSetup.CommentsSearchTableSql
                 })
        {
            await using var command = _connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }

        var query = LibrarySearchQuery.Parse(input, fields);
        foreach (var group in query.Groups)
        {
            if (query.MainExpression(group) is { } main)
                await MatchAsync(main);
            if (query.CommentExpression(group) is { } comment)
                await MatchCommentsAsync(comment);
        }

        if (query.ExcludeExpression is { } exclude)
            await MatchAsync(exclude);
        if (query.ExcludeCommentExpression is { } excludeComment)
            await MatchCommentsAsync(excludeComment);
    }

    private async Task MatchCommentsAsync(string expression)
    {
        await using var command = _connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {LibraryIndexSetup.CommentsSearchTable} WHERE {LibraryIndexSetup.CommentsSearchTable} MATCH $q";
        command.Parameters.AddWithValue("$q", expression);
        await command.ExecuteScalarAsync();
    }
}
