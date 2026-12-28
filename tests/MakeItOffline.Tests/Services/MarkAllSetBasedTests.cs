using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Marking all videos of a channel, playlist or folder changes them in the database at once, without loading them, and
/// never on the window's thread: a channel may have tens of thousands.
/// </summary>
public sealed class MarkAllSetBasedTests : IDisposable
{
    private sealed class Commands : DbCommandInterceptor
    {
        public ConcurrentQueue<(string Text, int Thread)> Seen { get; } = [];

        private void Add(DbCommand command) => Seen.Enqueue((command.CommandText, Environment.CurrentManagedThreadId));

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Add(command);
            return new(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Add(command);
            return new(result);
        }
    }

    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly Commands _commands = new();
    private readonly TestDbContextFactory _factory;

    public MarkAllSetBasedTests()
    {
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).AddInterceptors(_commands).Options;
        _factory = new TestDbContextFactory(options);
        using var context = _factory.CreateDbContext();
        context.Database.EnsureCreated();
        var channel = new Channel { Url = "https://www.youtube.com/@many", Name = "Many", CreatedAt = DateTime.UtcNow };
        context.Channels.Add(channel);
        for (var i = 0; i < 1200; i++)
            context.Videos.Add(new Video { Url = $"https://example.com/{i}", Title = $"Video {i}", CreatedAt = DateTime.UtcNow, Channel = channel, Status = DownloadStatus.Complete });
        context.SaveChanges();
    }

    public void Dispose() => _connection.Dispose();

    public static TheoryData<VideoMark, bool> Marks
    {
        get
        {
            var data = new TheoryData<VideoMark, bool>();
            foreach (var mark in Enum.GetValues<VideoMark>())
            {
                data.Add(mark, true);
                data.Add(mark, false);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Marks))]
    public async Task MarkAll_ShouldNotLoadTheVideos(VideoMark mark, bool on)
    {
        var service = new VideoStateService(_factory);
        var scope = new LibraryFilter { ChannelId = 1 };
        await service.MarkAllAsync(scope, mark, !on);
        _commands.Seen.Clear();

        (await service.MarkAllAsync(scope, mark, on)).Should().Be(1200);

        _commands.Seen.Where(c => c.Text.TrimStart().StartsWith("SELECT", StringComparison.Ordinal) && c.Text.Contains("\"Title\""))
            .Should().BeEmpty("no video is read whole");
        _commands.Seen.Count(c => c.Text.Contains("UPDATE \"Videos\"")).Should().BeLessThanOrEqualTo(2);
    }

    [Fact]
    public async Task Favourite_ShouldChangeOnlyVideosWhoseMarkDiffers()
    {
        var before = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await using (var context = _factory.CreateDbContext())
        {
            await context.Videos.Where(v => v.Id <= 5)
                .ExecuteUpdateAsync(u => u.SetProperty(v => v.IsFavorite, true).SetProperty(v => v.FavoriteChangedAt, before));
        }

        (await new FavoriteContainers(_factory).SetAsync(FavoriteContainerKind.Channel, 1, true)).Should().BeTrue();

        await using var check = _factory.CreateDbContext();
        (await check.Videos.CountAsync(v => v.IsFavorite)).Should().Be(1200);
        (await check.Videos.CountAsync(v => v.FavoriteChangedAt == before)).Should().Be(5, "those were favourites already");
        (await check.Videos.CountAsync(v => v.FavoriteChangedAt > before)).Should().Be(1195);
    }

    [Fact]
    public async Task FromTheWindow_ShouldRunOnABackgroundThread()
    {
        _commands.Seen.Clear();
        var threads = new HashSet<int>();
        var window = new Thread(() =>
        {
            threads.Add(Environment.CurrentManagedThreadId);
            new FavoriteContainers(_factory) { IsOnUiThread = () => Environment.CurrentManagedThreadId == threads.Single() }
                .SetAsync(FavoriteContainerKind.Channel, 1, true).GetAwaiter().GetResult();
            new VideoStateService(_factory) { IsOnUiThread = () => Environment.CurrentManagedThreadId == threads.Single() }
                .MarkAllAsync(new LibraryFilter { ChannelId = 1 }, VideoMark.Bookmarked, true).GetAwaiter().GetResult();
        });
        window.Start();
        await Task.Run(window.Join);

        _commands.Seen.Should().NotBeEmpty();
        _commands.Seen.Select(c => c.Thread).Should().NotIntersectWith(threads);
    }

    /// <summary>Every column a mark changes, on a video of each kind, as marking the videos one by one does.</summary>
    [Theory]
    [MemberData(nameof(Marks))]
    public async Task MarkAll_ShouldChangeWhatMarkingEachVideoChanges(VideoMark mark, bool on)
    {
        var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        int one, all;
        await using (var context = _factory.CreateDbContext())
        {
            var channels = new[] { "one", "all" }.Select(n => new Channel { Url = n, Name = n, CreatedAt = old }).ToList();
            foreach (var channel in channels)
            {
                Video Add(string name, Action<Video>? change = null)
                {
                    var video = new Video { Url = $"{channel.Name}/{name}", Title = name, CreatedAt = old, Channel = channel };
                    change?.Invoke(video);
                    context.Videos.Add(video);
                    return video;
                }

                Add("plain");
                Add("file", v => (v.Status, v.FilePath, v.DownloadedAt, v.IsNew, v.NewSince) = (DownloadStatus.Complete, "C:/videos/a.mp4", old, true, old));
                Add("unlinked", v => (v.UnlinkedFilePath, v.MarkedNotDownloadedAt, v.ErrorMessage) = ("C:/videos/b.mp4", old, "failed"));
                Add("removed", v => (v.Status, v.FilePath, v.FileRemovedAt) = (DownloadStatus.Complete, "C:/videos/c.mp4", old));
                Add("kept", v => (v.Status, v.FilePath) = (DownloadStatus.Queued, "C:/videos/d.mp4"));
                Add("marked", v => (v.IsFavorite, v.IsWatchLater, v.WatchLaterSince, v.IsBookmarked, v.BookmarkedAt, v.IsArchived, v.ArchivedAt) =
                    (true, true, old, true, old, true, old));
                Add("missing", v => (v.IsMissing, v.MissingDetectedAt, v.MissingReason) = (true, old, "Removed online"));
                context.WatchHistories.Add(new WatchHistory { VideoId = 0, Video = Add("watched", v => v.IsNew = true), IsWatched = true, PercentComplete = 95, LastWatchedAt = old, CreatedAt = old });
                context.WatchHistories.Add(new WatchHistory { VideoId = 0, Video = Add("started"), PercentComplete = 40, LastPositionSeconds = 12, LastWatchedAt = old, CreatedAt = old });
            }

            await context.SaveChangesAsync();
            (one, all) = (channels[0].Id, channels[1].Id);
        }

        var service = new VideoStateService(_factory);
        int[] ids;
        await using (var context = _factory.CreateDbContext())
        {
            // Only downloaded videos become new or archived when all are marked
            var downloadedOnly = on && mark is (VideoMark.New or VideoMark.Archived);
            ids = await context.Videos.Where(v => v.ChannelId == one && (!downloadedOnly || v.Status == DownloadStatus.Complete))
                .Select(v => v.Id).ToArrayAsync();
        }

        var expected = mark switch
        {
            VideoMark.Downloaded => await service.SetDownloadedAsync(ids, on),
            VideoMark.Watched => await service.SetWatchedAsync(ids, on),
            VideoMark.New => await service.SetNewAsync(ids, on),
            VideoMark.Favourite => await service.SetFavoriteAsync(ids, on),
            VideoMark.WatchLater => await service.SetWatchLaterAsync(ids, on),
            VideoMark.Bookmarked => await service.SetBookmarkedAsync(ids, on),
            VideoMark.Missing => await service.SetMissingAsync(ids, on),
            _ => on ? 2 : 1 // Archived is only marked for all at once
        };

        (await service.MarkAllAsync(new LibraryFilter { ChannelId = all }, mark, on)).Should().Be(expected);

        if (mark != VideoMark.Archived)
            (await StateAsync(all)).Should().Equal(await StateAsync(one));
    }

    private async Task<List<string>> StateAsync(int channelId)
    {
        await using var context = _factory.CreateDbContext();
        var histories = await context.WatchHistories.AsNoTracking().ToDictionaryAsync(w => w.VideoId);
        // A time is compared as never, long ago or now
        static string When(DateTime? time) => time == null ? "-" : time.Value.Year == 2020 ? "old" : "now";
        return (await context.Videos.AsNoTracking().Where(v => v.ChannelId == channelId).OrderBy(v => v.Title).ToListAsync()).Select(v =>
        {
            var watched = histories.GetValueOrDefault(v.Id);
            return $"{v.Title}: {v.Status} {When(v.DownloadedAt)} file={v.FilePath} unlinked={v.UnlinkedFilePath} removed={When(v.FileRemovedAt)} " +
                   $"notDownloaded={When(v.MarkedNotDownloadedAt)} error={v.ErrorMessage} new={v.IsNew} {When(v.NewSince)} " +
                   $"favourite={v.IsFavorite} {When(v.FavoriteChangedAt)} later={v.IsWatchLater} {When(v.WatchLaterSince)} " +
                   $"bookmark={v.IsBookmarked} {When(v.BookmarkedAt)} archived={v.IsArchived} {When(v.ArchivedAt)} " +
                   $"missing={v.IsMissing} {When(v.MissingDetectedAt)} {v.MissingReason} " +
                   (watched == null ? "no history" : $"watched={watched.IsWatched} {watched.PercentComplete} {watched.LastPositionSeconds} {When(watched.LastWatchedAt)} {When(watched.CreatedAt)} {watched.LastPlaybackSpeed}");
        }).ToList();
    }
}
