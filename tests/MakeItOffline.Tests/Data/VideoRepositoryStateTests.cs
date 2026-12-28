using System;
using System.IO;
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
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Data;

/// <summary>
/// New, watch later, bookmarks, recent and unsorted: their filters, their order, and the counts of the system views.
/// </summary>
public sealed class VideoRepositoryStateTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly VideoRepository _repository;
    private readonly DateTime _now = DateTime.UtcNow;
    private int _channelId;

    public VideoRepositoryStateTests()
    {
        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        using (var context = new MakeItOfflineDbContext(options))
        {
            context.Database.EnsureCreated();
        }

        _factory = new TestDbContextFactory(options);
        _repository = new VideoRepository(_factory);
        Seed();
    }

    public void Dispose() => _connection.Dispose();

    /// <summary>
    /// one (channel, new, downloaded today), two (channel, watch later since 2 days, bookmarked, watched),
    /// three (no channel, no folder, watch later since 5 days, downloaded 30 days ago, favourite),
    /// four (no channel, in a folder, new, half watched, downloaded 3 days ago), five (channel, nothing).
    /// </summary>
    private void Seed()
    {
        using var context = _factory.CreateDbContext();
        var channel = new Channel { Url = "https://example.com/c", Name = "Channel", CreatedAt = _now };
        var folder = new Folder { Name = "Kept" };
        context.AddRange(channel, folder);
        context.SaveChanges();
        _channelId = channel.Id;

        Video Add(string title, int? channelId = null, int? folderId = null) => new()
        {
            Url = $"https://example.com/{title}",
            Title = title,
            ChannelId = channelId,
            FolderId = folderId,
            Status = DownloadStatus.Complete,
            CreatedAt = _now
        };

        var one = Add("one", channel.Id);
        one.IsNew = true;
        one.NewSince = _now.AddHours(-1);
        one.DownloadedAt = _now.AddHours(-1);

        var two = Add("two", channel.Id);
        two.IsWatchLater = true;
        two.WatchLaterSince = _now.AddDays(-2);
        two.IsBookmarked = true;
        two.BookmarkedAt = _now.AddDays(-1);

        var three = Add("three");
        three.IsWatchLater = true;
        three.WatchLaterSince = _now.AddDays(-5);
        three.DownloadedAt = _now.AddDays(-30);
        three.IsFavorite = true;

        var four = Add("four", folderId: folder.Id);
        four.IsNew = true;
        four.NewSince = _now.AddHours(-2);
        four.DownloadedAt = _now.AddDays(-3);

        var five = Add("five", channel.Id);

        context.Videos.AddRange(one, two, three, four, five);
        context.SaveChanges();

        context.WatchHistories.AddRange(
            new WatchHistory { VideoId = two.Id, IsWatched = true, PercentComplete = 100, LastWatchedAt = _now, CreatedAt = _now },
            new WatchHistory { VideoId = four.Id, IsWatched = false, PercentComplete = 40, LastWatchedAt = _now, CreatedAt = _now });
        context.SaveChanges();
    }

    private async Task<string[]> TitlesAsync(LibraryFilter filter)
    {
        var page = await _repository.GetPageAsync(filter, VideoSortBy.Title, false, 0, 100);
        (await _repository.CountAsync(filter)).Should().Be(page.Count);
        return page.Select(v => v.Title).ToArray();
    }

    private static LibraryFilter Show(LibraryShow show, LibraryFilter? filter = null) =>
        LibraryShowFilter.Apply(filter ?? new LibraryFilter(), show, DateTime.UtcNow);

    [Fact]
    public async Task New_ShouldShowOnlyNewVideos()
    {
        (await TitlesAsync(Show(LibraryShow.New))).Should().Equal("four", "one");
        (await TitlesAsync(Show(LibraryShow.New, new LibraryFilter { ChannelId = _channelId }))).Should().Equal("one");
    }

    [Fact]
    public async Task WatchLater_ShouldPutTheOldestAddedFirst()
    {
        (await TitlesAsync(Show(LibraryShow.WatchLater))).Should().Equal("three", "two");
    }

    [Fact]
    public async Task Bookmarks_ShouldShowOnlyBookmarkedVideos()
    {
        (await TitlesAsync(Show(LibraryShow.Bookmarks))).Should().Equal("two");
    }

    [Fact]
    public async Task Recent_ShouldShowWhatWasDownloadedInTheLastWeek()
    {
        (await TitlesAsync(Show(LibraryShow.Recent))).Should().Equal("four", "one");
    }

    [Fact]
    public async Task Recent_ShouldAlsoShowWhatACheckFound_AndCountIt()
    {
        await using (var context = _factory.CreateDbContext())
        {
            (await context.Videos.SingleAsync(v => v.Title == "five")).FoundAt = _now.AddDays(-1);
            (await context.Videos.SingleAsync(v => v.Title == "three")).FoundAt = _now.AddDays(-30);
            await context.SaveChangesAsync();
        }

        (await TitlesAsync(Show(LibraryShow.Recent))).Should().Equal("five", "four", "one");
        (await _repository.GetSystemViewCountsAsync()).Recent.Should().Be(3);
        (await _repository.GetSystemViewCountsAsync(new LibraryFilter { ChannelId = _channelId })).Recent
            .Should().Be((await TitlesAsync(Show(LibraryShow.Recent, new LibraryFilter { ChannelId = _channelId }))).Length);
    }

    [Fact]
    public async Task Unsorted_ShouldShowVideosWithNoChannelAndNoLibraryFolder()
    {
        (await TitlesAsync(Show(LibraryShow.Unsorted))).Should().Equal("three");
    }

    [Fact]
    public async Task Unsorted_ShouldLeaveOutVideosOfAPlaylist()
    {
        await using (var context = _factory.CreateDbContext())
        {
            var video = await context.Videos.SingleAsync(v => v.Title == "three");
            var playlist = new Playlist { Url = "https://example.com/list", Name = "List", CreatedAt = _now };
            context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = video, AddedAt = _now });
            await context.SaveChangesAsync();
        }

        (await TitlesAsync(Show(LibraryShow.Unsorted))).Should().BeEmpty();
        (await _repository.GetSystemViewCountsAsync()).Unsorted.Should().Be(0);
        (await _repository.GetSystemViewCountsAsync(new LibraryFilter { SearchText = "three" })).Unsorted.Should().Be(0);
    }

    [Fact]
    public void Apply_ShouldClearTheOtherShowPartsAndKeepTheSource()
    {
        var filter = new LibraryFilter { ChannelId = 3, SearchText = "x", FavoritesOnly = true, Status = DownloadStatus.Failed };

        var shown = LibraryShowFilter.Apply(filter, LibraryShow.WatchLater, DateTime.UtcNow);

        shown.Should().Be(new LibraryFilter { ChannelId = 3, SearchText = "x", WatchLaterOnly = true });
        LibraryShowFilter.Apply(shown, LibraryShow.All, DateTime.UtcNow).IsEmpty.Should().BeFalse("the channel and search stay");
        LibraryShowFilter.Apply(new LibraryFilter(), LibraryShow.All, DateTime.UtcNow).IsEmpty.Should().BeTrue();
    }

    [Fact]
    public async Task SystemViewCounts_ShouldMatchEachFilter()
    {
        var counts = await _repository.GetSystemViewCountsAsync();

        foreach (var show in Enum.GetValues<LibraryShow>())
        {
            if (counts.For(show) is not { } count)
                continue;

            count.Should().Be(await _repository.CountAsync(Show(show)), "the count of {0} must match its list", show);
        }

        counts.Should().Be(new SystemViewCounts(All: 5, New: 2, ContinueWatching: 1, WatchLater: 2, Bookmarks: 1,
            Favorites: 1, Unwatched: 4, Recent: 2, Unsorted: 1));
    }

    [Fact]
    public async Task SystemViewCounts_OfAnEmptyLibrary_ShouldBeZero()
    {
        await using (var context = _factory.CreateDbContext())
        {
            context.WatchHistories.RemoveRange(context.WatchHistories);
            context.Videos.RemoveRange(context.Videos);
            await context.SaveChangesAsync();
        }

        (await _repository.GetSystemViewCountsAsync()).Should().Be(SystemViewCounts.Empty);
    }

    [Fact]
    public async Task NewCountsByChannel_ShouldCountOnlyNewVideosOfEachChannel()
    {
        var counts = await _repository.GetNewCountsByChannelAsync();

        counts.Should().BeEquivalentTo(new System.Collections.Generic.Dictionary<int, int> { [_channelId] = 1 });
    }

    [Fact]
    public async Task Page_ShouldCarryTheMarks()
    {
        var page = await _repository.GetPageAsync(new LibraryFilter(), VideoSortBy.Title, false, 0, 100);

        page.Single(v => v.Title == "two").IsWatchLater.Should().BeTrue();
        page.Single(v => v.Title == "two").IsBookmarked.Should().BeTrue();
        page.Single(v => v.Title == "one").IsNew.Should().BeTrue();
    }
}

