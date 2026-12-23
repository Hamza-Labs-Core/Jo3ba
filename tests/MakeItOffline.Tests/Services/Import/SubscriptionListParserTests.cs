using System;
using System.IO;
using System.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Models.Import;
using MakeItOffline.Avalonia.Services.Import;
using Xunit;

namespace MakeItOffline.Tests.Services.Import;

/// <summary>
/// Subscription lists from Google Takeout (CSV), other apps (OPML) and plain lists of addresses.
/// The fixtures are synthetic: never a real person's export.
/// </summary>
public class SubscriptionListParserTests
{
    private static SubscriptionList ParseFixture(string name) =>
        SubscriptionListParser.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Subscriptions", name)), name);

    [Fact]
    public void EnglishTakeoutCsv_ShouldGiveEachChannelWithItsIdAndTitle()
    {
        var list = ParseFixture("takeout-en.csv");

        list.Unreadable.Should().BeEmpty("the header row is not a channel and not an error");
        list.Candidates.Should().Equal(
            new SubscriptionCandidate(SubscriptionKind.Channel, "https://www.youtube.com/channel/UCaaaaaaaaaaaaaaaaaaaaaa",
                "UCaaaaaaaaaaaaaaaaaaaaaa", "First Synthetic Channel", 2),
            new SubscriptionCandidate(SubscriptionKind.Channel, "https://www.youtube.com/channel/UCbbbbbbbbbbbbbbbbbbbbbb",
                "UCbbbbbbbbbbbbbbbbbbbbbb", "Cooking, Baking and More", 3));
    }

    [Fact]
    public void GermanHeaderCsv_ShouldBeReadByWhatTheColumnsHold()
    {
        var list = ParseFixture("takeout-de.csv");

        list.Unreadable.Should().BeEmpty();
        list.Candidates.Should().ContainSingle().Which.Should().Be(new SubscriptionCandidate(SubscriptionKind.Channel,
            "https://www.youtube.com/channel/UCcccccccccccccccccccccc", "UCcccccccccccccccccccccc", "Dritter Kanal", 2));
    }

    [Fact]
    public void CsvWithByteOrderMarkAndWindowsLineEnds_ShouldBeRead()
    {
        var content = "﻿" + File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Subscriptions", "takeout-bom.csv"));

        var list = SubscriptionListParser.Parse(content, "subscriptions.csv");

        list.Unreadable.Should().BeEmpty();
        list.Candidates.Should().ContainSingle().Which.Title.Should().Be("Bom Channel");
    }

    [Fact]
    public void CsvColumnsInAnotherOrder_ShouldStillBeFound()
    {
        var list = SubscriptionListParser.Parse(
            "Title,Id\n\"Quoted \"\"name\"\"\",UCiiiiiiiiiiiiiiiiiiiiii\n", null);

        list.Candidates.Should().ContainSingle().Which.Should().Be(new SubscriptionCandidate(SubscriptionKind.Channel,
            "https://www.youtube.com/channel/UCiiiiiiiiiiiiiiiiiiiiii", "UCiiiiiiiiiiiiiiiiiiiiii", "Quoted \"name\"", 2));
    }

    [Fact]
    public void Opml_ShouldReadChannelAndPlaylistFeedsAtAnyDepth()
    {
        var list = ParseFixture("subscriptions.opml");

        list.Candidates.Should().Equal(
            new SubscriptionCandidate(SubscriptionKind.Channel, "https://www.youtube.com/channel/UCeeeeeeeeeeeeeeeeeeeeee",
                "UCeeeeeeeeeeeeeeeeeeeeee", "Feed One", 5),
            new SubscriptionCandidate(SubscriptionKind.Channel, "https://www.youtube.com/channel/UCffffffffffffffffffffff",
                "UCffffffffffffffffffffff", "Nested Feed", 7),
            new SubscriptionCandidate(SubscriptionKind.Playlist, "https://www.youtube.com/playlist?list=PLsynthetic0001",
                null, "A Playlist", 9));
        list.Unreadable.Should().ContainSingle().Which.LineNumber.Should().Be(10, "a feed that is not a YouTube channel or playlist");
    }

    [Fact]
    public void BrokenOpml_ShouldReportWhereItBroke()
    {
        var list = SubscriptionListParser.Parse("<opml>\n<body>\n<outline text=\"x\"\n</opml>", "broken.opml");

        list.Candidates.Should().BeEmpty();
        list.Unreadable.Should().ContainSingle().Which.LineNumber.Should().BeGreaterThan(0);
    }

