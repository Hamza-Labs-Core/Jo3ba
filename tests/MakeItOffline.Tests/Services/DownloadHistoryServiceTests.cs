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
    public void Hours_ShouldShowTheLastDay()
    {
        var buckets = DownloadHistoryBuckets.Build([Slot(Utc(2026, 12, 17, 11, 45)), Slot(Utc(2026, 12, 17, 12, 0), 2, 200), Slot(Utc(2026, 12, 16, 12, 45))],
            HistoryPeriod.Hour, Now, TimeZoneInfo.Utc, DayOfWeek.Monday);

        buckets.Should().HaveCount(24);
        buckets[0].Start.Should().Be(new DateTime(2026, 12, 16, 13, 0, 0));
        buckets[^1].Should().Match<HistoryBucket>(b => b.Start == new DateTime(2026, 12, 17, 12, 0, 0) && b.Videos == 2 && b.Bytes == 200);
        buckets[^2].Videos.Should().Be(1);
        buckets.Sum(b => b.Videos).Should().Be(3, "a download before the first bar is left out");
    }

    [Fact]
    public void Quarters_ShouldShowTenYears()
    {
        var buckets = DownloadHistoryBuckets.Build([Slot(Utc(2026, 9, 30, 23, 45)), Slot(Utc(2026, 10, 1), 2), Slot(Utc(2017, 2, 1), 3)],
            HistoryPeriod.Quarter, Now, TimeZoneInfo.Utc, DayOfWeek.Monday);

        buckets.Should().HaveCount(40);
        buckets[0].Should().Match<HistoryBucket>(b => b.Start == new DateTime(2017, 1, 1) && b.Videos == 3);
        buckets[^1].Should().Match<HistoryBucket>(b => b.Start == new DateTime(2026, 10, 1) && b.Videos == 2);
        buckets[^2].Videos.Should().Be(1);
        buckets[^1].Label.Should().Be("Q4 2026");
        buckets[^1].Text.Should().Contain("Q4 2026");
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
    public async Task OnePlaylist_ShouldCountOnlyItsVideos()
    {
        await SeedAsync();
        await using (var context = _factory.CreateDbContext())
        {
            var playlist = new Playlist { Name = "Picks", Url = "https://www.youtube.com/playlist?list=picks", CreatedAt = Now };
            context.Playlists.Add(playlist);
            var picked = await context.Videos.Where(v => v.FileSizeBytes == 200 || v.FileSizeBytes == 50).ToListAsync();
            foreach (var video in picked)
                context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = video, AddedAt = Now });
            await context.SaveChangesAsync();
        }

        await using var read = _factory.CreateDbContext();
        var id = (await read.Playlists.SingleAsync()).Id;
        var history = new DownloadHistoryService(_factory, () => Now, India);

        var days = await history.GetAsync(HistoryScope.Playlist(id), HistoryGraph.Downloads, HistoryPeriod.Day);

        days.Sum(b => b.Videos).Should().Be(2);
        days.Sum(b => b.Bytes).Should().Be(250);
    }

    [Fact]
    public async Task LibraryFolder_ShouldCountItsVideos_ItsSubfolders_AndItsChannels()
    {
        await SeedAsync();
        int topId;
        await using (var context = _factory.CreateDbContext())
        {
            var top = new Folder { Name = "Study" };
            var sub = new Folder { Name = "Maths", ParentFolder = top };
            context.Folders.AddRange(top, sub);
            await context.SaveChangesAsync();
            topId = top.Id;
            var lectures = await context.Channels.SingleAsync(c => c.Name == "Lectures");
            lectures.LibraryFolderId = sub.Id;
            var loose = await context.Videos.SingleAsync(v => v.FileSizeBytes == 50);
            loose.FolderId = top.Id;
            await context.SaveChangesAsync();
        }

        var history = new DownloadHistoryService(_factory, () => Now, India);

        var months = await history.GetAsync(HistoryScope.LibraryFolder(topId), HistoryGraph.Downloads, HistoryPeriod.Month);

        months.Sum(b => b.Videos).Should().Be(4, "the three downloaded Lectures videos come through the subfolder, the Music one is filed in the folder");
        months.Sum(b => b.Bytes).Should().Be(100 + 200 + 999 + 50);
    }

    [Fact]
    public async Task Sizes_ShouldBeCountedInTartubesRanges()
    {
        await using (var context = _factory.CreateDbContext())
        {
            var i = 0;
            Video Make(long? size, int? seconds) => new()
            {
                Url = $"https://www.youtube.com/watch?v=size{++i:D4}",
                Title = $"Video {i}",
                Status = DownloadStatus.Complete,
                FileSizeBytes = size,
                DurationSeconds = seconds,
                CreatedAt = Now
            };
            context.Videos.AddRange(Make(5_000_000, 5), Make(9_999_999, 59), Make(10_000_000, 60), Make(6_000_000_000, 20_000), Make(null, null));
            await context.SaveChangesAsync();
        }

        var history = new DownloadHistoryService(_factory, () => Now, India);

        var sizes = await history.GetAsync(HistoryScope.Library, HistoryGraph.FileSize, HistoryPeriod.Day);
        var lengths = await history.GetAsync(HistoryScope.Library, HistoryGraph.Duration, HistoryPeriod.Day);

        sizes.Should().HaveCount(HistoryCategories.SizeLimits.Count + 1);
        sizes[0].Videos.Should().Be(2, "below 10 MB");
        sizes[1].Videos.Should().Be(1, "10 MB is in the next range");
        sizes[^1].Videos.Should().Be(1, "above 5 GB");
        sizes.Sum(b => b.Videos).Should().Be(4, "a video without a size is left out");
        sizes[0].Label.Should().Contain("10 MB");
        lengths[0].Videos.Should().Be(1, "below 10 s");
        lengths[1].Videos.Should().Be(1, "below a minute");
        lengths[2].Videos.Should().Be(1, "a minute is in the next range");
        lengths[^1].Videos.Should().Be(1);
    }

    [Fact]
    public async Task Uploads_ShouldCountTheUploadDays()
    {
        await using (var context = _factory.CreateDbContext())
        {
            context.Videos.AddRange(
                new Video { Url = "https://www.youtube.com/watch?v=upload0001", Title = "A", UploadDate = new DateTime(2026, 12, 10), CreatedAt = Now },
                new Video { Url = "https://www.youtube.com/watch?v=upload0002", Title = "B", UploadDate = new DateTime(2026, 12, 10), CreatedAt = Now },
                new Video { Url = "https://www.youtube.com/watch?v=upload0003", Title = "C", UploadDate = new DateTime(2026, 12, 12), CreatedAt = Now });
            await context.SaveChangesAsync();
        }

        var history = new DownloadHistoryService(_factory, () => Now, India);

        var days = await history.GetAsync(HistoryScope.Library, HistoryGraph.Uploads, HistoryPeriod.Day);

        days.Single(b => b.Start == new DateTime(2026, 12, 10)).Videos.Should().Be(2, "an upload date is a day on the site's calendar, not moved to India's time");
        days.Single(b => b.Start == new DateTime(2026, 12, 12)).Videos.Should().Be(1);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(9_999_999, 0)]
    [InlineData(10_000_000, 1)]
    [InlineData(5_000_000_000, 9)]
    [InlineData(long.MaxValue, 9)]
    public void Category_ShouldBeTheFirstRangeBelowItsLimit(long bytes, int index)
    {
        HistoryCategories.IndexOf(bytes, HistoryCategories.SizeLimits).Should().Be(index);
    }

    [Fact]
    public void Bucket_ShouldSayWhatItHolds()
    {
        var bucket = new HistoryBucket(new DateTime(2026, 12, 14), HistoryPeriod.Week, 3, 2048);

        bucket.Text.Should().StartWith("Week of ").And.Contain("3 videos").And.Contain(DiskSpace.Format(2048));
        bucket.Label.Should().NotBeNullOrWhiteSpace();
    }
}
