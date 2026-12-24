using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Xunit;
using DownloadPriority = MakeItOffline.Avalonia.Models.DownloadPriority;
using QueueStatus = MakeItOffline.Avalonia.Models.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>SC13: schedules due together, their priority and running alone; SC3: library folders as targets.</summary>
public class ScheduleOverlapTests
{
    private static readonly DateTime Due = new(2026, 12, 18, 3, 0, 0, DateTimeKind.Utc);

    private static ScheduledDownload Schedule(int id, SchedulePriority priority = SchedulePriority.Normal, bool exclusive = false,
        int minutesLate = 0) => new()
        {
            Id = id,
            Name = $"Schedule {id}",
            Priority = priority,
            Exclusive = exclusive,
            NextRunTime = Due.AddMinutes(-minutesLate)
        };

    [Fact]
    public void Plan_ShouldRunHigherPrioritiesFirst_ThenTheLongestDue()
    {
        var plan = ScheduleOverlap.Plan([
            Schedule(1, SchedulePriority.Low),
            Schedule(2),
            Schedule(3, SchedulePriority.High),
            Schedule(4, minutesLate: 10)
        ]);

        plan.Run.Select(s => s.Id).Should().Equal(3, 4, 2, 1);
        plan.Skipped.Should().BeEmpty();
    }

    [Fact]
    public void Plan_ShouldRunOnlyTheFirstOfTheSchedulesThatRunAlone()
    {
        var plan = ScheduleOverlap.Plan([
            Schedule(1, exclusive: true),
            Schedule(2, SchedulePriority.High, exclusive: true),
            Schedule(3),
            Schedule(4, SchedulePriority.Low, exclusive: true)
        ]);

        plan.Run.Select(s => s.Id).Should().Equal(2, 3);
        plan.Skipped.Select(s => s.Id).Should().Equal(1, 4);
    }

    [Theory]
    [InlineData(SchedulePriority.High, DownloadPriority.High)]
    [InlineData(SchedulePriority.Normal, DownloadPriority.Normal)]
    [InlineData(SchedulePriority.Low, DownloadPriority.Low)]
    public void DownloadPriorityOf_ShouldQueueItsDownloadsAtItsPriority(SchedulePriority schedule, DownloadPriority download)
    {
        ScheduleOverlap.DownloadPriorityOf(schedule).Should().Be(download);
    }

    [Theory]
    [InlineData(QueueStatus.Queued, true)]
    [InlineData(QueueStatus.Downloading, true)]
    [InlineData(QueueStatus.Paused, false)]
    [InlineData(QueueStatus.Complete, false)]
    [InlineData(QueueStatus.Failed, false)]
    public void IsQueueBusy_ShouldCountRunningAndWaitingDownloads(QueueStatus status, bool busy)
    {
        var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=busy", Status = status };

        ScheduleOverlap.IsQueueBusy([item]).Should().Be(busy);
        ScheduleOverlap.IsQueueBusy([]).Should().BeFalse();
    }

    [Fact]
    public void SubtreeIds_ShouldHoldTheFolderAndAllItsSubfolders()
    {
        (int, int?)[] folders = [(1, null), (2, 1), (3, 2), (4, null), (5, 4), (6, 1)];

        LibraryFolderTree.SubtreeIds(folders, 1).Should().BeEquivalentTo([1, 2, 3, 6]);
        LibraryFolderTree.SubtreeIds(folders, 3).Should().BeEquivalentTo([3]);
        LibraryFolderTree.SubtreeIds(folders, 99).Should().BeEmpty();
    }

    [Fact]
    public void ChosenFolders_ShouldBeKeptApartFromChannelsAndPlaylists()
    {
        var schedule = new ScheduledDownload
        {
            Name = "Folders",
            TargetKind = ScheduleTargetKind.Chosen,
            NextRunTime = DateTime.UtcNow.AddDays(1),
            Targets =
            [
                new ScheduledDownloadTarget { ChannelId = 7 },
                new ScheduledDownloadTarget { FolderId = 3 }
            ]
        };

        schedule.ChosenTargets.Should().Equal([(7, (int?)null)]);
        schedule.ChosenFolders.Should().Equal(3);
        schedule.IsValid().Should().BeTrue();
    }

