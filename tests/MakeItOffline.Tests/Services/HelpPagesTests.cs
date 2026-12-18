using System.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>The help pages in the app (ST8): the user guide, built in and split at its headings.</summary>
public sealed class HelpPagesTests
{
    private const string Guide = """
        # Jo3ba User Guide

        Intro that belongs to no section.

        ## Contents

        - [Install](#install)

        ## Install

        Download the **archive** from [the releases page](https://example.com) and run `Jo3ba`.

        ![screenshot](shot.png)

        ### Livestreams

        | Setting | What it does |
        |---|---|
        | Watch | Checks <b>live</b> |

        ```
        # not a heading
        mio open queue
        ```

        ## Livestreams

        1. First step
        > A note.
        """;

    [Fact]
    public void Parse_ShouldSplitAtTheHeadingsAndLeaveOutTheTitleAndContents()
    {
        var sections = HelpPages.Parse(Guide);

        sections.Select(s => s.Title).Should().Equal("Install", "Livestreams", "Livestreams");
        sections.Select(s => s.Level).Should().Equal(2, 3, 2);
        sections[1].IsPart.Should().BeTrue();
    }

    [Fact]
    public void Parse_ShouldGiveRepeatedHeadingsGitHubsNumberedAnchors()
    {
        var sections = HelpPages.Parse(Guide);

        sections.Select(s => s.Anchor).Should().Equal("install", "livestreams", "livestreams-1");
        sections[2].OnlineUrl.Should().Be(HelpPages.GuideUrl + "#livestreams-1");
    }

    [Fact]
    public void Parse_ShouldTurnMarkdownIntoPlainText()
    {
        var sections = HelpPages.Parse(Guide);

        sections[0].Text.Should().Be("Download the archive from the releases page and run Jo3ba.");
        sections[1].Text.Should().Contain("Setting  ·  What it does").And.Contain("Watch  ·  Checks live")
            .And.NotContain("---").And.Contain("# not a heading").And.Contain("mio open queue");
        sections[2].Text.Should().Contain("•  First step").And.Contain("A note.");
    }

    [Theory]
    [InlineData("Network: cookies, logins, proxy, VPN and mirrors", "network-cookies-logins-proxy-vpn-and-mirrors")]
    [InlineData("A video's menu", "a-videos-menu")]
    [InlineData("Timestamps, clips and slices", "timestamps-clips-and-slices")]
    [InlineData("yt-dlp is not found", "yt-dlp-is-not-found")]
    public void Anchor_ShouldMatchGitHub(string heading, string anchor)
    {
        HelpPages.Anchor(heading).Should().Be(anchor);
    }

    [Fact]
    public void Find_ShouldNeedEveryWordInTheTitleOrText()
    {
        var sections = HelpPages.Parse(Guide);

        HelpPages.Find(sections, null).Should().HaveCount(3);
        HelpPages.Find(sections, "ARCHIVE releases").Select(s => s.Title).Should().Equal("Install");
        HelpPages.Find(sections, "livestreams step").Select(s => s.Anchor).Should().Equal("livestreams-1");
        HelpPages.Find(sections, "missing").Should().BeEmpty();
    }

    [Fact]
    public void Sections_ShouldComeFromTheGuideBuiltIntoTheProgram()
    {
        var sections = HelpPages.Sections;

        sections.Should().Contain(s => s.Title == "Download videos");
        sections.Should().Contain(s => s.Title == "Troubleshooting");
        sections.Should().NotContain(s => s.Title == "Contents");
        sections.Should().OnlyContain(s => s.Anchor.Length > 0);
    }
}
