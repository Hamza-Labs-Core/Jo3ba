using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Xunit;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Tests.Services;

/// <summary>Settings → Downloads → the waits yt-dlp makes, turned into yt-dlp options, and their checks.</summary>
public class PacingArgumentsTests
{
    private static readonly string[] SleepInterval = ["--sleep-interval", "--min-sleep-interval"];

    [Fact]
    public void Apply_AddsNothing_WhenTheWaitsAreEmptyOrZero()
    {
        var options = new OptionSet();

        PacingArguments.Apply(options, new DownloadPacing()).Should().BeEmpty();
        PacingArguments.Apply(options, new DownloadPacing { SleepRequestsSeconds = 0, SleepIntervalSeconds = 0 }).Should().BeEmpty();

        YtDlpArgs.Values(options, "--sleep-requests").Should().BeEmpty();
        YtDlpArgs.Values(options, SleepInterval).Should().BeEmpty();
        YtDlpArgs.Values(options, "--max-sleep-interval").Should().BeEmpty();
    }

    [Fact]
    public void Apply_AddsTheSubtitleWait_UnlessTheProfileSetsIt()
    {
        var options = new OptionSet();
        var pacing = new DownloadPacing { SleepSubtitlesSeconds = 3 };

        PacingArguments.Apply(options, pacing).Should().Equal("--sleep-subtitles 3");
        YtDlpArgs.Values(options, "--sleep-subtitles").Should().Equal("3");
        PacingArguments.Apply(new OptionSet(), pacing, "--sleep-subtitles 9").Should().BeEmpty();

        pacing.SleepSubtitlesSeconds = DownloadPacing.MaxWaitSeconds + 1;
        PacingArguments.Describe(pacing).Should().NotBeNull();
        PacingArguments.Apply(new OptionSet(), pacing).Should().BeEmpty();
    }

    [Fact]
    public void Apply_AddsTheWaits_AndARandomRangeWhenTheLongestIsLonger()
    {
        var options = new OptionSet();
        var pacing = new DownloadPacing { SleepRequestsSeconds = 2, SleepIntervalSeconds = 5, MaxSleepIntervalSeconds = 30 };

        PacingArguments.Apply(options, pacing).Should().Equal("--sleep-requests 2", "--sleep-interval 5", "--max-sleep-interval 30");

        YtDlpArgs.Values(options, "--sleep-requests").Should().Equal("2");
        YtDlpArgs.Values(options, SleepInterval).Should().Equal("5");
        YtDlpArgs.Values(options, "--max-sleep-interval").Should().Equal("30");
    }

    [Fact]
    public void Apply_LeavesOutALongestWaitThatIsNotLonger()
    {
        var options = new OptionSet();

        PacingArguments.Apply(options, new DownloadPacing { SleepIntervalSeconds = 10, MaxSleepIntervalSeconds = 10 });

        YtDlpArgs.Values(options, SleepInterval).Should().Equal("10");
        YtDlpArgs.Values(options, "--max-sleep-interval").Should().BeEmpty("yt-dlp refuses a longest wait that is not longer");
    }

    [Fact]
    public void Apply_AProfilesExtraArgumentsWin()
    {
        var options = new OptionSet();
        var pacing = new DownloadPacing { SleepRequestsSeconds = 2, SleepIntervalSeconds = 5, MaxSleepIntervalSeconds = 30 };

        PacingArguments.Apply(options, pacing, "--sleep-interval=60 --sleep-requests 1").Should().BeEmpty();

        YtDlpArgs.Values(options, "--sleep-requests").Should().BeEmpty();
        YtDlpArgs.Values(options, SleepInterval).Should().BeEmpty();
    }

    [Fact]
    public void Describe_RefusesWaitsThatDoNotFitTogether()
    {
        PacingArguments.Describe(new DownloadPacing { SleepIntervalSeconds = 5, MaxSleepIntervalSeconds = 30 }).Should().BeNull();
        PacingArguments.Describe(new DownloadPacing { MaxSleepIntervalSeconds = 30 }).Should().NotBeNull();
        PacingArguments.Describe(new DownloadPacing { SleepIntervalSeconds = 30, MaxSleepIntervalSeconds = 5 }).Should().NotBeNull();
        PacingArguments.Describe(new DownloadPacing { SleepRequestsSeconds = DownloadPacing.MaxWaitSeconds + 1 }).Should().NotBeNull();
    }

    [Fact]
    public void DescribeStall_RefusesMinutesAndRestartsOutOfRange()
    {
        PacingArguments.DescribeStall(new DownloadPacing()).Should().BeNull("5 minutes and 3 restarts are the defaults");
        PacingArguments.DescribeStall(new DownloadPacing { StallMinutes = 0 }).Should().NotBeNull();
        PacingArguments.DescribeStall(new DownloadPacing { MaxStallRestarts = 0 }).Should().NotBeNull();
        PacingArguments.DescribeStall(new DownloadPacing { MaxStallRestarts = DownloadPacing.MaxRestartsLimit + 1 }).Should().NotBeNull();
    }

    [Fact]
    public void SettingsValidator_ReportsALongestPauseBelowThePause_AndBadWaits()
    {
        var settings = new AppSettings { DelayBetweenDownloadsMs = 5000, DelayBetweenDownloadsMaxMs = 2000 };
        settings.Pacing.MaxSleepIntervalSeconds = 9;

        var fields = new SettingsValidator().Validate(settings).Select(p => p.Field).ToList();

        fields.Should().Contain(SettingsFields.DownloadPause).And.Contain(SettingsFields.YtDlpWaits);
        fields.Should().NotContain(SettingsFields.StalledDownloads);
    }

    [Fact]
    public void SettingsValidator_ChecksTheStallValuesOnlyWhileRestartingIsOn()
    {
        var settings = new AppSettings();
        settings.Pacing.StallMinutes = 0;

        new SettingsValidator().Validate(settings).Select(p => p.Field).Should().Contain(SettingsFields.StalledDownloads);

        settings.Pacing.RestartStalledDownloads = false;
        new SettingsValidator().Validate(settings).Select(p => p.Field).Should().NotContain(SettingsFields.StalledDownloads);
    }

    [Theory]
    [InlineData(1000, 0, 1000, 1000)]
    [InlineData(1000, 500, 1000, 1000)]
    [InlineData(1000, 3000, 1000, 3000)]
    [InlineData(0, 0, 0, 0)]
    public void PickPause_IsFixed_OrRandomBetweenTheTwo(int min, int max, int low, int high)
    {
        var random = new System.Random(7);
        for (var i = 0; i < 50; i++)
            DownloadThrottleService.PickPauseMs(min, max, random).Should().BeInRange(low, high);
    }

    [Fact]
    public void PickPause_UsesTheWholeRange()
    {
        var random = new System.Random(11);
        var pauses = Enumerable.Range(0, 200).Select(_ => DownloadThrottleService.PickPauseMs(0, 10, random)).ToHashSet();

        pauses.Should().Contain(0).And.Contain(10);
    }
}
