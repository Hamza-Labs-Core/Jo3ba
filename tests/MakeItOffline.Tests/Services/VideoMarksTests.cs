using System;
using System.Linq;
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
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// New, watch later and bookmarks through <see cref="VideoStateService"/>, and how watching changes them.
/// </summary>
public sealed class VideoMarksTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly VideoStateService _service;

    public VideoMarksTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
        {
            context.Database.EnsureCreated();
        }

        _factory = new TestDbContextFactory(options);
        _service = new VideoStateService(_factory);
    }

    public void Dispose() => _connection.Dispose();

    private async Task<int> AddVideoAsync(string title, Action<Video>? mark = null, int? channelId = null)
    {
        await using var context = _factory.CreateDbContext();
        var video = new Video { Url = $"https://example.com/{title}", Title = title, CreatedAt = DateTime.UtcNow, ChannelId = channelId };
        mark?.Invoke(video);
        context.Videos.Add(video);
        await context.SaveChangesAsync();
        return video.Id;
    }

    private async Task<Video> VideoAsync(int id)
    {
        await using var context = _factory.CreateDbContext();
        return await context.Videos.AsNoTracking().SingleAsync(v => v.Id == id);
    }

    [Fact]
    public async Task WatchLater_ShouldBeSetWithItsTimeAndRemoved()
    {
        var id = await AddVideoAsync("later");

        (await _service.SetWatchLaterAsync([id], true)).Should().Be(1);
        var video = await VideoAsync(id);
        video.IsWatchLater.Should().BeTrue();
        video.WatchLaterSince.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
        video.Status.Should().Be(DownloadStatus.Queued, "watch later never changes the download status");

        (await _service.SetWatchLaterAsync([id], true)).Should().Be(0, "it was in the list already");
        (await _service.SetWatchLaterAsync([id], false)).Should().Be(1);
        video = await VideoAsync(id);
        video.IsWatchLater.Should().BeFalse();
        video.WatchLaterSince.Should().BeNull();
    }

    [Fact]
    public async Task Bookmark_ShouldBeSetWithItsTimeAndRemoved()
    {
        var id = await AddVideoAsync("kept");

        (await _service.SetBookmarkedAsync([id, 9999], true)).Should().Be(1, "unknown ids are skipped");
        var video = await VideoAsync(id);
        video.IsBookmarked.Should().BeTrue();
        video.BookmarkedAt.Should().NotBeNull();

        (await _service.SetBookmarkedAsync([id], false)).Should().Be(1);
        (await VideoAsync(id)).IsBookmarked.Should().BeFalse();
    }

    [Fact]
    public async Task MarkNotNew_ShouldClearNewOnly()
    {
        var id = await AddVideoAsync("fresh", v => { v.IsNew = true; v.NewSince = DateTime.UtcNow; v.IsBookmarked = true; });

        (await _service.SetNewAsync([id], false)).Should().Be(1);

        var video = await VideoAsync(id);
        video.IsNew.Should().BeFalse();
        video.NewSince.Should().BeNull();
        video.IsBookmarked.Should().BeTrue();
    }

    [Fact]
    public async Task Watching_ShouldClearNewAndWatchLaterButKeepTheBookmark()
    {
        var id = await AddVideoAsync("seen", v =>
        {
            v.IsNew = true;
            v.NewSince = DateTime.UtcNow;
            v.IsWatchLater = true;
            v.WatchLaterSince = DateTime.UtcNow;
            v.IsBookmarked = true;
            v.BookmarkedAt = DateTime.UtcNow;
        });

        await _service.SetWatchedAsync([id], true);

        var video = await VideoAsync(id);
        video.IsNew.Should().BeFalse();
        video.IsWatchLater.Should().BeFalse();
        video.IsBookmarked.Should().BeTrue();
    }

    [Fact]
    public async Task MarkingUnwatched_ShouldNotBringNewBack()
    {
        var id = await AddVideoAsync("back", v => { v.IsNew = true; v.NewSince = DateTime.UtcNow; });
        await _service.SetWatchedAsync([id], true);

        await _service.SetWatchedAsync([id], false);

        (await VideoAsync(id)).IsNew.Should().BeFalse();
    }

    [Fact]
    public async Task MarkAllNotNew_ShouldClearOnlyTheNewVideosOfTheView()
    {
        int channelId;
        await using (var context = _factory.CreateDbContext())
        {
            var channel = new Channel { Url = "https://example.com/c", Name = "C", CreatedAt = DateTime.UtcNow };
            context.Channels.Add(channel);
            await context.SaveChangesAsync();
            channelId = channel.Id;
        }

        var inView = await AddVideoAsync("in view", v => v.IsNew = true, channelId);
        var other = await AddVideoAsync("other", v => v.IsNew = true);

        var cleared = await _service.ClearNewAsync(new LibraryFilter { ChannelId = channelId });

        cleared.Should().Be(1);
        (await VideoAsync(inView)).IsNew.Should().BeFalse();
        (await VideoAsync(other)).IsNew.Should().BeTrue();
    }

    [Fact]
    public async Task Progress_ShouldClearNewOnPlaybackAndWatchLaterAtNinetyPercentWithoutAnEndEvent()
    {
        var id = await AddVideoAsync("played", v =>
        {
            VideoMarks.MarkNew(v, DateTime.UtcNow);
            VideoMarks.SetWatchLater(v, true, DateTime.UtcNow);
            v.IsBookmarked = true;
            v.IsFavorite = true;
        });
        await using var context = _factory.CreateDbContext();
        var history = new WatchHistoryRepository(context);
        await history.UpdatePositionAsync(id, 0, 1000);
        (await VideoAsync(id)).IsNew.Should().BeTrue();
        await history.UpdatePositionAsync(id, 895.6, 1000);
        (await VideoAsync(id)).IsNew.Should().BeFalse();
        (await context.WatchHistories.AsNoTracking().SingleAsync()).IsWatched.Should().BeFalse();
        (await VideoAsync(id)).IsWatchLater.Should().BeTrue();

        await history.UpdatePositionAsync(id, 900, 1000);
        var video = await VideoAsync(id);
        video.IsNew.Should().BeFalse();
        video.NewSince.Should().BeNull();
        video.IsWatchLater.Should().BeFalse();
        video.IsBookmarked.Should().BeTrue();
        video.IsFavorite.Should().BeTrue();
        var saved = await context.WatchHistories.AsNoTracking().SingleAsync();
        saved.IsWatched.Should().BeTrue();
        saved.PercentComplete.Should().Be(90);
        saved.LastPositionSeconds.Should().Be(900);
    }

    [Fact]
    public async Task FirstProgressSaveNearTheEnd_ShouldRemoveOnlyThatVideoFromNewAndItsCounts()
    {
        await using var context = _factory.CreateDbContext();
        var channel = new Channel { Url = "https://example.com/channel", Name = "Channel", CreatedAt = DateTime.UtcNow };
        context.Channels.Add(channel);
        await context.SaveChangesAsync();
        var id = await AddVideoAsync("played", v => v.IsNew = true, channel.Id);
        var other = await AddVideoAsync("other", v => v.IsNew = true);
        await new WatchHistoryRepository(context).UpdatePositionAsync(id, 984, 1000);

        var videos = new VideoRepository(_factory);
        (await videos.GetSystemViewCountsAsync()).New.Should().Be(1);
        (await videos.GetSystemViewCountsAsync(new LibraryFilter { ChannelId = channel.Id })).New.Should().Be(0);
        (await videos.GetNewCountsByChannelAsync()).Should().NotContainKey(channel.Id);
        var page = await videos.GetPageAsync(new LibraryFilter { NewOnly = true }, VideoSortBy.Title, false, 0, 10);
        page.Select(v => v.Id).Should().Equal(other);
    }

    [Fact]
    public async Task Repair_ShouldOnlyClearNewMarksThatPredateARecordedWatch()
    {
        var watchedAt = DateTime.UtcNow;
        var stale = await AddVideoAsync("watched", v => VideoMarks.MarkNew(v, watchedAt.AddDays(-1)));
        var recent = await AddVideoAsync("downloaded again", v => VideoMarks.MarkNew(v, watchedAt.AddDays(1)));
        var partial = await AddVideoAsync("partial", v => VideoMarks.MarkNew(v, watchedAt.AddDays(-1)));
        var untouched = await AddVideoAsync("unplayed", v => v.IsNew = true);
        await using var context = _factory.CreateDbContext();
        foreach (var id in new[] { stale, recent, partial })
            context.WatchHistories.Add(new WatchHistory
            {
                VideoId = id,
                LastWatchedAt = watchedAt,
                IsWatched = id != partial,
                PercentComplete = id == partial ? 70 : 98.4
            });
        await context.SaveChangesAsync();

        (await WatchHistoryRepository.ClearStaleNewMarksAsync(context)).Should().Be(2);
        (await WatchHistoryRepository.ClearStaleNewMarksAsync(context)).Should().Be(0);
        (await VideoAsync(stale)).IsNew.Should().BeFalse();
        (await VideoAsync(stale)).NewSince.Should().BeNull();
        (await VideoAsync(recent)).IsNew.Should().BeTrue();
        (await VideoAsync(partial)).IsNew.Should().BeFalse();
        (await VideoAsync(untouched)).IsNew.Should().BeTrue();
        (await context.WatchHistories.AsNoTracking().SingleAsync(h => h.VideoId == stale)).PercentComplete.Should().Be(98.4);
    }

    [Fact]
    public async Task PlayerMarkingWatched_ShouldClearNewAndWatchLater()
    {
        var id = await AddVideoAsync("played", v => { v.IsNew = true; v.IsWatchLater = true; v.IsBookmarked = true; });
        await using var context = _factory.CreateDbContext();

        await new WatchHistoryRepository(context).SetWatchedAsync(id, true);

        var video = await VideoAsync(id);
        video.IsNew.Should().BeFalse();
        video.IsWatchLater.Should().BeFalse();
        video.IsBookmarked.Should().BeTrue();
    }

    [Fact]
    public void NewDownload_ShouldBeMarkedNew()
    {
        var video = new Video { Url = "https://example.com/d", Title = "d" };
        var now = DateTime.UtcNow;

        VideoMarks.MarkNew(video, now);

        video.IsNew.Should().BeTrue();
        video.NewSince.Should().Be(now);
    }
}