    [Fact]
    public void PlainText_ShouldSkipCommentsAndBlanksAndTellChannelsFromPlaylists()
    {
        var list = ParseFixture("mixed.txt");

        list.Candidates.Select(c => (c.Kind, c.Url, c.LineNumber)).Should().Equal(
            (SubscriptionKind.Channel, "https://www.youtube.com/@firsthandle", 2),
            (SubscriptionKind.Playlist, "https://www.youtube.com/playlist?list=PLmixed0001", 4),
            (SubscriptionKind.Playlist, "https://www.youtube.com/watch?v=abcdefghijk&list=PLmixed0002", 5),
            (SubscriptionKind.Channel, "https://www.youtube.com/channel/UCgggggggggggggggggggggg", 7));
        list.Candidates.Last().ChannelId.Should().Be("UCgggggggggggggggggggggg");
        list.Unreadable.Should().ContainSingle().Which.Should().Be(new UnreadableLine(6, "this is not a url"));
    }

    [Fact]
    public void GarbageInACsv_ShouldBeReportedWithItsLineNumber()
    {
        var list = SubscriptionListParser.Parse(
            "Channel Id,Channel Url,Channel Title\nUCjjjjjjjjjjjjjjjjjjjjjj,,Good\nnot,a,channel\n", "subscriptions.csv");

        list.Candidates.Should().ContainSingle().Which.Url.Should().Be("https://www.youtube.com/channel/UCjjjjjjjjjjjjjjjjjjjjjj");
        list.Unreadable.Should().Equal(new UnreadableLine(3, "not,a,channel"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n\n")]
    [InlineData("﻿")]
    public void EmptyFile_ShouldGiveNothing(string content)
    {
        var list = SubscriptionListParser.Parse(content, "subscriptions.csv");

        list.Candidates.Should().BeEmpty();
        list.Unreadable.Should().BeEmpty();
    }

    [Fact]
    public void Duplicates_ShouldBeMergedByChannelIdKeepingTheFirst()
    {
        var list = ParseFixture("duplicates.csv");

        list.Candidates.Should().ContainSingle().Which.Title.Should().Be("Twice");
    }

    [Fact]
    public void Duplicates_WithoutChannelId_ShouldBeMergedByAddressIgnoringCaseSchemeAndSlash()
    {
        var list = SubscriptionListParser.Parse(
            "https://www.youtube.com/@Same\nhttp://www.youtube.com/@same/\nhttps://www.youtube.com/@other", null);

        list.Candidates.Select(c => c.Url).Should().Equal("https://www.youtube.com/@Same", "https://www.youtube.com/@other");
    }

    [Fact]
    public void FromUrls_ShouldMakeACandidateOfEveryLineEvenWhenItIsNotAnAddress()
    {
        var candidates = SubscriptionListParser.FromUrls(["https://www.youtube.com/@one", "nonsense", "https://www.youtube.com/playlist?list=PL1"]);

        candidates.Select(c => (c.Kind, c.Url)).Should().Equal(
            (SubscriptionKind.Channel, "https://www.youtube.com/@one"),
            (SubscriptionKind.Channel, "nonsense"),
            (SubscriptionKind.Playlist, "https://www.youtube.com/playlist?list=PL1"));
    }

    [Theory]
    [InlineData('|')]
    [InlineData(',')]
    public void TartubeCsv_ShouldGiveItsChannelsAndPlaylists_WithoutTheVideosAndFolders(char separator)
    {
        var text = """
            folder|Lectures|||||
            channel|One|https://www.youtube.com/@one/videos|Lectures||
            video|A talk|https://www.youtube.com/watch?v=aaaaaaaaaaa|One|aaaaaaaaaaa|A talk.mp4
            playlist|List|https://www.youtube.com/playlist?list=PLone|||
            video|No address||List||
            channel|folder|https://www.youtube.com/@two|||
            """.Replace('|', separator);

        var list = SubscriptionListParser.Parse(text, "tartube_db_export.csv");

        list.Candidates.Select(c => (c.Kind, c.Url, c.Title, c.LineNumber)).Should().Equal(
            (SubscriptionKind.Channel, "https://www.youtube.com/@one/videos", "One", 2),
            (SubscriptionKind.Playlist, "https://www.youtube.com/playlist?list=PLone", "List", 4),
            (SubscriptionKind.Channel, "https://www.youtube.com/@two", "folder", 6));
        list.Unreadable.Should().BeEmpty();
    }
}
