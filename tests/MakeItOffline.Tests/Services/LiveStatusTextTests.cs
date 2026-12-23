using System;
using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Import;
using Xunit;
using YoutubeDLSharp.Metadata;

namespace MakeItOffline.Tests.Services;

public class LiveStatusTextTests
{
    [Theory]
    [InlineData(LiveStatus.IsUpcoming, VideoLiveStatus.Upcoming)]
    [InlineData(LiveStatus.IsLive, VideoLiveStatus.Live)]
    [InlineData(LiveStatus.WasLive, VideoLiveStatus.WasLive)]
    [InlineData(LiveStatus.PostLive, VideoLiveStatus.PostLive)]
    [InlineData(LiveStatus.NotLive, VideoLiveStatus.NotLive)]
    [InlineData(LiveStatus.None, VideoLiveStatus.NotLive)]
    public void YtDlpLiveStatus_ShouldMapToTheVideosLiveStatus(LiveStatus status, VideoLiveStatus expected)
    {
        LiveStatusText.FromVideoData(new VideoData { LiveStatus = status }).Should().Be(expected);
    }

    [Fact]
    public void OlderFields_ShouldStillTellALiveOrFinishedStream()
    {
        LiveStatusText.FromVideoData(new VideoData { IsLive = true }).Should().Be(VideoLiveStatus.Live);
        LiveStatusText.FromVideoData(new VideoData { WasLive = true }).Should().Be(VideoLiveStatus.WasLive);
    }

    [Fact]
    public void UpcomingEntry_ShouldStartAtItsReleaseTime()
    {
        var release = new DateTime(2026, 12, 1, 18, 0, 0, DateTimeKind.Utc);
        var data = new VideoData { LiveStatus = LiveStatus.IsUpcoming, ReleaseTimestamp = release };

        LiveStatusText.StartsAt(data, VideoLiveStatus.Upcoming).Should().Be(release);
        LiveStatusText.StartsAt(data, VideoLiveStatus.Live).Should().BeNull("only an upcoming stream has a start time");
    }

    [Fact]
    public void Badges_ShouldSayWhatKindOfStreamItIs()
    {
        var start = new DateTime(2026, 12, 1, 18, 0, 0, DateTimeKind.Utc);

        LiveStatusText.Badge(VideoLiveStatus.Upcoming, start).Should().Be($"Upcoming · starts {start.ToLocalTime():ddd HH:mm}");
        LiveStatusText.Badge(VideoLiveStatus.Upcoming, null).Should().Be("Upcoming");
        LiveStatusText.Badge(VideoLiveStatus.Live, null).Should().Be("● Live");
        LiveStatusText.Badge(VideoLiveStatus.WasLive, null).Should().Be("Was live");
        LiveStatusText.Badge(VideoLiveStatus.PostLive, null).Should().Be("Was live", "a stream still being processed has finished");
        LiveStatusText.Badge(VideoLiveStatus.NotLive, null).Should().BeNull();
    }

    [Fact]
    public void CheckLabels_ShouldMarkStreamsInTheCheckOutput()
    {
        var start = new DateTime(2026, 12, 1, 18, 0, 0, DateTimeKind.Utc);

        LiveStatusText.CheckLabel(VideoLiveStatus.Upcoming, start).Should().Be($"UPCOMING (starts {start.ToLocalTime():HH:mm})");
        LiveStatusText.CheckLabel(VideoLiveStatus.Live, null).Should().Be("LIVE");
        LiveStatusText.CheckLabel(VideoLiveStatus.WasLive, null).Should().Be("WAS LIVE");
        LiveStatusText.CheckLabel(VideoLiveStatus.NotLive, null).Should().BeNull();
    }

    [Theory]
    [InlineData("ERROR: [youtube] abc: This live event will begin in 60 minutes.", 60)]
    [InlineData("ERROR: [youtube] abc: This live event will begin in 2 hours.", 120)]
    [InlineData("ERROR: [youtube] abc: Premieres in 3 days", 4320)]
    public void NotStartedErrors_ShouldBeReadWithTheirStartTime(string line, int minutes)
    {
        var now = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

        LiveStatusText.IsNotStartedError([line], now, out var startsAt).Should().BeTrue();
        startsAt.Should().Be(now.AddMinutes(minutes));
    }

    [Fact]
    public void OtherErrors_ShouldNotBeReadAsNotStarted()
    {
        LiveStatusText.IsNotStartedError(["ERROR: [youtube] abc: Video unavailable"], DateTime.UtcNow, out _).Should().BeFalse();
        LiveStatusText.IsNotStartedError(["ERROR: [youtube] abc: This live event will begin in a few moments."], DateTime.UtcNow, out var soon)
            .Should().BeTrue();
        soon.Should().BeNull();
    }

    [Theory]
    [InlineData(0, false, VideoLiveStatus.NotLive)]
    [InlineData(1, false, VideoLiveStatus.Upcoming)]
    [InlineData(2, false, VideoLiveStatus.Live)]
    [InlineData(0, true, VideoLiveStatus.WasLive)]
    [InlineData(null, null, VideoLiveStatus.NotLive)]
    public void TartubeLiveMode_ShouldMapToTheLiveStatus(int? liveMode, bool? wasLive, VideoLiveStatus expected)
    {
        TartubeDataMapper.MapLiveStatus(liveMode, wasLive).Should().Be(expected);
    }

    [Theory]
    [InlineData(1, false, VideoLiveStatus.Upcoming)]
    [InlineData(2, false, VideoLiveStatus.Live)]
    [InlineData(0, true, VideoLiveStatus.WasLive)]
    public void TartubeImport_ShouldStoreTheLiveStatusAndNoError(int liveMode, bool wasLive, VideoLiveStatus expected)
    {
        var source = new MakeItOffline.Avalonia.Models.Import.TartubeMediaObject
        {
            Type = "video",
            Name = "A stream",
            Source = "https://www.youtube.com/watch?v=stream00001",
            LiveMode = liveMode,
            WasLiveFlag = wasLive
        };

        var video = new TartubeDataMapper().MapVideo(source, null);

        video.LiveStatus.Should().Be(expected);
        video.ErrorMessage.Should().BeNull("a livestream is not an error");
    }
}