    [Fact]
    public void IsValid_ShouldAcceptASchedulesOfOnlyALibraryFolder()
    {
        var schedule = new ScheduledDownload
        {
            Name = "Only a folder",
            TargetKind = ScheduleTargetKind.Chosen,
            NextRunTime = DateTime.UtcNow.AddDays(1),
            Targets = [new ScheduledDownloadTarget { FolderId = 3 }]
        };

        schedule.ChosenTargets.Should().BeEmpty();
        schedule.IsValid().Should().BeTrue();
    }

    [Fact]
    public void Running_ShouldSetHowTheBatchRuns()
    {
        var limits = BatchLimits.None.Running(2, 500, DownloadPriority.High);

        limits.MaxAtOnce.Should().Be(2);
        limits.SpeedLimitKbps.Should().Be(500);
        limits.Priority.Should().Be(DownloadPriority.High);
        limits.HasStopLimits.Should().BeFalse();
        limits.IsOff.Should().BeFalse();
        limits.DescribeRunning().Should().Be("2 at once, 500 KB/s, high priority");
        BatchLimits.None.Running(null, 0, DownloadPriority.Normal).IsOff.Should().BeTrue();
        BatchLimits.None.DescribeRunning().Should().Be("as usual");
    }

    [Fact]
    public void MayStart_ShouldKeepTheNumberAtOnce()
    {
        var limits = BatchLimits.None.Running(1, null, DownloadPriority.Normal);
        var running = new DownloadItem { Url = "https://www.youtube.com/watch?v=a", Status = QueueStatus.Downloading };
        var waiting = new DownloadItem { Url = "https://www.youtube.com/watch?v=b", Status = QueueStatus.Queued };

        BatchLimiter.MayStart(limits, [running, waiting]).Should().BeFalse();
        running.Status = QueueStatus.Complete;
        BatchLimiter.MayStart(limits, [running, waiting]).Should().BeTrue();
    }

    [Fact]
    public void ApplyOwnSpeedLimit_ShouldReplaceTheSpeedLimitOfSettings()
    {
        var options = new YoutubeDLSharp.Options.OptionSet();
        options.AddCustomOption("--limit-rate", "100K");

        DownloadService.ApplyOwnSpeedLimit(options, new DownloadItem { Url = "https://www.youtube.com/watch?v=x", SpeedLimitKbps = 750 }, new AppSettings());

        options.ToString().Should().Contain("--limit-rate \"750K\"").And.NotContain("100K");
    }

    [Theory]
    [InlineData(null, "200K")]
    [InlineData(2, "400K")]
    [InlineData(10, "200K")]
    public void ApplyOwnSpeedLimit_ForAllDownloads_ShouldDivideByTheNumberThatMayRunAtOnce(int? ofTheSchedule, string expected)
    {
        var settings = new AppSettings { MaxConcurrentDownloads = 4 };
        settings.Bandwidth.LimitIsForAllDownloads = true;
        var options = new YoutubeDLSharp.Options.OptionSet();

        DownloadService.ApplyOwnSpeedLimit(options,
            new DownloadItem { Url = "https://www.youtube.com/watch?v=x", SpeedLimitKbps = 800, BatchDownloadsAtOnce = ofTheSchedule }, settings);

        options.ToString().Should().Contain($"--limit-rate \"{expected}\"");
    }

    [Fact]
    public void ApplyOwnSpeedLimit_ShouldLeaveTheOptionsWithoutOne()
    {
        var options = new YoutubeDLSharp.Options.OptionSet();
        options.AddCustomOption("--limit-rate", "100K");

        DownloadService.ApplyOwnSpeedLimit(options, new DownloadItem { Url = "https://www.youtube.com/watch?v=x" }, new AppSettings());

        options.ToString().Should().Contain("100K");
    }
}
