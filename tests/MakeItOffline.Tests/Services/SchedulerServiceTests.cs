using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Moq;
using Xunit;

using DownloadPriority = MakeItOffline.Avalonia.Models.DownloadPriority;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Unit tests for SchedulerService - Scheduled Downloads feature
/// </summary>
public class SchedulerServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _contextFactory;
    private readonly ScheduledDownloadRepository _scheduledDownloadRepository;
    private readonly Mock<IDownloadQueueManager> _mockQueueManager;
    private readonly Mock<IChannelCheckRunner> _mockCheckRunner;
    private readonly SchedulerService _service;
    private bool _updatingYtDlp;
    private DateTime _now = DateTime.UtcNow;

    public SchedulerServiceTests()
    {
        // Create in-memory database
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite(_connection)
            .Options;

        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();

        _contextFactory = new TestDbContextFactory(options);
        _scheduledDownloadRepository = new ScheduledDownloadRepository(_contextFactory);
        _mockQueueManager = new Mock<IDownloadQueueManager>();
        _mockCheckRunner = new Mock<IChannelCheckRunner>();

        _service = CreateService();
    }

    private SchedulerService CreateService() => new(_scheduledDownloadRepository, _mockQueueManager.Object, _mockCheckRunner.Object,
        () => _updatingYtDlp, () => _now, action =>
        {
            action();
            return Task.CompletedTask;
        }, folders: new FolderRepository(_contextFactory));

    private async Task<Channel> AddChannelAsync(string name = "Test Channel", string? route = null)
    {
        var channel = new Channel { Name = name, Url = "https://youtube.com/@testchannel", VpnRoute = route, CreatedAt = DateTime.UtcNow };
        _context.Channels.Add(channel);
        await _context.SaveChangesAsync();
        return channel;
    }

    private void GivenCheckFinds(int channelId, string? route, params string[] ids)
    {
        _mockCheckRunner.Setup(r => r.CheckChannelAsync(channelId, CheckTrigger.Schedule, It.IsAny<CancellationToken>())).ReturnsAsync(() =>
        {
            var videos = ids.Select(id => new Video { Url = $"https://www.youtube.com/watch?v={id}", Title = id }).ToList();
            var operation = new OperationHistoryEntry { Title = "Check Test Channel (scheduled)", VpnRoute = videos.Count > 0 ? route : null };
            operation.AddFoundVideos(videos);
            return new ChannelCheckRun(operation, new ChannelCheckResult { Success = true, NewVideos = videos });
        });
    }

    public void Dispose()
    {
        _service?.Dispose();
        _context?.Dispose();
        _connection?.Dispose();
    }

    #region Schedule Calculation Tests

    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;

    /// <summary>UTC+1, and UTC+2 from the last Sunday of March 02:00 to the last Sunday of October 03:00.</summary>
    private static readonly TimeZoneInfo CentralEurope = TimeZoneInfo.CreateCustomTimeZone("Test/Central", TimeSpan.FromHours(1), "Test", "Test",
        "Test summer", [
            TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 5, DayOfWeek.Sunday),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 3, 0, 0), 10, 5, DayOfWeek.Sunday))
        ]);

    private static DateTime At(int year, int month, int day, int hour, int minute = 0) => new(year, month, day, hour, minute, 0, DateTimeKind.Utc);

    [Fact]
    public void NextOccurrenceAfter_Daily_ShouldBeTheNextDayAtTheSameTime()
    {
        SchedulerService.NextOccurrenceAfter(ScheduleType.Daily, At(2025, 1, 15, 14, 30), At(2025, 1, 15, 14, 31), Utc)
            .Should().Be(At(2025, 1, 16, 14, 30));
    }

    [Fact]
    public void NextOccurrenceAfter_DailyMissedFiveDays_ShouldBeInTheFutureOnce()
    {
        // Due five days ago at 02:00, the app starts at 10:00: it runs once now, and next tomorrow at 02:00
        SchedulerService.NextOccurrenceAfter(ScheduleType.Daily, At(2025, 1, 10, 2), At(2025, 1, 15, 10), Utc)
            .Should().Be(At(2025, 1, 16, 2));
    }

    [Fact]
    public void NextOccurrenceAfter_DailyMissedForYears_ShouldStillBeTheNextDay()
    {
        SchedulerService.NextOccurrenceAfter(ScheduleType.Daily, At(2015, 3, 1, 2), At(2025, 1, 15, 10), Utc)
            .Should().Be(At(2025, 1, 16, 2));
    }

    [Fact]
    public void NextOccurrenceAfter_Weekly_ShouldKeepTheWeekday()
    {
        // Wednesday January 15; two weeks and a day later the next Wednesday is February 5
        var next = SchedulerService.NextOccurrenceAfter(ScheduleType.Weekly, At(2025, 1, 15, 14, 30), At(2025, 1, 30, 9), Utc);

        next.Should().Be(At(2025, 2, 5, 14, 30));
        next.DayOfWeek.Should().Be(DayOfWeek.Wednesday);
    }

    [Fact]
    public void NextOccurrenceAfter_Monthly_ShouldKeepTheDay()
    {
        SchedulerService.NextOccurrenceAfter(ScheduleType.Monthly, At(2025, 1, 15, 14, 30), At(2025, 1, 15, 15), Utc)
            .Should().Be(At(2025, 2, 15, 14, 30));
    }

    [Theory]
    [InlineData(2025, 2, 28)]
    [InlineData(2024, 2, 29)]
    public void NextOccurrenceAfter_MonthlyOnThe31st_ShouldUseTheLastDayOfAShorterMonth(int year, int month, int day)
    {
        SchedulerService.NextOccurrenceAfter(ScheduleType.Monthly, At(year, 1, 31, 8), At(year, 2, 1, 8), Utc)
            .Should().Be(At(year, month, day, 8));
    }

    [Fact]
    public void NextOccurrenceAfter_MonthlyMissedForYears_ShouldBeThisMonthsOccurrence()
    {
        SchedulerService.NextOccurrenceAfter(ScheduleType.Monthly, At(2015, 1, 31, 8), At(2025, 6, 15, 8), Utc)
            .Should().Be(At(2025, 6, 30, 8));
    }

    [Fact]
    public void NextOccurrenceAfter_AcrossTheSpringClockChange_ShouldKeepTheLocalTime()
    {
        // 09:00 local is 08:00 UTC in winter and 07:00 UTC in summer; clocks go forward on Sunday March 30 2025
        SchedulerService.NextOccurrenceAfter(ScheduleType.Daily, At(2025, 3, 29, 8), At(2025, 3, 29, 9), CentralEurope)
            .Should().Be(At(2025, 3, 30, 7));
    }

    [Fact]
    public void NextOccurrenceAfter_AcrossTheAutumnClockChange_ShouldKeepTheLocalTime()
    {
        // 09:00 local is 07:00 UTC in summer and 08:00 UTC in winter; clocks go back on Sunday October 26 2025
        SchedulerService.NextOccurrenceAfter(ScheduleType.Weekly, At(2025, 10, 19, 7), At(2025, 10, 20, 7), CentralEurope)
            .Should().Be(At(2025, 10, 26, 8));
    }

    [Fact]
    public void NextOccurrenceAfter_ATimeTheClocksSkip_ShouldRunLaterThatDay()
    {
        // 02:30 local does not exist on March 30 2025; it runs at 03:00 local (01:00 UTC)
        SchedulerService.NextOccurrenceAfter(ScheduleType.Daily, At(2025, 3, 29, 1, 30), At(2025, 3, 29, 2), CentralEurope)
            .Should().Be(At(2025, 3, 30, 1));
    }

    #endregion

    #region Cron Expression Tests

    [Fact]
    public void ParseCronExpression_DailyAt2AM_ShouldCalculateCorrectly()
    {
        // Arrange
        var cronExpression = "0 2 * * *"; // Every day at 2:00 AM
        var baseTime = new DateTime(2025, 1, 15, 14, 30, 0, DateTimeKind.Utc);

        // Act
        var result = SchedulerService.ParseCronExpression(cronExpression, baseTime);

        // Assert - Should be next day at 2 AM (since current time is 2:30 PM)
        result.Should().Be(new DateTime(2025, 1, 16, 2, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void ParseCronExpression_EveryHour_ShouldCalculateCorrectly()
    {
        // Arrange
        var cronExpression = "0 * * * *"; // Every hour at minute 0
        var baseTime = new DateTime(2025, 1, 15, 14, 30, 0, DateTimeKind.Utc);

        // Act
        var result = SchedulerService.ParseCronExpression(cronExpression, baseTime);

        // Assert - Should be next hour at minute 0
        result.Should().Be(new DateTime(2025, 1, 15, 15, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void ParseCronExpression_WeekdaysAt9AM_ShouldCalculateCorrectly()
    {
        // Arrange
        var cronExpression = "0 9 * * 1-5"; // Weekdays at 9 AM (Mon-Fri)
        var baseTime = new DateTime(2025, 1, 15, 14, 30, 0, DateTimeKind.Utc); // Wednesday 2:30 PM

        // Act
        var result = SchedulerService.ParseCronExpression(cronExpression, baseTime);

        // Assert - Should be next weekday (Thursday) at 9 AM
        result.Should().Be(new DateTime(2025, 1, 16, 9, 0, 0, DateTimeKind.Utc));
    }

    [Theory]
    // From Wednesday 15 January 2025, 14:30
    [InlineData("0 9 * * 1", "2025-01-20 09:00")] // Mondays
    [InlineData("0 9 * * 0", "2025-01-19 09:00")] // Sundays
    [InlineData("0 9 * * 7", "2025-01-19 09:00")] // Sundays too
    [InlineData("0 9 * * sat,SUN", "2025-01-18 09:00")]
    [InlineData("0 9 * * 5-7", "2025-01-17 09:00")]
    [InlineData("0 6 1 * *", "2025-02-01 06:00")]
    [InlineData("0 6 1 */3 *", "2025-04-01 06:00")]
    [InlineData("0 6 1 JUN *", "2025-06-01 06:00")]
    [InlineData("0 6 29 2 *", "2028-02-29 06:00")]
    [InlineData("*/20 * * * *", "2025-01-15 14:40")]
    [InlineData("30 14 * * *", "2025-01-16 14:30")] // not the same minute again
    [InlineData("0 8,18 * * *", "2025-01-15 18:00")]
    [InlineData("0 8-18/4 * * *", "2025-01-15 16:00")]
    [InlineData("5/25 * * * *", "2025-01-15 14:55")]
    [InlineData("0 0 20 * 5", "2025-01-17 00:00")] // the 20th or a Friday
    [InlineData("  0   2  * * * ", "2025-01-16 02:00")]
    public void ParseCronExpression_ShouldUseEveryPart(string expression, string expected)
    {
        var from = new DateTime(2025, 1, 15, 14, 30, 0, DateTimeKind.Utc);

        var next = SchedulerService.ParseCronExpression(expression, from);

        next.Should().Be(DateTime.Parse(expected, System.Globalization.CultureInfo.InvariantCulture));
        next.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0 2 * *")]
    [InlineData("0 2 * * * *")]
    [InlineData("60 2 * * *")]
    [InlineData("0 24 * * *")]
    [InlineData("0 2 0 * *")]
    [InlineData("0 2 * 13 *")]
    [InlineData("0 2 * * 8")]
    [InlineData("0 5-2 * * *")]
    [InlineData("*/0 * * * *")]
    [InlineData("*/99999999999 * * * *")]
    [InlineData("0, * * * *")]
    [InlineData("0 2 31 2 *")] // never comes
    public void CronSchedule_ShouldRefuseWhatItCannotRun(string? expression)
    {
        CronSchedule.TryParse(expression, out _).Should().BeFalse();
    }

    [Fact]
    public void ParseCronExpression_InvalidExpression_ShouldReturnNextDay()
    {
        // Arrange
        var cronExpression = "invalid cron";
        var baseTime = new DateTime(2025, 1, 15, 14, 30, 0, DateTimeKind.Utc);

        // Act
        var result = SchedulerService.ParseCronExpression(cronExpression, baseTime);

        // Assert - Fallback to daily schedule
        result.Should().Be(new DateTime(2025, 1, 16, 14, 30, 0, DateTimeKind.Utc));
    }

    #endregion

    #region Due Schedule Detection Tests

    [Fact]
    public async Task GetDueSchedulesAsync_NoDueSchedules_ShouldReturnEmpty()
    {
        // Arrange - Create schedule in the future
        var schedule = new ScheduledDownload
        {
            Name = "Future Schedule",
            Url = "https://youtube.com/watch?v=test",
            ScheduleType = ScheduleType.Daily,
            NextRunTime = DateTime.UtcNow.AddHours(2),
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow
        };
        await _scheduledDownloadRepository.AddAsync(schedule);

        // Act
        var result = await _service.GetDueSchedulesAsync();

        // Assert
        result.Should().BeEmpty();
    }

    [Fact]
    public async Task GetDueSchedulesAsync_OneDueSchedule_ShouldReturnIt()
    {
        // Arrange - Create schedule that is due
        var schedule = new ScheduledDownload
        {
            Name = "Due Schedule",
            Url = "https://youtube.com/watch?v=test",
            ScheduleType = ScheduleType.Daily,
            NextRunTime = DateTime.UtcNow.AddMinutes(-5), // 5 minutes ago
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow
        };
        await _scheduledDownloadRepository.AddAsync(schedule);

        // Act
        var result = await _service.GetDueSchedulesAsync();

        // Assert
        result.Should().HaveCount(1);
        result.First().Name.Should().Be("Due Schedule");
    }

    [Fact]
    public async Task GetDueSchedulesAsync_DisabledSchedule_ShouldNotReturn()
    {
        // Arrange - Create disabled schedule
        var schedule = new ScheduledDownload
        {
            Name = "Disabled Schedule",
            Url = "https://youtube.com/watch?v=test",
            ScheduleType = ScheduleType.Daily,
            NextRunTime = DateTime.UtcNow.AddMinutes(-5),
            IsEnabled = false,
            CreatedAt = DateTime.UtcNow
        };
        await _scheduledDownloadRepository.AddAsync(schedule);

        // Act
        var result = await _service.GetDueSchedulesAsync();

        // Assert
        result.Should().BeEmpty();
    }

    [Fact]
    public async Task GetDueSchedulesAsync_MultipleDueSchedules_ShouldReturnAll()
    {
        // Arrange
        var schedule1 = new ScheduledDownload
        {
            Name = "Schedule 1",
            Url = "https://youtube.com/watch?v=test1",
            ScheduleType = ScheduleType.Daily,
            NextRunTime = DateTime.UtcNow.AddMinutes(-10),
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow
        };

        var schedule2 = new ScheduledDownload
        {
            Name = "Schedule 2",
            Url = "https://youtube.com/watch?v=test2",
            ScheduleType = ScheduleType.Weekly,
            NextRunTime = DateTime.UtcNow.AddMinutes(-5),
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow
        };

        await _scheduledDownloadRepository.AddAsync(schedule1);
        await _scheduledDownloadRepository.AddAsync(schedule2);

        // Act
        var result = await _service.GetDueSchedulesAsync();

        // Assert
        result.Should().HaveCount(2);
    }

    #endregion

    #region Schedule Execution Tests

    [Fact]
    public async Task ExecuteScheduleAsync_ValidSchedule_ShouldQueueDownload()
    {
        // Arrange
        var schedule = new ScheduledDownload
        {
            Name = "Test Schedule",
            Url = "https://youtube.com/watch?v=test",
            ScheduleType = ScheduleType.Daily,
            NextRunTime = DateTime.UtcNow,
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow
        };
        schedule = await _scheduledDownloadRepository.AddAsync(schedule);

        // Act
        await _service.ExecuteScheduleAsync(schedule.Id);

        // Assert - Verify download was queued
        _mockQueueManager.Verify(
            m => m.AddToQueueAsync(schedule.Url, It.IsAny<DownloadPriority>()),
            Times.Once);
    }

    [Fact]
    public async Task ExecuteScheduleAsync_DailySchedule_ShouldUpdateNextRunTime()
    {
        // Arrange
        var initialTime = new DateTime(2025, 1, 15, 14, 30, 0, DateTimeKind.Utc);
        var schedule = new ScheduledDownload
        {
            Name = "Daily Schedule",
            Url = "https://youtube.com/watch?v=test",
            ScheduleType = ScheduleType.Daily,
            NextRunTime = initialTime,
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow
        };
        schedule = await _scheduledDownloadRepository.AddAsync(schedule);

        // Act
        await _service.ExecuteScheduleAsync(schedule.Id);

        // Assert - Next run time should be the next day at the same time after now, however long ago it was due
        var updated = await _scheduledDownloadRepository.GetByIdAsync(schedule.Id);
        updated.Should().NotBeNull();
        updated!.LastRunTime.Should().Be(_now);
        updated.LastResult.Should().Be("Queued https://youtube.com/watch?v=test");
        updated.NextRunTime.Should().BeAfter(_now).And.BeOnOrBefore(_now.AddDays(1).AddHours(1));
        DateTime.SpecifyKind(updated.NextRunTime, DateTimeKind.Utc).ToLocalTime().TimeOfDay.Should().Be(initialTime.ToLocalTime().TimeOfDay);
    }

    [Fact]
    public async Task ExecuteScheduleAsync_OnceSchedule_ShouldDisableAfterExecution()
    {
        // Arrange
        var schedule = new ScheduledDownload
        {
            Name = "One-time Schedule",
            Url = "https://youtube.com/watch?v=test",
            ScheduleType = ScheduleType.Once,
            NextRunTime = DateTime.UtcNow,
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow
        };
        schedule = await _scheduledDownloadRepository.AddAsync(schedule);

        // Act
        await _service.ExecuteScheduleAsync(schedule.Id);

        // Assert - Schedule should be disabled
        var updated = await _scheduledDownloadRepository.GetByIdAsync(schedule.Id);
        updated.Should().NotBeNull();
        updated!.IsEnabled.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteScheduleAsync_ChannelSchedule_ShouldCheckTheChannelAndQueueWhatItFindsOnItsRoute()
    {
        var channel = await AddChannelAsync(route: "Channel gateway");
        GivenCheckFinds(channel.Id, "Channel gateway", "new1", "new2");
        var schedule = await _scheduledDownloadRepository.AddAsync(new ScheduledDownload
        {
            Name = "Channel Schedule",
            ChannelId = channel.Id,
            ScheduleType = ScheduleType.Daily,
            NextRunTime = _now.AddMinutes(-1),
            CreatedAt = DateTime.UtcNow
        });

        var result = await _service.ExecuteScheduleAsync(schedule.Id);

        result.Should().Be("Queued 2 of 2 videos");
        _mockCheckRunner.Verify(r => r.CheckChannelAsync(channel.Id, CheckTrigger.Schedule, It.IsAny<CancellationToken>()), Times.Once);
        _mockQueueManager.Verify(m => m.AddToQueueAsync("https://www.youtube.com/watch?v=new1", DownloadPriority.Normal, "Channel gateway"), Times.Once);
        _mockQueueManager.Verify(m => m.AddToQueueAsync("https://www.youtube.com/watch?v=new2", DownloadPriority.Normal, "Channel gateway"), Times.Once);
        _mockQueueManager.Verify(m => m.AddToQueueAsync(channel.Url, It.IsAny<DownloadPriority>()), Times.Never);
        _mockQueueManager.Verify(m => m.AddToQueueAsync(channel.Url, It.IsAny<DownloadPriority>(), It.IsAny<string?>()), Times.Never);

        var updated = await _scheduledDownloadRepository.GetByIdAsync(schedule.Id);
        updated!.LastResult.Should().Be("Queued 2 of 2 videos");
        updated.IsEnabled.Should().BeTrue();
        updated.NextRunTime.Should().BeAfter(_now);

        // The channel loaded with the schedule was not saved over
        (await _context.Channels.AsNoTracking().SingleAsync(c => c.Id == channel.Id)).VpnRoute.Should().Be("Channel gateway");
    }

    [Fact]
    public async Task LibrarySwitches_ScheduleOfOneChannelUsesItsParentFolderSwitches()
    {
        var channel = await AddChannelAsync();
        var folder = new Folder { Name = "Folder", DontCheck = true };
        _context.Folders.Add(folder);
        await _context.SaveChangesAsync();
        channel.LibraryFolderId = folder.Id;
        await _context.SaveChangesAsync();
        GivenCheckFinds(channel.Id, null, "new1");
        var schedule = await _scheduledDownloadRepository.AddAsync(new ScheduledDownload
        {
            Name = "Single channel",
            ChannelId = channel.Id,
            ScheduleType = ScheduleType.Daily,
            NextRunTime = _now.AddMinutes(-1),
            CreatedAt = DateTime.UtcNow
        });

        (await _service.ExecuteScheduleAsync(schedule.Id)).Should().Contain("Nothing to check");
        folder.DontCheck = false;
        folder.DontDownload = true;
        await _context.SaveChangesAsync();
        (await _service.ExecuteScheduleAsync(schedule.Id)).Should().Be("Queued 0 of 1 videos");
        _mockCheckRunner.Verify(r => r.CheckChannelAsync(channel.Id, CheckTrigger.Schedule, It.IsAny<CancellationToken>()), Times.Once);
        _mockQueueManager.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExecuteScheduleAsync_ChannelWithDontCheck_ShouldSkipTheCheck()
    {
        var channel = await AddChannelAsync();
        channel.DontCheck = true;
        await _context.SaveChangesAsync();
        GivenCheckFinds(channel.Id, null, "new1");
        var schedule = await _scheduledDownloadRepository.AddAsync(new ScheduledDownload
        {
            Name = "Skipped",
            ChannelId = channel.Id,
            ScheduleType = ScheduleType.Daily,
            NextRunTime = _now.AddMinutes(-1),
            CreatedAt = DateTime.UtcNow
        });

        (await _service.ExecuteScheduleAsync(schedule.Id)).Should().Be("Nothing to check: Don't check is on for all of them");

        _mockCheckRunner.Verify(r => r.CheckChannelAsync(It.IsAny<int>(), It.IsAny<CheckTrigger>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockQueueManager.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExecuteScheduleAsync_ChannelWithDontDownload_ShouldCheckButQueueNothing()
    {
        var channel = await AddChannelAsync(route: "Channel gateway");
        channel.DontDownload = true;
        await _context.SaveChangesAsync();
        GivenCheckFinds(channel.Id, "Channel gateway", "new1", "new2");
        var schedule = await _scheduledDownloadRepository.AddAsync(new ScheduledDownload
        {
            Name = "Check only",
            ChannelId = channel.Id,
            ScheduleType = ScheduleType.Daily,
            NextRunTime = _now.AddMinutes(-1),
            CreatedAt = DateTime.UtcNow
        });

        (await _service.ExecuteScheduleAsync(schedule.Id)).Should().Be("Queued 0 of 2 videos");

        _mockCheckRunner.Verify(r => r.CheckChannelAsync(channel.Id, CheckTrigger.Schedule, It.IsAny<CancellationToken>()), Times.Once);
        _mockQueueManager.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExecuteScheduleAsync_ChannelWithNothingNew_ShouldQueueNothing()
    {
        var channel = await AddChannelAsync();
        GivenCheckFinds(channel.Id, null);
        var schedule = await _scheduledDownloadRepository.AddAsync(new ScheduledDownload
        {
            Name = "Quiet",
            ChannelId = channel.Id,
            ScheduleType = ScheduleType.Daily,
            NextRunTime = _now.AddMinutes(-1),
            CreatedAt = DateTime.UtcNow
        });

        (await _service.ExecuteScheduleAsync(schedule.Id)).Should().Be("No new videos");

        _mockQueueManager.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExecuteScheduleAsync_FailedCheck_ShouldSaySoAndRunAgainNextTime()
    {
        var channel = await AddChannelAsync();
        _mockCheckRunner.Setup(r => r.CheckChannelAsync(channel.Id, CheckTrigger.Schedule, It.IsAny<CancellationToken>())).ReturnsAsync(
            new ChannelCheckRun(new OperationHistoryEntry(), new ChannelCheckResult { Success = false, ErrorMessage = "Channel unavailable" }));
        var schedule = await _scheduledDownloadRepository.AddAsync(new ScheduledDownload
        {
            Name = "Failing",
            ChannelId = channel.Id,
            ScheduleType = ScheduleType.Daily,
            NextRunTime = _now.AddMinutes(-1),
            CreatedAt = DateTime.UtcNow
        });

        (await _service.ExecuteScheduleAsync(schedule.Id)).Should().Be("Check failed: Channel unavailable");

        var updated = await _scheduledDownloadRepository.GetByIdAsync(schedule.Id);
        updated!.IsEnabled.Should().BeTrue();
        updated.NextRunTime.Should().BeAfter(_now);
        _mockQueueManager.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task StopChecks_ShouldEndTheRunningCheck_AndTheSchedulesWaitingForIt_UntilTheirNextTime()
    {
        var channel = await AddChannelAsync();
        var checks = 0;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _mockCheckRunner.Setup(r => r.CheckChannelAsync(channel.Id, CheckTrigger.Schedule, It.IsAny<CancellationToken>())).Returns(async (int _, CheckTrigger _, CancellationToken stop) =>
        {
            checks++;
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, stop).ContinueWith(_ => { }, TaskScheduler.Default);
            return new ChannelCheckRun(new OperationHistoryEntry(), new ChannelCheckResult { Success = false, ErrorMessage = "Cancelled by user" });
        });
        foreach (var name in new[] { "First", "Second" })
        {
            await _scheduledDownloadRepository.AddAsync(new ScheduledDownload
            {
                Name = name,
                ChannelId = channel.Id,
                ScheduleType = ScheduleType.Daily,
                IsEnabled = true,
                NextRunTime = _now.AddMinutes(-1),
                CreatedAt = DateTime.UtcNow
            });
        }

        var processing = _service.ProcessSchedulesAsync();
        await entered.Task;
        _service.StopChecks();
        await processing.WaitAsync(TimeSpan.FromSeconds(20));

        checks.Should().Be(1, "the second schedule does not begin");
        var schedules = await _scheduledDownloadRepository.GetAllAsync();
        schedules.Should().HaveCount(2).And.OnlyContain(s => s.LastResult == "Stopped after 0 of 1 checks" && s.NextRunTime > _now && s.IsEnabled);

        // Only what ran then is stopped
        GivenCheckFinds(channel.Id, null, "new1");
        (await _service.ExecuteScheduleAsync(schedules.First().Id)).Should().Be("Queued 1 of 1 videos");
    }

    [Fact]
    public async Task ExecuteScheduleAsync_DeletedChannel_ShouldSwitchTheScheduleOff()
    {
        var channel = await AddChannelAsync();
        var schedule = await _scheduledDownloadRepository.AddAsync(new ScheduledDownload
        {
            Name = "Orphan",
            ChannelId = channel.Id,
            ScheduleType = ScheduleType.Daily,
            NextRunTime = _now.AddMinutes(-1),
            CreatedAt = DateTime.UtcNow
        });
        _context.Channels.Remove(channel);
        await _context.SaveChangesAsync();

        (await _service.ExecuteScheduleAsync(schedule.Id)).Should().Be(SchedulerService.ChannelGone);
        await _service.ProcessSchedulesAsync();

        var updated = await _scheduledDownloadRepository.GetByIdAsync(schedule.Id);
        updated!.IsEnabled.Should().BeFalse();
        updated.LastResult.Should().Be("Channel no longer exists");
        _mockCheckRunner.VerifyNoOtherCalls();
        _mockQueueManager.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ProcessSchedulesAsync_MissedForFiveDays_ShouldRunOnce()
    {
        var channel = await AddChannelAsync();
        GivenCheckFinds(channel.Id, null, "v1");
        await _scheduledDownloadRepository.AddAsync(new ScheduledDownload
        {
            Name = "Nightly",
            ChannelId = channel.Id,
            ScheduleType = ScheduleType.Daily,
            NextRunTime = _now.AddDays(-5),
            CreatedAt = DateTime.UtcNow
        });

        // The app starts, then the timer comes round three more times
        for (var cycle = 0; cycle < 4; cycle++)
        {
            await _service.ProcessSchedulesAsync();
            _now = _now.AddMinutes(1);
        }

        _mockCheckRunner.Verify(r => r.CheckChannelAsync(channel.Id, CheckTrigger.Schedule, It.IsAny<CancellationToken>()), Times.Once);
        var schedule = (await _scheduledDownloadRepository.GetAllAsync()).Single();
        schedule.NextRunTime.Should().BeAfter(_now).And.BeBefore(_now.AddDays(1));
    }

    [Fact]
    public async Task ProcessSchedulesAsync_WhileYtDlpIsUpdated_ShouldWaitForTheNextCycle()
    {
        var channel = await AddChannelAsync();
        GivenCheckFinds(channel.Id, null);
        var due = _now.AddMinutes(-1);
        await _scheduledDownloadRepository.AddAsync(new ScheduledDownload
        {
            Name = "Nightly",
            ChannelId = channel.Id,
            ScheduleType = ScheduleType.Daily,
            NextRunTime = due,
            CreatedAt = DateTime.UtcNow
        });

        _updatingYtDlp = true;
        await _service.ProcessSchedulesAsync();
        _mockCheckRunner.Verify(r => r.CheckChannelAsync(It.IsAny<int>(), It.IsAny<CheckTrigger>(), It.IsAny<CancellationToken>()), Times.Never);
        (await _scheduledDownloadRepository.GetAllAsync()).Single().NextRunTime.Should().Be(due);

        _updatingYtDlp = false;
        await _service.ProcessSchedulesAsync();
        _mockCheckRunner.Verify(r => r.CheckChannelAsync(channel.Id, CheckTrigger.Schedule, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteScheduleAsync_RunNow_ShouldRunASwitchedOffScheduleAndKeepItsNextTime()
    {
        var next = _now.AddDays(3);
        var schedule = await _scheduledDownloadRepository.AddAsync(new ScheduledDownload
        {
            Name = "Later",
            Url = "https://youtube.com/watch?v=later",
            ScheduleType = ScheduleType.Once,
            NextRunTime = next,
            IsEnabled = false,
            CreatedAt = DateTime.UtcNow
        });

        (await _service.ExecuteScheduleAsync(schedule.Id)).Should().BeNull("a switched-off schedule does not run by itself");
        (await _service.ExecuteScheduleAsync(schedule.Id, runNow: true)).Should().Be("Queued https://youtube.com/watch?v=later");

        var updated = await _scheduledDownloadRepository.GetByIdAsync(schedule.Id);
        updated!.NextRunTime.Should().Be(next);
        updated.IsEnabled.Should().BeFalse();
        updated.LastRunTime.Should().Be(_now);
        _mockQueueManager.Verify(m => m.AddToQueueAsync("https://youtube.com/watch?v=later", It.IsAny<DownloadPriority>()), Times.Once);
    }

    [Fact]
    public void YtDlpUpdateGate_ShouldSayAnUpdateRunsUntilItEnds()
    {
        using (YtDlpUpdateGate.Begin())
        {
            YtDlpUpdateGate.IsUpdating.Should().BeTrue();
        }
    }

    #endregion

    #region Background Scheduler Tests

    [Fact]
    public async Task ProcessSchedulesAsync_WithDueSchedule_ShouldExecute()
    {
        // Arrange
        var schedule = new ScheduledDownload
        {
            Name = "Auto Execute",
            Url = "https://youtube.com/watch?v=test",
            ScheduleType = ScheduleType.Daily,
            NextRunTime = DateTime.UtcNow.AddMinutes(-1),
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow
        };
        await _scheduledDownloadRepository.AddAsync(schedule);

        // Act
        await _service.ProcessSchedulesAsync();

        // Assert
        _mockQueueManager.Verify(
            m => m.AddToQueueAsync(It.IsAny<string>(), It.IsAny<DownloadPriority>()),
            Times.Once);
    }

    [Fact]
    public async Task StartAsync_ShouldBeginProcessing()
    {
        // Act
        await _service.StartAsync(CancellationToken.None);

        // Wait for initial processing to complete (timer fires immediately)
        await Task.Delay(100);

        // Assert - Service should be running
        var stats = await _service.GetStatisticsAsync();
        stats.Should().NotBeNull();
    }

    [Fact]
    public async Task StopAsync_ShouldStopProcessing()
    {
        // Arrange
        await _service.StartAsync(CancellationToken.None);
        await Task.Delay(100); // Wait for initial processing

        // Act
        await _service.StopAsync(CancellationToken.None);

        // Assert - Service should be stopped (no error on stop)
        var stats = await _service.GetStatisticsAsync();
        stats.Should().NotBeNull();
    }

    #endregion

    #region CRUD Operation Tests

    [Fact]
    public async Task CreateScheduleAsync_ValidSchedule_ShouldCreateSuccessfully()
    {
        // Arrange
        var schedule = new ScheduledDownload
        {
            Name = "New Schedule",
            Url = "https://youtube.com/watch?v=test",
            ScheduleType = ScheduleType.Weekly,
            NextRunTime = DateTime.UtcNow.AddDays(1),
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow
        };

        // Act
        var result = await _service.CreateScheduleAsync(schedule);

        // Assert
        result.Should().NotBeNull();
        result.Id.Should().BeGreaterThan(0);
        result.Name.Should().Be("New Schedule");
    }

    [Fact]
    public async Task UpdateScheduleAsync_ExistingSchedule_ShouldUpdate()
    {
        // Arrange
        var schedule = new ScheduledDownload
        {
            Name = "Original Name",
            Url = "https://youtube.com/watch?v=test",
            ScheduleType = ScheduleType.Daily,
            NextRunTime = DateTime.UtcNow.AddDays(1),
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow
        };
        schedule = await _scheduledDownloadRepository.AddAsync(schedule);

        // Act
        schedule.Name = "Updated Name";
        var result = await _service.UpdateScheduleAsync(schedule);

        // Assert
        result.Name.Should().Be("Updated Name");
        result.UpdatedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task DeleteScheduleAsync_ExistingSchedule_ShouldDelete()
    {
        // Arrange
        var schedule = new ScheduledDownload
        {
            Name = "To Delete",
            Url = "https://youtube.com/watch?v=test",
            ScheduleType = ScheduleType.Daily,
            NextRunTime = DateTime.UtcNow.AddDays(1),
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow
        };
        schedule = await _scheduledDownloadRepository.AddAsync(schedule);

        // Act
        await _service.DeleteScheduleAsync(schedule.Id);

        // Assert
        var deleted = await _scheduledDownloadRepository.GetByIdAsync(schedule.Id);
        deleted.Should().BeNull();
    }

    [Fact]
    public async Task GetStatisticsAsync_ShouldReturnCorrectCounts()
    {
        // Arrange - Create mix of enabled/disabled schedules
        await _scheduledDownloadRepository.AddAsync(new ScheduledDownload
        {
            Name = "Enabled 1",
            Url = "https://youtube.com/watch?v=1",
            ScheduleType = ScheduleType.Daily,
            NextRunTime = DateTime.UtcNow.AddDays(1),
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow
        });

        await _scheduledDownloadRepository.AddAsync(new ScheduledDownload
        {
            Name = "Enabled 2",
            Url = "https://youtube.com/watch?v=2",
            ScheduleType = ScheduleType.Weekly,
            NextRunTime = DateTime.UtcNow.AddDays(1),
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow
        });

        await _scheduledDownloadRepository.AddAsync(new ScheduledDownload
        {
            Name = "Disabled",
            Url = "https://youtube.com/watch?v=3",
            ScheduleType = ScheduleType.Monthly,
            NextRunTime = DateTime.UtcNow.AddDays(1),
            IsEnabled = false,
            CreatedAt = DateTime.UtcNow
        });

        // Act
        var stats = await _service.GetStatisticsAsync();

        // Assert
        stats.TotalSchedules.Should().Be(3);
        stats.EnabledSchedules.Should().Be(2);
        stats.DisabledSchedules.Should().Be(1);
    }

    #endregion
}
