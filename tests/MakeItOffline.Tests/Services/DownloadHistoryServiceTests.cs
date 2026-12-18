using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// The download history graphs (Tartube's history tab): downloads added up in SQL per quarter hour, then put into the
/// days, weeks and months of the person's own time zone.
/// </summary>
public sealed class DownloadHistoryServiceTests : IDisposable
{
    private static readonly TimeZoneInfo India = TimeZoneInfo.CreateCustomTimeZone("Test/India", TimeSpan.FromHours(5.5), "India", "India");
    private static readonly TimeZoneInfo Nepal = TimeZoneInfo.CreateCustomTimeZone("Test/Nepal", new TimeSpan(5, 45, 0), "Nepal", "Nepal");
    private static readonly TimeZoneInfo Pacific = TimeZoneInfo.CreateCustomTimeZone("Test/Pacific", TimeSpan.FromHours(-8), "Pacific", "Pacific");

    /// <summary>+1 hour, +2 in summer, from the last Sunday of March to the last Sunday of October, like Paris.</summary>
    private static readonly TimeZoneInfo Paris = TimeZoneInfo.CreateCustomTimeZone("Test/Paris", TimeSpan.FromHours(1), "Paris", "Paris", "Paris summer",
    [
        TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2000, 1, 1), new DateTime(2099, 12, 31), TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 5, DayOfWeek.Sunday),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 3, 0, 0), 10, 5, DayOfWeek.Sunday))
    ]);

    private static readonly DateTime Now = new(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);

    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;

    public DownloadHistoryServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
    }

    public void Dispose() => _connection.Dispose();

    private static DateTime Utc(int year, int month, int day, int hour = 0, int minute = 0, int second = 0) =>
        new(year, month, day, hour, minute, second, DateTimeKind.Utc);

    private static HistorySlot Slot(DateTime utc, int videos = 1, long bytes = 0) => new(utc, videos, bytes);

    [Fact]
    public void Days_ShouldEndToday_AndShowThirtyBars_EmptyOnesToo()
    {
        var buckets = DownloadHistoryBuckets.Build([], HistoryPeriod.Day, Now, TimeZoneInfo.Utc, DayOfWeek.Monday);

        buckets.Should().HaveCount(30);
        buckets[^1].Start.Should().Be(new DateTime(2026, 12, 17));
        buckets[0].Start.Should().Be(new DateTime(2026, 11, 18));
        buckets.Should().OnlyContain(b => b.Videos == 0 && b.Bytes == 0);
    }

    [Fact]
    public void Days_ShouldBeCutAtLocalMidnight_InAHalfHourTimeZone()
    {
        // 18:29 UTC is 23:59 in India, 18:30 UTC is midnight
        var buckets = DownloadHistoryBuckets.Build(
            [Slot(Utc(2026, 12, 16, 18, 15), 1, 100), Slot(Utc(2026, 12, 16, 18, 30), 2, 200)],
            HistoryPeriod.Day, Now, India, DayOfWeek.Monday);

        buckets.Single(b => b.Start == new DateTime(2026, 12, 16)).Videos.Should().Be(1);
        buckets.Single(b => b.Start == new DateTime(2026, 12, 17)).Should().Match<HistoryBucket>(b => b.Videos == 2 && b.Bytes == 200);
    }

    [Fact]
    public void Days_ShouldBeCutAtLocalMidnight_InAQuarterHourTimeZone()
    {
        // Nepal is 5:45 ahead: 18:00 UTC is 23:45, 18:15 UTC is midnight
        var buckets = DownloadHistoryBuckets.Build([Slot(Utc(2026, 12, 15, 18, 0)), Slot(Utc(2026, 12, 15, 18, 15))],
            HistoryPeriod.Day, Now, Nepal, DayOfWeek.Monday);

        buckets.Single(b => b.Start == new DateTime(2026, 12, 15)).Videos.Should().Be(1);
        buckets.Single(b => b.Start == new DateTime(2026, 12, 16)).Videos.Should().Be(1);
    }

    [Fact]
    public void Days_ShouldFollowSummerTime()
    {
        // Paris moves to summer time on Sunday 29 March 2026: midnight of the 30th is 22:00 UTC, not 23:00
        var now = Utc(2026, 4, 5, 12);
        var buckets = DownloadHistoryBuckets.Build([Slot(Utc(2026, 3, 28, 22, 15)), Slot(Utc(2026, 3, 29, 22, 15))],
            HistoryPeriod.Day, now, Paris, DayOfWeek.Monday);

        buckets.Single(b => b.Start == new DateTime(2026, 3, 28)).Videos.Should().Be(1, "22:15 UTC is 23:15 in winter time");
        buckets.Single(b => b.Start == new DateTime(2026, 3, 29)).Videos.Should().Be(0);
        buckets.Single(b => b.Start == new DateTime(2026, 3, 30)).Videos.Should().Be(1, "22:15 UTC is 00:15 in summer time");
    }

    [Fact]
    public void Days_BehindUtc_ShouldPutAnEveningDownloadOnTheDayBefore()
    {
        var buckets = DownloadHistoryBuckets.Build([Slot(Utc(2026, 12, 17, 3, 0))], HistoryPeriod.Day, Now, Pacific, DayOfWeek.Monday);

        buckets.Single(b => b.Videos == 1).Start.Should().Be(new DateTime(2026, 12, 16));
        buckets[^1].Start.Should().Be(new DateTime(2026, 12, 17), "it is 04:00 on the 17th in the Pacific zone");
    }

    [Theory]
    [InlineData(DayOfWeek.Monday, 14)]
    [InlineData(DayOfWeek.Sunday, 13)]
    [InlineData(DayOfWeek.Saturday, 12)]
    public void Weeks_ShouldStartOnTheCulturesFirstDay(DayOfWeek firstDay, int startDay)
    {
        // 17 December 2026 is a Thursday
        var buckets = DownloadHistoryBuckets.Build([Slot(Utc(2026, 12, 17, 9))], HistoryPeriod.Week, Now, TimeZoneInfo.Utc, firstDay);

        buckets.Should().HaveCount(26);
        buckets[^1].Start.Should().Be(new DateTime(2026, 12, startDay));
        buckets[^1].Videos.Should().Be(1);
        buckets.Zip(buckets.Skip(1)).Should().OnlyContain(pair => (pair.Second.Start - pair.First.Start).TotalDays == 7);
    }

    [Fact]
    public void Weeks_ShouldPutTheFirstDayInTheNewWeek_AndTheDayBeforeInTheOldOne()
    {
        var buckets = DownloadHistoryBuckets.Build(
            [Slot(Utc(2026, 12, 13, 23, 45)), Slot(Utc(2026, 12, 14, 0, 0))], HistoryPeriod.Week, Now, TimeZoneInfo.Utc, DayOfWeek.Monday);

        buckets.Single(b => b.Start == new DateTime(2026, 12, 7)).Videos.Should().Be(1);
        buckets.Single(b => b.Start == new DateTime(2026, 12, 14)).Videos.Should().Be(1);
    }

    [Fact]
    public void Months_ShouldShowTwoYears_AcrossTheNewYear()
    {
        var now = Utc(2027, 1, 1, 0, 30);
        var buckets = DownloadHistoryBuckets.Build(
            [Slot(Utc(2026, 12, 31, 23, 45), 1, 10), Slot(Utc(2027, 1, 1, 0, 0), 1, 20), Slot(Utc(2024, 12, 31), 5, 50)],
            HistoryPeriod.Month, now, TimeZoneInfo.Utc, DayOfWeek.Monday);

        buckets.Should().HaveCount(24);
        buckets[0].Start.Should().Be(new DateTime(2025, 2, 1));
        buckets[^1].Should().Match<HistoryBucket>(b => b.Start == new DateTime(2027, 1, 1) && b.Videos == 1 && b.Bytes == 20);
        buckets[^2].Should().Match<HistoryBucket>(b => b.Start == new DateTime(2026, 12, 1) && b.Videos == 1 && b.Bytes == 10);
        buckets.Sum(b => b.Videos).Should().Be(2, "a download before the oldest bar is left out");
    }

    [Fact]
    public void SinceUtc_ShouldBeBeforeTheOldestBarInEveryTimeZone()
    {
        foreach (var zone in new[] { India, Nepal, Pacific, Paris, TimeZoneInfo.Utc })
            foreach (var period in Enum.GetValues<HistoryPeriod>())
            {
                var first = DownloadHistoryBuckets.FirstStart(Now, period, zone, DayOfWeek.Monday);
                DownloadHistoryBuckets.SinceUtc(Now, period, zone, DayOfWeek.Monday).Should().BeBefore(TimeZoneInfo.ConvertTimeToUtc(first, zone));
            }
    }

    private async Task SeedAsync()
    {
        await using var context = _factory.CreateDbContext();
        var lectures = new Channel { Name = "Lectures", Url = "https://www.youtube.com/@lectures", CreatedAt = Now };
        var music = new Channel { Name = "Music", Url = "https://www.youtube.com/@music", CreatedAt = Now };
        context.Channels.AddRange(lectures, music);
        var i = 0;
        Video Make(DateTime? downloaded, long? size, Channel? channel) => new()
        {
            Url = $"https://www.youtube.com/watch?v=history{++i:D4}",
            Title = $"Video {i}",
            Status = downloaded == null ? DownloadStatus.Queued : DownloadStatus.Complete,
            DownloadedAt = downloaded,
            FileSizeBytes = size,
            Channel = channel,
            CreatedAt = Now
        };
        context.Videos.AddRange(
            Make(Utc(2026, 12, 16, 18, 29, 59), 100, lectures),
            Make(Utc(2026, 12, 16, 18, 30), 200, lectures),
            Make(Utc(2026, 12, 17, 1, 0), null, null),
            Make(Utc(2026, 12, 17, 1, 5), 50, music),
            Make(Utc(2026, 10, 1, 12, 0), 999, lectures),
            Make(null, 777, lectures));
        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task WholeLibrary_ShouldAddUpVideosAndSizesPerLocalDay()
    {
        await SeedAsync();
        var history = new DownloadHistoryService(_factory, () => Now, India);

        var buckets = await history.GetAsync(null, HistoryPeriod.Day);

        buckets.Single(b => b.Start == new DateTime(2026, 12, 16)).Should().Match<HistoryBucket>(b => b.Videos == 1 && b.Bytes == 100);
        buckets.Single(b => b.Start == new DateTime(2026, 12, 17)).Should().Match<HistoryBucket>(b => b.Videos == 3 && b.Bytes == 250,
            "a video without a size counts, with no bytes");
        buckets.Sum(b => b.Videos).Should().Be(4, "October is before the oldest day and a video not downloaded has no time");
    }

    [Fact]
    public async Task OneChannel_ShouldCountOnlyItsVideos()
    {
        await SeedAsync();
        await using var context = _factory.CreateDbContext();
        var lectures = await context.Channels.SingleAsync(c => c.Name == "Lectures");
        var history = new DownloadHistoryService(_factory, () => Now, India);

        var days = await history.GetAsync(lectures.Id, HistoryPeriod.Day);
        var months = await history.GetAsync(lectures.Id, HistoryPeriod.Month);

        days.Where(b => b.Videos > 0).Select(b => (b.Start.Day, b.Videos, b.Bytes)).Should().Equal((16, 1, 100L), (17, 1, 200L));
        months.Single(b => b.Start == new DateTime(2026, 12, 1)).Videos.Should().Be(2);
        months.Single(b => b.Start == new DateTime(2026, 10, 1)).Bytes.Should().Be(999);
    }

    [Fact]
    public void Bucket_ShouldSayWhatItHolds()
    {
        var bucket = new HistoryBucket(new DateTime(2026, 12, 14), HistoryPeriod.Week, 3, 2048);

        bucket.Text.Should().StartWith("Week of ").And.Contain("3 videos").And.Contain(DiskSpace.Format(2048));
        bucket.Label.Should().NotBeNullOrWhiteSpace();
    }
}
