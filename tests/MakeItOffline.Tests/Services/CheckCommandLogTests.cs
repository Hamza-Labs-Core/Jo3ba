using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Tests.Services;

/// <summary>What a check's terminal shows while a long list is read.</summary>
public class CheckCommandLogTests
{
    private static string Page(int page) => $"[youtube:tab] UCBR8-60-B28hp2BmDPdntcQ page {page}: Downloading API JSON";

    [Fact]
    public void Step_ShouldShowThePageAndAboutHowManyVideos()
    {
        var lines = new List<string>();
        var log = new CheckCommandLog(lines.Add, new AppSettings()) { ProgressEvery = TimeSpan.Zero };

        log.Step("[youtube:tab] @YouTube/videos: Downloading webpage");
        log.Step("[download] Downloading item 4 of 150");
        log.Step(Page(12));

        lines.Should().ContainSingle().Which.Should().Contain("page 12").And.Contain("360");
    }

    [Fact]
    public void Step_ShouldNotShowEveryPage_ButTheFirstOneAfterAChangeOfServer()
    {
        var lines = new List<string>();
        var log = new CheckCommandLog(lines.Add, new AppSettings()) { ProgressEvery = TimeSpan.FromHours(1) };

        log.Step(Page(1));
        log.Step(Page(2));
        lines.Should().BeEmpty();

        log.Note("another server");
        log.Step(Page(3));
        log.Step(Page(4));
        lines.Should().HaveCount(2);
        lines[1].Should().Contain("page 3");
    }
}
