using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using MakeItOffline.Tests.Helpers;
using DownloadPriority = MakeItOffline.Avalonia.Models.DownloadPriority;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Schedules with several channels and playlists, all subscriptions, check only, At startup, every N and weekdays
/// (issue plan 02, story 4), and their own batch limits (story 7).
/// </summary>
public sealed class ScheduleTargetsTests : IDisposable
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly ScheduledDownloadRepository _repository;
    private readonly Mock<IDownloadQueueManager> _queue = new();
    private readonly Mock<IChannelCheckRunner> _runner = new();
    private readonly Mock<ISubscriptionService> _subscriptions = new();
    private readonly AppSettings _settings = new();
    private readonly List<string> _checked = new();
    private DateTime _now = new(2026, 12, 1, 9, 30, 0, DateTimeKind.Utc);

    public ScheduleTargetsTests()
    {
        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _repository = new ScheduledDownloadRepository(new TestDbContextFactory(options));
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    private SchedulerService Scheduler(IFolderRepository? folders = null, Func<bool>? updating = null) => new(_repository, _queue.Object, _runner.Object, updating ?? (() => false), () => _now, action =>
    {
        action();
        return Task.CompletedTask;
    }, _subscriptions.Object, _settings, folders: folders);

    private FolderRepository Folders() => new(new TestDbContextFactory(
        new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options));

    private async Task<Folder> AddFolderAsync(string name, Action<Folder>? configure = null)
    {
        var folder = new Folder { Name = name, CreatedAt = DateTime.UtcNow };
        configure?.Invoke(folder);
        _context.Folders.Add(folder);
        await _context.SaveChangesAsync();
        return folder;
    }

    private void GivenDownloads(params MakeItOffline.Avalonia.Models.DownloadStatus[] statuses) =>
        _queue.SetupGet(q => q.QueueItems).Returns(new System.Collections.ObjectModel.ObservableCollection<DownloadItem>(
            statuses.Select((status, i) => new DownloadItem { Url = $"https://www.youtube.com/watch?v=running{i}", Status = status })));

    private async Task<Channel> AddChannelAsync(string name)
    {
        var channel = new Channel { Name = name, Url = $"https://www.youtube.com/@{name.Replace(" ", "")}", IsSubscribed = true, CreatedAt = DateTime.UtcNow };
        _context.Channels.Add(channel);
        await _context.SaveChangesAsync();
        return channel;
    }

    private async Task<Playlist> AddPlaylistAsync(string name)
    {
        var playlist = new Playlist { Name = name, Url = $"https://www.youtube.com/playlist?list={name.Replace(" ", "")}", IsSubscribed = true, CreatedAt = DateTime.UtcNow };
        _context.Playlists.Add(playlist);
        await _context.SaveChangesAsync();
        return playlist;
    }

    /// <summary>Every check finds these videos, named after the channel or playlist, and is recorded in order.</summary>
    private void GivenChecksFind(int count, CheckTrigger trigger = CheckTrigger.Schedule, Action? onCheck = null, bool countFinds = false)
    {
        ChannelCheckRun Run(string name, LimitedRun? limited = null)
        {
            onCheck?.Invoke();
            for (var i = 0; countFinds && i < count; i++)
                limited?.CountFound();
            _checked.Add(name);
            var videos = Enumerable.Range(1, count).Select(i => new Video { Url = $"https://www.youtube.com/watch?v={name}{i}", Title = $"{name} {i}" }).ToList();
            var operation = new OperationHistoryEntry { Title = $"Check {name}" };
            operation.AddFoundVideos(videos);
            return new ChannelCheckRun(operation, new ChannelCheckResult { Success = true, NewVideos = videos });
        }

        _runner.Setup(r => r.CheckChannelAsync(It.IsAny<int>(), trigger, It.IsAny<CancellationToken>())).ReturnsAsync((int id, CheckTrigger _, CancellationToken _) => Run($"channel{id}"));
        _runner.Setup(r => r.CheckPlaylistAsync(It.IsAny<int>(), trigger, It.IsAny<CancellationToken>())).ReturnsAsync((int id, CheckTrigger _, CancellationToken _) => Run($"playlist{id}"));
        _runner.Setup(r => r.CheckChannelAsync(It.IsAny<int>(), trigger, It.IsAny<LimitedRun>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int id, CheckTrigger _, LimitedRun limited, CancellationToken _) => Run($"channel{id}", limited));
        _runner.Setup(r => r.CheckPlaylistAsync(It.IsAny<int>(), trigger, It.IsAny<LimitedRun>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int id, CheckTrigger _, LimitedRun limited, CancellationToken _) => Run($"playlist{id}", limited));
    }

    private Task<ScheduledDownload> AddScheduleAsync(Action<ScheduledDownload> configure)
    {
        var schedule = new ScheduledDownload
        {
            Name = "Nightly",
            ScheduleType = ScheduleType.Daily,
            NextRunTime = _now.AddMinutes(-1),
            CreatedAt = DateTime.UtcNow
        };
        configure(schedule);
        return _repository.AddAsync(schedule);
    }

    // ===== Times =====

    [Fact]
    public void Interval_ShouldRunAWholeNumberOfIntervalsAfterItsStart()
    {
        var start = new DateTime(2026, 12, 1, 2, 0, 0, DateTimeKind.Utc);

        SchedulerService.NextIntervalAfter(start, 360, start.AddHours(7.5)).Should().Be(start.AddHours(12));
        SchedulerService.NextIntervalAfter(start, 360, start.AddDays(30).AddMinutes(1)).Should().Be(start.AddDays(30).AddHours(6), "missed runs are made up once");
        SchedulerService.NextIntervalAfter(start.AddDays(1), 360, start).Should().Be(start.AddDays(1), "a start still to come is the next run");
    }

    [Fact]
    public void Weekdays_ShouldRunOnTheTickedDaysAtTheTimeIncludingLaterToday()
    {
        // Tuesday 1 December 2026; 02:00 on Monday, Wednesday and Friday, and Tuesday later today
        var anchor = new DateTime(2026, 11, 30, 2, 0, 0, DateTimeKind.Utc);
        var days = ScheduleWeekdays.Monday | ScheduleWeekdays.Wednesday | ScheduleWeekdays.Friday;

        SchedulerService.NextWeekdayAfter(anchor, days, new DateTime(2026, 12, 1, 1, 0, 0, DateTimeKind.Utc), Utc)
            .Should().Be(new DateTime(2026, 12, 2, 2, 0, 0, DateTimeKind.Utc));
        SchedulerService.NextWeekdayAfter(anchor, days | ScheduleWeekdays.Tuesday, new DateTime(2026, 12, 1, 1, 0, 0, DateTimeKind.Utc), Utc)
            .Should().Be(new DateTime(2026, 12, 1, 2, 0, 0, DateTimeKind.Utc), "today, later");
        SchedulerService.NextWeekdayAfter(anchor, days, new DateTime(2026, 12, 4, 3, 0, 0, DateTimeKind.Utc), Utc)
            .Should().Be(new DateTime(2026, 12, 7, 2, 0, 0, DateTimeKind.Utc), "Friday has passed, next is Monday");
    }

    [Fact]
    public void Descriptions_ShouldSayWhenAndWhat()
    {
        new ScheduledDownload { Name = "x", ScheduleType = ScheduleType.Interval, IntervalMinutes = 360, TargetKind = ScheduleTargetKind.All, Mode = ScheduleMode.CheckOnly }
            .Description.Should().Be("Every 6 hours · Check only");
        new ScheduledDownload { Name = "x", ScheduleType = ScheduleType.AtStartup, TargetKind = ScheduleTargetKind.All, IsEnabled = true }
            .Should().BeEquivalentTo(new { Description = "When the app starts · Check and download", NextRunDisplay = "Next: when the app starts", Target = "All channels and playlists" });
        ScheduledDownload.DescribeInterval(90).Should().Be("Every 90 minutes");
        ScheduledDownload.DescribeInterval(2880).Should().Be("Every 2 days");
    }

    // ===== Runs =====

    [Fact]
    public async Task All_ShouldCheckTheSubscriptionsAsTheyAreWhenItRunsEachAsItsOwnOperationInTurn()
    {
        GivenChecksFind(1, CheckTrigger.CheckOnlySchedule);
        var channels = new List<Channel> { new() { Id = 1, Name = "B channel", Url = "u1", IsSubscribed = true }, new() { Id = 2, Name = "A channel", Url = "u2", IsSubscribed = true } };
        _subscriptions.Setup(s => s.GetAllChannelSubscriptionsAsync()).ReturnsAsync(() => channels.ToList());
        _subscriptions.Setup(s => s.GetAllPlaylistSubscriptionsAsync()).ReturnsAsync([new Playlist { Id = 7, Name = "Lectures", Url = "p", IsSubscribed = true }]);
        var schedule = await AddScheduleAsync(s => { s.TargetKind = ScheduleTargetKind.All; s.Mode = ScheduleMode.CheckOnly; });
        var scheduler = Scheduler();

        (await scheduler.ExecuteScheduleAsync(schedule.Id, runNow: true)).Should().Be("Checked 3 of 3: 3 new videos wait for Download All on their checks");
        _checked.Should().Equal("channel2", "channel1", "playlist7");

        channels.Add(new Channel { Id = 3, Name = "C channel", Url = "u3", IsSubscribed = true });
        _checked.Clear();
        await scheduler.ExecuteScheduleAsync(schedule.Id, runNow: true);
        _checked.Should().Equal("channel2", "channel1", "channel3", "playlist7");
    }

    [Fact]
    public async Task CheckOnly_ShouldQueueNothingAndLeaveTheVideosOnTheOperation()
    {
        var channel = await AddChannelAsync("Quiet");
        OperationHistoryEntry? operation = null;
        _runner.Setup(r => r.CheckChannelAsync(channel.Id, CheckTrigger.CheckOnlySchedule, It.IsAny<CancellationToken>())).ReturnsAsync(() =>
        {
            operation = new OperationHistoryEntry();
            var videos = new List<Video> { new() { Url = "https://www.youtube.com/watch?v=a", Title = "a" }, new() { Url = "https://www.youtube.com/watch?v=b", Title = "b" } };
            operation.AddFoundVideos(videos);
            return new ChannelCheckRun(operation, new ChannelCheckResult { Success = true, NewVideos = videos });
        });
        var schedule = await AddScheduleAsync(s =>
        {
            s.Targets = [new ScheduledDownloadTarget { ChannelId = channel.Id }];
            s.Mode = ScheduleMode.CheckOnly;
        });

        (await Scheduler().ExecuteScheduleAsync(schedule.Id)).Should().Be("Found 2 new videos: Download All on its check");

        _queue.VerifyNoOtherCalls();
        operation!.FoundVideos.Should().HaveCount(2);
    }

    [Fact]
    public async Task ChosenTargets_ShouldCheckEachChannelAndPlaylistAndSkipARemovedOne()
    {
        GivenChecksFind(1);
        var first = await AddChannelAsync("First");
        var gone = await AddChannelAsync("Gone");
        var playlist = await AddPlaylistAsync("Lectures");
        var schedule = await AddScheduleAsync(s => s.Targets =
        [
            new ScheduledDownloadTarget { ChannelId = first.Id },
            new ScheduledDownloadTarget { ChannelId = gone.Id },
            new ScheduledDownloadTarget { PlaylistId = playlist.Id }
        ]);
        _context.Channels.Remove(gone);
        await _context.SaveChangesAsync();

        var result = await Scheduler().ExecuteScheduleAsync(schedule.Id);

        result.Should().Be("Checked 2 of 2: queued 2 of 2 videos");
        _checked.Should().Equal($"channel{first.Id}", $"playlist{playlist.Id}");
        _queue.Verify(q => q.AddToQueueAsync($"https://www.youtube.com/watch?v=playlist{playlist.Id}1", DownloadPriority.Normal), Times.Once);
        var saved = await _repository.GetByIdAsync(schedule.Id);
        saved!.Targets.Should().HaveCount(2, "a removed channel leaves its schedules");
        saved.IsEnabled.Should().BeTrue();
    }

    [Fact]
    public async Task AtStartup_ShouldRunOncePerLaunchAndNeverByTheClock()
    {
        GivenChecksFind(0, CheckTrigger.Startup);
        var channel = await AddChannelAsync("Startup");
        var schedule = await AddScheduleAsync(s =>
        {
            s.ScheduleType = ScheduleType.AtStartup;
            s.NextRunTime = ScheduledDownload.NotByTheClock;
            s.Targets = [new ScheduledDownloadTarget { ChannelId = channel.Id }];
        });
        var scheduler = Scheduler();

        await scheduler.ProcessSchedulesAsync();
        _checked.Should().BeEmpty("the clock does not run it");

        (await scheduler.RunStartupSchedulesAsync()).Should().Be(1);
        (await scheduler.RunStartupSchedulesAsync()).Should().Be(0, "once per launch");
        _checked.Should().ContainSingle();

        var saved = await _repository.GetByIdAsync(schedule.Id);
        saved!.IsEnabled.Should().BeTrue();
        saved.LastResult.Should().Be("No new videos");
        saved.NextRunTime.Should().Be(ScheduledDownload.NotByTheClock);
        (await Scheduler().RunStartupSchedulesAsync()).Should().Be(1, "the next launch runs it again");
    }

    [Fact]
    public async Task AtStartup_WithADelay_ShouldRunThoseMinutesAfterStartup_InOrderOfTheirDelays()
    {
        GivenChecksFind(0, CheckTrigger.Startup);
        var later = await AddChannelAsync("Later");
        var soon = await AddChannelAsync("Soon");
        var now = await AddChannelAsync("Now");
        await AddScheduleAsync(s =>
        {
            s.Name = "Later";
            s.ScheduleType = ScheduleType.AtStartup;
            s.StartDelayMinutes = 30;
            s.NextRunTime = ScheduledDownload.NotByTheClock;
            s.Targets = [new ScheduledDownloadTarget { ChannelId = later.Id }];
        });
        await AddScheduleAsync(s =>
        {
            s.Name = "Soon";
            s.ScheduleType = ScheduleType.AtStartup;
            s.StartDelayMinutes = 10;
            s.NextRunTime = ScheduledDownload.NotByTheClock;
            s.Targets = [new ScheduledDownloadTarget { ChannelId = soon.Id }];
        });
        await AddScheduleAsync(s =>
        {
            s.Name = "Now";
            s.ScheduleType = ScheduleType.AtStartup;
            s.NextRunTime = ScheduledDownload.NotByTheClock;
            s.Targets = [new ScheduledDownloadTarget { ChannelId = now.Id }];
        });
        var waits = new List<TimeSpan>();

        var ran = await Scheduler().RunStartupSchedulesAsync((time, _) =>
        {
            waits.Add(time);
            _now += time;
            return Task.CompletedTask;
        });

        ran.Should().Be(3);
        _checked.Should().Equal($"channel{now.Id}", $"channel{soon.Id}", $"channel{later.Id}");
        waits.Should().Equal(TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(20));
    }

    [Fact]
    public async Task AtStartup_SwitchedOffWhileItWaits_ShouldNotRun()
    {
        GivenChecksFind(0, CheckTrigger.Startup);
        var channel = await AddChannelAsync("Later");
        var schedule = await AddScheduleAsync(s =>
        {
            s.ScheduleType = ScheduleType.AtStartup;
            s.StartDelayMinutes = 5;
            s.NextRunTime = ScheduledDownload.NotByTheClock;
            s.Targets = [new ScheduledDownloadTarget { ChannelId = channel.Id }];
        });

        var ran = await Scheduler().RunStartupSchedulesAsync(async (_, _) =>
        {
            var saved = await _repository.GetByIdAsync(schedule.Id);
            saved!.IsEnabled = false;
            await _repository.UpdateAsync(saved);
        });

        ran.Should().Be(0);
        _checked.Should().BeEmpty();
    }

    [Fact]
    public void AtStartup_WithADelay_ShouldSaySo()
    {
        new ScheduledDownload { Name = "x", ScheduleType = ScheduleType.AtStartup, StartDelayMinutes = 15, TargetKind = ScheduleTargetKind.All, IsEnabled = true }
            .Should().BeEquivalentTo(new { Description = "15 minutes after the app starts · Check and download", NextRunDisplay = "Next: 15 minutes after the app starts" });
        ScheduledDownload.DescribeStartup(1).Should().Be("1 minute after the app starts");
    }

    [Fact]
    public async Task Interval_AfterARun_ShouldSetTheNextRunNIntervalsOn()
    {
        GivenChecksFind(0);
        var channel = await AddChannelAsync("Often");
        var start = _now.AddHours(-7);
        var schedule = await AddScheduleAsync(s =>
        {
            s.ScheduleType = ScheduleType.Interval;
            s.IntervalMinutes = 360;
            s.NextRunTime = start;
            s.Targets = [new ScheduledDownloadTarget { ChannelId = channel.Id }];
        });

        await Scheduler().ProcessSchedulesAsync();

        (await _repository.GetByIdAsync(schedule.Id))!.NextRunTime.Should().Be(start.AddHours(12));
    }

    [Fact]
    public async Task Migrate_ShouldTurnAnOldChannelScheduleIntoATargetAndAUrlScheduleIntoAUrlOne()
    {
        var channel = await AddChannelAsync("Old");
        var old = await _repository.AddAsync(new ScheduledDownload { Name = "Old channel", ChannelId = channel.Id, ScheduleType = ScheduleType.Daily, NextRunTime = _now.AddDays(1) });
        var url = await _repository.AddAsync(new ScheduledDownload { Name = "Old URL", Url = "https://www.youtube.com/watch?v=x", ScheduleType = ScheduleType.Daily, NextRunTime = _now.AddDays(1) });

        (await _repository.MigrateOldSchedulesAsync()).Should().Be(2);
        (await _repository.MigrateOldSchedulesAsync()).Should().Be(0);

        var migrated = await _repository.GetByIdAsync(old.Id);
        migrated!.ChannelId.Should().BeNull();
        migrated.Targets.Should().ContainSingle().Which.ChannelId.Should().Be(channel.Id);
        migrated.Target.Should().Be("Old");
        (await _repository.GetByIdAsync(url.Id))!.TargetKind.Should().Be(ScheduleTargetKind.Url);
    }

    // ===== Limits (story 7) =====

    [Fact]
    public void Limits_TheSchedulesOwnShouldOverrideSettingsAndEmptyFallsBack()
    {
        _settings.BatchStopAfterVideos = 20;
        _settings.BatchStopAfterMinutes = 60;
        var scheduler = Scheduler();

        scheduler.LimitsFor(new ScheduledDownload { Name = "x", LimitVideos = 2 }).Should().Be(new BatchLimits(2, 0, 60));
        scheduler.LimitsFor(new ScheduledDownload { Name = "x" }).Should().Be(new BatchLimits(20, 0, 60));
        scheduler.LimitsFor(new ScheduledDownload { Name = "x", LimitMinutes = 0, LimitMegabytes = 500 }).Should().Be(new BatchLimits(20, 500L * 1024 * 1024, 0));
    }

    /// <summary>A queue that opens a batch per run; <paramref name="added"/> gets the videos put in it.</summary>
    private List<DownloadBatch> GivenBatches(List<PendingDownload> added, Func<DownloadBatch, string?>? reached = null)
    {
        var batches = new List<DownloadBatch>();
        _queue.Setup(q => q.OpenBatchAsync(It.IsAny<BatchLimits>(), It.IsAny<DateTime>()))
            .ReturnsAsync((BatchLimits limits, DateTime started) =>
            {
                batches.Add(new DownloadBatch(limits, started) { IsQueueing = true });
                return batches[^1];
            });
        _queue.Setup(q => q.AddToBatchAsync(It.IsAny<DownloadBatch>(), It.IsAny<IReadOnlyList<PendingDownload>>()))
            .Returns((DownloadBatch batch, IReadOnlyList<PendingDownload> items) =>
            {
                added.AddRange(items);
                batch.Queued += items.Count;
                return Task.CompletedTask;
            });
        _queue.Setup(q => q.CloseBatchAsync(It.IsAny<DownloadBatch>()))
            .Returns((DownloadBatch batch) =>
            {
                batch.IsQueueing = false;
                return Task.CompletedTask;
            });
        _queue.Setup(q => q.LimitReached(It.IsAny<DownloadBatch>())).Returns((DownloadBatch batch) => reached?.Invoke(batch));
        return batches;
    }

    private async Task<ScheduledDownload> AddLimitedScheduleAsync(Channel[] channels, Action<ScheduledDownload> configure) =>
        await AddScheduleAsync(s =>
        {
            s.Targets = channels.Select(c => new ScheduledDownloadTarget { ChannelId = c.Id }).ToList();
            configure(s);
        });

    [Fact]
    public async Task Limits_ShouldCountOverTheWholeRunAndShowWhenItStopped()
    {
        GivenChecksFind(3);
        var first = await AddChannelAsync("First");
        var second = await AddChannelAsync("Second");
        var added = new List<PendingDownload>();
        var batches = GivenBatches(added);
        var schedule = await AddLimitedScheduleAsync([first, second], s => s.LimitVideos = 2);

        var result = await Scheduler().ExecuteScheduleAsync(schedule.Id);

        result.Should().Be("Checked 2 of 2: queued 6 of 6 videos");
        added.Should().HaveCount(6);
        var batch = batches.Should().ContainSingle("both channels share the limit of the run").Subject;
        batch.Limits.Should().Be(new BatchLimits(2, 0, 0, 0, 0, DownloadPriority.Normal));
        batch.StartedUtc.Should().Be(_now);
        batch.IsQueueing.Should().BeFalse("the run is over");

        batch.TryBeginStop();
        batch.MarkStopped(new BatchStop("2 videos", 2, ["x"]));

        // The schedule hears of the stop in the background
        await TestWait.UntilAsync(async () => (await _repository.GetByIdAsync(schedule.Id))!.LastResult!.Contains("stopped"), "the stop is saved");
        (await _repository.GetByIdAsync(schedule.Id))!.LastResult.Should().Be("Checked 2 of 2: queued 6 of 6 videos; stopped at limit (2 videos)");
    }

    [Fact]
    public async Task Limits_ReachedByTheDownloads_ShouldCheckNothingMore()
    {
        GivenChecksFind(3);
        var channels = new[] { await AddChannelAsync("First"), await AddChannelAsync("Second") };
        GivenBatches([], _ => "2 videos");
        var schedule = await AddLimitedScheduleAsync(channels, s => s.LimitVideos = 2);

        var result = await Scheduler().ExecuteScheduleAsync(schedule.Id);

        _checked.Should().Equal($"channel{channels[0].Id}");
        result.Should().Be("Checked 1 of 2: queued 3 of 3 videos");
        (await _repository.GetByIdAsync(schedule.Id))!.LastResult.Should().Be("Checked 1 of 2: queued 3 of 3 videos; stopped at limit (2 videos)");
    }

    [Fact]
    public async Task TimeLimit_ShouldCountFromTheStartOfTheRun_AndCheckNothingAfterIt()
    {
        GivenChecksFind(1, onCheck: () => _now = _now.AddMinutes(20));
        var channels = new[] { await AddChannelAsync("First"), await AddChannelAsync("Second"), await AddChannelAsync("Third") };
        var batches = GivenBatches([]);
        var start = _now;
        var schedule = await AddLimitedScheduleAsync(channels, s => s.LimitMinutes = 30);

        await Scheduler().ExecuteScheduleAsync(schedule.Id);

        _checked.Should().Equal($"channel{channels[0].Id}", $"channel{channels[1].Id}");
        batches.Should().ContainSingle().Which.StartedUtc.Should().Be(start);
        (await _repository.GetByIdAsync(schedule.Id))!.LastResult.Should().Be("Checked 2 of 3: queued 2 of 2 videos; stopped at limit (30 minutes)");
    }

    [Fact]
    public async Task Limits_OfACheckOnlySchedule_ShouldCountTheVideosItsChecksFind()
    {
        GivenChecksFind(3, CheckTrigger.CheckOnlySchedule, countFinds: true);
        var channels = new[] { await AddChannelAsync("First"), await AddChannelAsync("Second"), await AddChannelAsync("Third") };
        var schedule = await AddLimitedScheduleAsync(channels, s =>
        {
            s.Mode = ScheduleMode.CheckOnly;
            s.LimitVideos = 5;
        });

        await Scheduler().ExecuteScheduleAsync(schedule.Id);

        _checked.Should().Equal($"channel{channels[0].Id}", $"channel{channels[1].Id}");
        (await _repository.GetByIdAsync(schedule.Id))!.LastResult
            .Should().Be("Checked 2 of 3: 6 new videos wait for Download All on their checks; stopped at limit (5 videos)");
        _queue.Verify(q => q.OpenBatchAsync(It.IsAny<BatchLimits>(), It.IsAny<DateTime>()), Times.Never);
    }

    [Fact]
    public async Task NoLimit_OnTheSchedule_ShouldKeepTheLimitsOfSettingsOutOfItsChecks()
    {
        _settings.BatchStopAfterVideos = 1;
        GivenChecksFind(3, countFinds: true);
        GivenBatches([]);
        var channels = new[] { await AddChannelAsync("First"), await AddChannelAsync("Second") };
        var schedule = await AddLimitedScheduleAsync(channels, s => s.LimitVideos = 0);

        var result = await Scheduler().ExecuteScheduleAsync(schedule.Id);

        result.Should().Be("Checked 2 of 2: queued 6 of 6 videos");
        _runner.Verify(r => r.CheckChannelAsync(It.IsAny<int>(), It.IsAny<CheckTrigger>(), It.Is<LimitedRun>(run => run.Limits.MaxVideos == 0), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    // ===== Custom downloads (SC2) =====

    private readonly List<(string Url, int? ProfileId, string? CustomDownloadId)> _queued = new();

    /// <summary>The subscriptions with one video waiting in each, checks that succeed, and a queue that takes them.</summary>
    private void GivenCustomDownloadsRunOn(Channel[] channels, Playlist[] playlists)
    {
        _subscriptions.Setup(s => s.GetAllChannelSubscriptionsAsync()).ReturnsAsync(channels);
        _subscriptions.Setup(s => s.GetAllPlaylistSubscriptionsAsync()).ReturnsAsync(playlists);
        _subscriptions.Setup(s => s.GetPendingDownloadsAsync(It.IsAny<int?>(), It.IsAny<int?>()))
            .ReturnsAsync((int? channel, int? playlist) => [new PendingDownload($"https://y/{(channel != null ? "c" : "p")}{channel ?? playlist}", null, 7)]);
        ChannelCheckRun Checked(string name)
        {
            _checked.Add(name);
            return new ChannelCheckRun(new OperationHistoryEntry(), new ChannelCheckResult { Success = true });
        }

        _runner.Setup(r => r.CheckChannelAsync(It.IsAny<int>(), CheckTrigger.Schedule, It.IsAny<CancellationToken>()))
            .ReturnsAsync((int id, CheckTrigger _, CancellationToken _) => Checked($"channel{id}"));
        _runner.Setup(r => r.CheckPlaylistAsync(It.IsAny<int>(), CheckTrigger.Schedule, It.IsAny<CancellationToken>()))
            .ReturnsAsync((int id, CheckTrigger _, CancellationToken _) => Checked($"playlist{id}"));
        _runner.Setup(r => r.CheckChannelAsync(It.IsAny<int>(), CheckTrigger.Schedule, It.IsAny<LimitedRun>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int id, CheckTrigger _, LimitedRun _, CancellationToken _) => Checked($"channel{id}"));
        _queue.Setup(q => q.AddToQueueAsync(It.IsAny<string>(), It.IsAny<DownloadPriority>(), It.IsAny<string?>(), It.IsAny<int?>(),
                It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<DownloadChoices>()))
            .Callback((string url, DownloadPriority _, string? _, int? profile, string? _, bool _, string? _, DownloadChoices choices) =>
                _queued.Add((url, profile, choices.CustomDownloadId)))
            .Returns(Task.CompletedTask);
    }

    [Fact]
    public async Task CustomDownload_ShouldRunItOnEverySubscription_AndRespectTheSwitches()
    {
        var normal = await AddChannelAsync("Normal");
        var noCheck = await AddChannelAsync("No check");
        noCheck.DontCheck = true;
        var noDownload = await AddPlaylistAsync("No download");
        noDownload.DontDownload = true;
        GivenCustomDownloadsRunOn([normal, noCheck], [noDownload]);
        var set = new CustomDownload { Name = "Slow", ProfileId = 3 };
        _settings.CustomDownloads.Add(set);
        var schedule = await AddScheduleAsync(s =>
        {
            s.TargetKind = ScheduleTargetKind.All;
            s.Mode = ScheduleMode.CustomDownload;
            s.CustomDownloadId = set.Id;
        });
        set.Name = "Renamed";

        var result = await Scheduler().ExecuteScheduleAsync(schedule.Id);

        _checked.Should().Equal($"channel{normal.Id}", $"playlist{noDownload.Id}");
        _queued.Should().Equal(($"https://y/c{normal.Id}", 3, set.Id));
        result.Should().Be("Queued 1 video(s) from 2 channel(s) and playlist(s) with \"Renamed\". 1 left out because Don't download is on.");
        var saved = (await _repository.GetByIdAsync(schedule.Id))!;
        saved.LastResult.Should().Be(result);
        saved.CustomDownloadId.Should().Be(set.Id);
        saved.NextRunTime.Should().BeAfter(_now);
    }

    [Fact]
    public async Task CustomDownload_ShouldQueueABatchWithTheSchedulesLimits()
    {
        var channel = await AddChannelAsync("One");
        GivenCustomDownloadsRunOn([channel], []);
        var items = new List<PendingDownload>();
        var batches = GivenBatches(items);
        var set = new CustomDownload { Name = "Limited" };
        _settings.CustomDownloads.Add(set);
        var schedule = await AddScheduleAsync(s =>
        {
            s.Targets = [new ScheduledDownloadTarget { ChannelId = channel.Id }];
            s.Mode = ScheduleMode.CustomDownload;
            s.CustomDownloadId = set.Id;
            s.LimitVideos = 2;
        });

        await Scheduler().ExecuteScheduleAsync(schedule.Id);

        _queued.Should().BeEmpty();
        var batch = batches.Should().ContainSingle().Subject;
        batch.Limits.MaxVideos.Should().Be(2);
        batch.IsQueueing.Should().BeFalse();
        items.Should().ContainSingle().Which.Should().BeEquivalentTo(new { ProfileId = (int?)7, Choices = new { CustomDownloadId = set.Id } });
        batch.TryBeginStop();
        batch.MarkStopped(new BatchStop("2 videos", 2, ["x"]));
        await TestWait.UntilAsync(async () => (await _repository.GetByIdAsync(schedule.Id))!.LastResult!.Contains("stopped at limit (2 videos)"), "the stop is saved");
    }

    [Fact]
    public async Task CustomDownload_ThatWasRemoved_ShouldCheckAndDownloadAsUsualAndSaySo()
    {
        GivenChecksFind(2);
        var channel = await AddChannelAsync("One");
        var schedule = await AddScheduleAsync(s =>
        {
            s.Targets = [new ScheduledDownloadTarget { ChannelId = channel.Id }];
            s.Mode = ScheduleMode.CustomDownload;
            s.CustomDownloadId = "gone";
        });

        var result = await Scheduler().ExecuteScheduleAsync(schedule.Id);

        result.Should().Be("Its custom download was removed, so it checked and downloaded as usual. Queued 2 of 2 videos");
        _checked.Should().Equal($"channel{channel.Id}");
        (await _repository.GetByIdAsync(schedule.Id))!.IsEnabled.Should().BeTrue();
    }

    [Fact]
    public async Task CustomDownload_WithAMistake_ShouldSayWhatAndQueueNothing()
    {
        var channel = await AddChannelAsync("One");
        GivenCustomDownloadsRunOn([channel], []);
        var set = new CustomDownload { Name = "Backwards", MinWaitSeconds = 60, MaxWaitSeconds = 5 };
        _settings.CustomDownloads.Add(set);
        var schedule = await AddScheduleAsync(s =>
        {
            s.Targets = [new ScheduledDownloadTarget { ChannelId = channel.Id }];
            s.Mode = ScheduleMode.CustomDownload;
            s.CustomDownloadId = set.Id;
        });

        var result = await Scheduler().ExecuteScheduleAsync(schedule.Id);

        result.Should().StartWith("\"Backwards\" did not run: ").And.Contain(CustomDownloads.Problem(set));
        _checked.Should().BeEmpty();
        _queued.Should().BeEmpty();
    }

    [Fact]
    public async Task CustomDownload_WhenAllAreDontCheck_ShouldSayThereIsNothingToCheck()
    {
        var channel = await AddChannelAsync("One");
        channel.DontCheck = true;
        GivenCustomDownloadsRunOn([channel], []);
        var set = new CustomDownload { Name = "S" };
        _settings.CustomDownloads.Add(set);
        var schedule = await AddScheduleAsync(s =>
        {
            s.TargetKind = ScheduleTargetKind.All;
            s.Mode = ScheduleMode.CustomDownload;
            s.CustomDownloadId = set.Id;
        });

        (await Scheduler().ExecuteScheduleAsync(schedule.Id)).Should().Be("Nothing to check: Don't check is on for all of them");
        _queued.Should().BeEmpty();
    }

    // ===== Library folders, and how it runs when others are due or downloads run (SC3, SC13) =====

    [Fact]
    public async Task LibraryFolder_ShouldCheckTheChannelsAndPlaylistsInItAndItsSubfolders()
    {
        GivenChecksFind(0, CheckTrigger.CheckOnlySchedule);
        var music = new Folder { Name = "Music", CreatedAt = DateTime.UtcNow };
        _context.Folders.Add(music);
        await _context.SaveChangesAsync();
        var rock = new Folder { Name = "Rock", ParentFolderId = music.Id, CreatedAt = DateTime.UtcNow };
        var talks = new Folder { Name = "Talks", CreatedAt = DateTime.UtcNow };
        _context.Folders.AddRange(rock, talks);
        await _context.SaveChangesAsync();
        _subscriptions.Setup(s => s.GetAllChannelSubscriptionsAsync()).ReturnsAsync([
            new Channel { Id = 1, Name = "In music", Url = "u1", LibraryFolderId = music.Id },
            new Channel { Id = 2, Name = "In rock", Url = "u2", LibraryFolderId = rock.Id },
            new Channel { Id = 3, Name = "In talks", Url = "u3", LibraryFolderId = talks.Id },
            new Channel { Id = 4, Name = "In none", Url = "u4" }
        ]);
        _subscriptions.Setup(s => s.GetAllPlaylistSubscriptionsAsync()).ReturnsAsync([
            new Playlist { Id = 9, Name = "Rock list", Url = "p9", LibraryFolderId = rock.Id }
        ]);
        var schedule = await AddScheduleAsync(s =>
        {
            s.Targets = [new ScheduledDownloadTarget { FolderId = music.Id }];
            s.Mode = ScheduleMode.CheckOnly;
        });
        var folders = new FolderRepository(new TestDbContextFactory(
            new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options));
        var scheduler = new SchedulerService(_repository, _queue.Object, _runner.Object, () => false, () => _now, action =>
        {
            action();
            return Task.CompletedTask;
        }, _subscriptions.Object, _settings, folders: folders);

        await scheduler.ExecuteScheduleAsync(schedule.Id, runNow: true);

        _checked.Should().Equal("channel1", "channel2", "playlist9");
        (await _repository.GetByIdAsync(schedule.Id))!.Targets.Single().FolderName.Should().Be("Music");
    }

    [Fact]
    public async Task SkipWhenBusy_ShouldWaitForTheDownloads_ButNotWhenRunNow()
    {
        GivenChecksFind(0);
        var channel = await AddChannelAsync("Busy");
        GivenDownloads(MakeItOffline.Avalonia.Models.DownloadStatus.Downloading);
        var schedule = await AddScheduleAsync(s =>
        {
            s.Targets = [new ScheduledDownloadTarget { ChannelId = channel.Id }];
            s.SkipWhenBusy = true;
        });

        var result = await Scheduler().ExecuteScheduleAsync(schedule.Id);

        result.Should().Be("Waiting: downloads are still running or waiting");
        _checked.Should().BeEmpty();
        var saved = await _repository.GetByIdAsync(schedule.Id);
        saved!.LastResult.Should().Be(result);
        saved.NextRunTime.Should().BeBefore(_now, "it is still due");
        saved.LastRunTime.Should().BeNull();

        await Scheduler().ExecuteScheduleAsync(schedule.Id, runNow: true);
        _checked.Should().Equal($"channel{channel.Id}");

        GivenDownloads(MakeItOffline.Avalonia.Models.DownloadStatus.Complete);
        await Scheduler().ProcessSchedulesAsync();
        _checked.Should().HaveCount(2, "the downloads are done, so the run that waited starts");
        (await _repository.GetByIdAsync(schedule.Id))!.NextRunTime.Should().BeAfter(_now);
    }

    [Fact]
    public async Task UrlSchedule_OfAChannel_ShouldSayItIsNoVideo_AndQueueNothing()
    {
        var schedule = await AddScheduleAsync(s =>
        {
            s.TargetKind = ScheduleTargetKind.Url;
            s.Url = "https://www.youtube.com/@someone";
        });

        (await Scheduler().ExecuteScheduleAsync(schedule.Id)).Should().Contain("Add it in Subscriptions");

        _queue.Invocations.Where(i => i.Method.Name.StartsWith("Add")).Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReadWholeList_ShouldHoldForTheChecksOfThatRunOnly(bool wholeList)
    {
        var during = new List<bool>();
        GivenChecksFind(0, onCheck: () => during.Add(WholeListChecks.IsOn));
        var channel = await AddChannelAsync("Usual");
        var schedule = await AddScheduleAsync(s =>
        {
            s.ReadWholeList = wholeList;
            s.Targets = [new ScheduledDownloadTarget { ChannelId = channel.Id }];
        });

        await Scheduler().ExecuteScheduleAsync(schedule.Id);

        during.Should().Equal(wholeList);
        WholeListChecks.IsOn.Should().BeFalse();
    }

    [Fact]
    public async Task RunAlone_ShouldRunFirst_AndNoScheduleShouldLoseItsRun()
    {
        GivenChecksFind(0);
        foreach (var (name, alone) in new[] { ("Usual", false), ("First alone", true), ("Second alone", true) })
        {
            var channel = await AddChannelAsync(name);
            await AddScheduleAsync(s =>
            {
                s.Name = name;
                s.Exclusive = alone;
                s.Targets = [new ScheduledDownloadTarget { ChannelId = channel.Id }];
            });
        }

        await Scheduler().ProcessSchedulesAsync();

        _checked.Should().Equal("channel2", "channel3", "channel1");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AtStartup_ThatCannotStartYet_ShouldRunLater_AndNotHoldUpTheOthers(bool ytDlpIsUpdated)
    {
        GivenChecksFind(0, CheckTrigger.Startup);
        var waits = await AddChannelAsync("Waits");
        var updating = ytDlpIsUpdated;
        if (!ytDlpIsUpdated)
            GivenDownloads(MakeItOffline.Avalonia.Models.DownloadStatus.Queued);
        await AddScheduleAsync(s =>
        {
            s.ScheduleType = ScheduleType.AtStartup;
            s.SkipWhenBusy = true;
            s.Targets = [new ScheduledDownloadTarget { ChannelId = waits.Id }];
        });
        var cycles = 0;

        var ran = await Scheduler(updating: () => updating).RunStartupSchedulesAsync((time, _) =>
        {
            time.Should().BePositive().And.BeLessThan(TimeSpan.FromMinutes(5));
            _checked.Should().BeEmpty();
            _now += time;
            if (++cycles == 3)
            {
                updating = false;
                GivenDownloads();
            }

            return Task.CompletedTask;
        });

        ran.Should().Be(1);
        cycles.Should().Be(3);
        _checked.Should().Equal($"channel{waits.Id}");
    }

    [Fact]
    public async Task AtStartup_ThatWaits_ShouldNotRun_WhenChecksAreStopped()
    {
        GivenChecksFind(0, CheckTrigger.Startup);
        GivenDownloads(MakeItOffline.Avalonia.Models.DownloadStatus.Queued);
        var channel = await AddChannelAsync("Stopped");
        await AddScheduleAsync(s =>
        {
            s.ScheduleType = ScheduleType.AtStartup;
            s.SkipWhenBusy = true;
            s.Targets = [new ScheduledDownloadTarget { ChannelId = channel.Id }];
        });
        var scheduler = Scheduler();

        var ran = await scheduler.RunStartupSchedulesAsync((_, _) =>
        {
            scheduler.StopChecks();
            GivenDownloads();
            return Task.CompletedTask;
        });

        ran.Should().Be(0);
        _checked.Should().BeEmpty();
    }

    // ===== Videos that are in a library folder by themselves =====

    private void GivenFolderVideos(int folderId, params string[] urls) =>
        _subscriptions.Setup(s => s.GetPendingOfFoldersAsync(It.Is<IReadOnlyCollection<int>?>(ids => ids != null && ids.Contains(folderId)), It.IsAny<CustomDownload?>(), true))
            .ReturnsAsync(urls.Select(url => new PendingDownload(url, "route", 4)).ToList());

    [Theory]
    [InlineData(ScheduleMode.CheckAndDownload, true)]
    [InlineData(ScheduleMode.CheckOnly, false)]
    public async Task LibraryFolder_ShouldDownloadTheVideosInItByThemselves(ScheduleMode mode, bool downloads)
    {
        var folder = await AddFolderAsync("Only videos");
        GivenFolderVideos(folder.Id, "https://y/one", "https://y/two", "https://www.youtube.com/watch?v=running0");
        GivenDownloads(MakeItOffline.Avalonia.Models.DownloadStatus.Queued);
        var schedule = await AddScheduleAsync(s =>
        {
            s.Mode = mode;
            s.Targets = [new ScheduledDownloadTarget { FolderId = folder.Id }];
        });

        var result = await Scheduler(Folders()).ExecuteScheduleAsync(schedule.Id);

        result.Should().Be(downloads ? "Queued from its folders: 2" : "Nothing to check: no subscriptions");
        foreach (var url in new[] { "https://y/one", "https://y/two" })
            _queue.Verify(q => q.AddToQueueAsync(url, DownloadPriority.Normal, "route", 4), downloads ? Times.Once() : Times.Never());
        _queue.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=running0", It.IsAny<DownloadPriority>(), It.IsAny<string?>(), It.IsAny<int?>()), Times.Never());
        (await _repository.GetByIdAsync(schedule.Id))!.IsEnabled.Should().BeTrue("its folder still exists");
    }

    [Fact]
    public async Task LibraryFolder_WithLimits_ShouldQueueItsVideosInTheBatchOfTheRun()
    {
        GivenChecksFind(1);
        var folder = await AddFolderAsync("Mixed");
        var channel = await AddChannelAsync("Inside");
        channel.LibraryFolderId = folder.Id;
        _subscriptions.Setup(s => s.GetAllChannelSubscriptionsAsync()).ReturnsAsync([channel]);
        _subscriptions.Setup(s => s.GetAllPlaylistSubscriptionsAsync()).ReturnsAsync([]);
        GivenFolderVideos(folder.Id, "https://y/one");
        var added = new List<PendingDownload>();
        var batches = GivenBatches(added);
        var schedule = await AddScheduleAsync(s =>
        {
            s.LimitVideos = 5;
            s.Targets = [new ScheduledDownloadTarget { FolderId = folder.Id }];
        });

        var result = await Scheduler(Folders()).ExecuteScheduleAsync(schedule.Id);

        result.Should().Be("Queued 1 of 1 videos. Queued from its folders: 1");
        batches.Should().ContainSingle();
        added.Should().HaveCount(2).And.Contain(i => i.Url == "https://y/one" && i.VpnRoute == "route" && i.ProfileId == 4);
    }

    [Fact]
    public async Task LibraryFolder_WithDontCheck_ShouldLeaveOutItsVideos()
    {
        var folder = await AddFolderAsync("Off", f => f.DontCheck = true);
        GivenFolderVideos(folder.Id, "https://y/one");
        var schedule = await AddScheduleAsync(s => s.Targets = [new ScheduledDownloadTarget { FolderId = folder.Id }]);

        await Scheduler(Folders()).ExecuteScheduleAsync(schedule.Id);

        _queue.Verify(q => q.AddToQueueAsync("https://y/one", It.IsAny<DownloadPriority>(), It.IsAny<string?>(), It.IsAny<int?>()), Times.Never());
    }

    [Fact]
    public async Task CustomDownload_OnALibraryFolder_ShouldTakeTheVideosInItByThemselves()
    {
        GivenCustomDownloadsRunOn([], []);
        var folder = await AddFolderAsync("Only videos");
        GivenFolderVideos(folder.Id, "https://y/one");
        var set = new CustomDownload { Name = "Slow", ProfileId = 3 };
        _settings.CustomDownloads.Add(set);
        var schedule = await AddScheduleAsync(s =>
        {
            s.Mode = ScheduleMode.CustomDownload;
            s.CustomDownloadId = set.Id;
            s.Targets = [new ScheduledDownloadTarget { FolderId = folder.Id }];
        });

        var result = await Scheduler(Folders()).ExecuteScheduleAsync(schedule.Id);

        _queued.Should().Equal(("https://y/one", 3, set.Id));
        result.Should().Be("Queued 1 of 1 video(s) with \"Slow\".");
    }

    [Fact]
    public void LimitsFor_ShouldCarryItsOwnSpeedNumberAtOnceAndPriority()
    {
        var limits = Scheduler().LimitsFor(new ScheduledDownload
        {
            Name = "Own",
            SpeedLimitKbps = 300,
            MaxDownloadsAtOnce = 2,
            Priority = SchedulePriority.High
        });

        limits.SpeedLimitKbps.Should().Be(300);
        limits.MaxAtOnce.Should().Be(2);
        limits.Priority.Should().Be(DownloadPriority.High);
    }
}