/// <summary>
/// An existing database gets the new columns and indexes on start, and keeps its data.
/// </summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class VideoStateUpgradeTests : IDisposable
{
    private static readonly string[] NewColumns = ["IsNew", "NewSince", "IsWatchLater", "WatchLaterSince", "IsBookmarked", "BookmarkedAt"];
    private static readonly string[] NewIndexes = ["IX_Videos_IsNew_NewSince", "IX_Videos_IsWatchLater_WatchLaterSince", "IX_Videos_IsBookmarked_BookmarkedAt", "IX_Videos_NewByChannel", "IX_Videos_SystemViews"];

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"states-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    private MakeItOfflineDbContext Open() => new(new DbContextOptionsBuilder<MakeItOfflineDbContext>()
        .UseSqlite($"Data Source={_path}")
        .Options);

    [Fact]
    public async Task ExistingDatabase_ShouldGetTheColumnsWithNothingMarked()
    {
        await new DatabaseService(_path).InitializeAsync();
        await using (var context = Open())
        {
            context.Videos.Add(new Video { Url = "https://example.com/old", Title = "Old", Status = DownloadStatus.Complete, CreatedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();

            // As an install from before these columns has it
            foreach (var index in NewIndexes)
            {
                // A name cannot be a query parameter; these names are the test's own constants
                var dropIndex = "DROP INDEX IF EXISTS \"" + index + "\"";
                await context.Database.ExecuteSqlRawAsync(dropIndex);
            }

            foreach (var column in NewColumns)
            {
                var dropColumn = "ALTER TABLE Videos DROP COLUMN \"" + column + "\"";
                await context.Database.ExecuteSqlRawAsync(dropColumn);
            }
        }

        await new DatabaseService(_path).InitializeAsync();
        await new DatabaseService(_path).InitializeAsync();

        await using var other = Open();
        var video = await other.Videos.SingleAsync();
        video.Title.Should().Be("Old");
        video.IsNew.Should().BeFalse("existing videos must not flood the New view");
        video.IsWatchLater.Should().BeFalse();
        video.IsBookmarked.Should().BeFalse();
        var indexes = await other.Database
            .SqlQueryRaw<string>("SELECT name AS Value FROM sqlite_master WHERE type = 'index' AND name IS NOT NULL")
            .ToArrayAsync();
        indexes.Should().Contain(NewIndexes);
    }
}
