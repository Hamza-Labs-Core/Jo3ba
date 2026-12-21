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

namespace MakeItOffline.Tests.Services;

public sealed class VideoStateServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly VideoStateService _service;

    public VideoStateServiceTests()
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

    private async Task<int> AddVideoAsync(string title)
    {
        await using var context = _factory.CreateDbContext();
        var video = new Video { Url = $"https://example.com/{title}", Title = title, CreatedAt = DateTime.UtcNow };
        context.Videos.Add(video);
        await context.SaveChangesAsync();
        return video.Id;
    }

    private async Task<WatchHistory?> HistoryAsync(int videoId)
    {
        await using var context = _factory.CreateDbContext();
        return await context.WatchHistories.AsNoTracking().SingleOrDefaultAsync(w => w.VideoId == videoId);
    }

    [Fact]
    public async Task ExternalPlayback_ShouldClearNewAndWatchLaterWithoutInventingAResumePosition()
    {
        var id = await AddVideoAsync("External");
        await using (var context = _factory.CreateDbContext())
        {
            var video = await context.Videos.SingleAsync();
            video.IsNew = true;
            video.IsWatchLater = true;
            video.FilePath = "movie.mp4";
            context.WatchHistories.Add(new WatchHistory
            {
                VideoId = id,
                LastPositionSeconds = 73,
                PercentComplete = 21,
                LastWatchedAt = DateTime.UtcNow
            });
            await context.SaveChangesAsync();
            var launcher = new VideoLauncher(new MakeItOffline.Avalonia.Models.AppSettings { DownloadFolder = System.IO.Path.GetTempPath() },
                _service, fileExists: _ => true, start: _ => { });
            (await launcher.OpenWithDefaultAppAsync(video)).Should().BeNull();
        }

        await using var read = _factory.CreateDbContext();
        var saved = await read.Videos.SingleAsync();
        saved.IsNew.Should().BeFalse();
        saved.IsWatchLater.Should().BeFalse();
        var history = await read.WatchHistories.SingleAsync();
        history.IsWatched.Should().BeTrue();
        history.LastPositionSeconds.Should().Be(73);
    }

    [Fact]
    public async Task MarkWatched_ShouldCreateTheHistoryWhenMissing()
    {
        var id = await AddVideoAsync("never played");

        var changed = await _service.SetWatchedAsync([id], true);

        changed.Should().Be(1);
        var history = await HistoryAsync(id);
        history!.IsWatched.Should().BeTrue();
        history.PercentComplete.Should().Be(100);
    }

    [Fact]
    public async Task MarkUnwatched_ShouldKeepThePosition()
    {
        var id = await AddVideoAsync("half seen");
        await using (var context = _factory.CreateDbContext())
        {
            context.WatchHistories.Add(new WatchHistory
            {
                VideoId = id,
                IsWatched = true,
                PercentComplete = 100,
                LastPositionSeconds = 42,
                LastWatchedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            });
            await context.SaveChangesAsync();
        }

        await _service.SetWatchedAsync([id], false);

        var history = await HistoryAsync(id);
        history!.IsWatched.Should().BeFalse();
        history.LastPositionSeconds.Should().Be(42);
    }

    [Fact]
    public async Task MarkUnwatched_ShouldNotCreateAHistory()
    {
        var id = await AddVideoAsync("never played");

        (await _service.SetWatchedAsync([id], false)).Should().Be(0);

        (await HistoryAsync(id)).Should().BeNull();
    }

    [Fact]
    public async Task ManyVideos_ShouldBeMarkedTogetherAndUnknownOnesSkipped()
    {
        var first = await AddVideoAsync("first");
        var second = await AddVideoAsync("second");

        var changed = await _service.SetWatchedAsync([first, second, 9999], true);

        changed.Should().Be(2);
        await using var context = _factory.CreateDbContext();
        context.WatchHistories.Count(w => w.IsWatched).Should().Be(2);
    }

    [Fact]
    public async Task MarkingTwice_ShouldKeepOneHistoryRow()
    {
        var id = await AddVideoAsync("twice");

        await _service.SetWatchedAsync([id], true);
        (await _service.SetWatchedAsync([id], true)).Should().Be(0, "it was watched already");

        await using var context = _factory.CreateDbContext();
        context.WatchHistories.Count(w => w.VideoId == id).Should().Be(1);
    }
}
