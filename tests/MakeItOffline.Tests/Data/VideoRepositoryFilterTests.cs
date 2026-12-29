using System;
using LibraryShow = MakeItOffline.Avalonia.Models.LibraryShow;
using LibraryShowFilter = MakeItOffline.Avalonia.Models.LibraryShowFilter;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using LibraryFilter = MakeItOffline.Avalonia.Models.LibraryFilter;
using WatchStateFilter = MakeItOffline.Avalonia.Models.WatchStateFilter;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.Data;

/// <summary>
/// The Library's filters: each alone, and combined, with counts that match the rows.
/// </summary>
public sealed class VideoRepositoryFilterTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly VideoRepository _repository;

    private int _channelId;
    private int _playlistId;
    private int _musicFolderId;
    private int _rockFolderId;
    private int _tagId;
    private int _collectionId;

    public VideoRepositoryFilterTests()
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
    /// alpha (channel, failed, in Music), beta (channel, complete, favourite, in Rock under Music, watched),
    /// gamma (no channel, complete, half watched, tagged, in a collection), delta (channel, queued, in the playlist second),
    /// epsilon (channel, complete, in the playlist first, watched then marked unwatched).
    /// </summary>
    private void Seed()
    {
        using var context = _factory.CreateDbContext();
        var channel = new Channel { Url = "https://example.com/c", Name = "Channel", CreatedAt = DateTime.UtcNow };
        var playlist = new Playlist { Url = "https://example.com/p", Name = "Playlist", CreatedAt = DateTime.UtcNow };
        var music = new Folder { Name = "Music" };
        context.AddRange(channel, playlist, music);
        context.SaveChanges();
        var rock = new Folder { Name = "Rock", ParentFolderId = music.Id };
        var tag = new Tag { Name = "keep" };
        var collection = new Collection { Name = "Best" };
        context.AddRange(rock, tag, collection);
        context.SaveChanges();

        Video Add(string title, DownloadStatus status, int? channelId, int? folderId = null, bool favorite = false, int minutes = 0)
        {
            var video = new Video
            {
                Url = $"https://example.com/{title}",
                Title = title,
                Description = $"About {title}",
                Uploader = "Uploader",
                Status = status,
                ChannelId = channelId,
                FolderId = folderId,
                IsFavorite = favorite,
                FilePath = status == DownloadStatus.Complete ? $"/videos/{title}.mp4" : null,
                CreatedAt = DateTime.UtcNow.AddMinutes(-minutes)
            };
            context.Videos.Add(video);
            context.SaveChanges();
            return video;
        }

        Add("alpha", DownloadStatus.Failed, channel.Id, music.Id, minutes: 1);
        var beta = Add("beta", DownloadStatus.Complete, channel.Id, rock.Id, favorite: true, minutes: 2);
        var gamma = Add("gamma", DownloadStatus.Complete, null, minutes: 3);
        var delta = Add("delta", DownloadStatus.Queued, channel.Id, minutes: 4);
        var epsilon = Add("epsilon", DownloadStatus.Complete, channel.Id, minutes: 5);

        context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = delta, Position = 2 });
        context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = epsilon, Position = 1 });
        context.SaveChanges();
        context.Database.ExecuteSql($"INSERT INTO CollectionVideo (CollectionId, VideoId) VALUES ({collection.Id}, {gamma.Id})");
        context.Database.ExecuteSql($"INSERT INTO VideoTag (VideoId, TagId) VALUES ({gamma.Id}, {tag.Id})");

        context.WatchHistories.AddRange(
            new WatchHistory { VideoId = beta.Id, IsWatched = true, PercentComplete = 100, LastWatchedAt = DateTime.UtcNow.AddHours(-3), CreatedAt = DateTime.UtcNow },
            new WatchHistory { VideoId = gamma.Id, IsWatched = false, PercentComplete = 50, LastPositionSeconds = 30, LastWatchedAt = DateTime.UtcNow.AddHours(-2), CreatedAt = DateTime.UtcNow },
            new WatchHistory { VideoId = epsilon.Id, IsWatched = false, PercentComplete = 20, LastPositionSeconds = 10, LastWatchedAt = DateTime.UtcNow.AddHours(-1), CreatedAt = DateTime.UtcNow });
        context.SaveChanges();

        _channelId = channel.Id;
        _playlistId = playlist.Id;
        _musicFolderId = music.Id;
        _rockFolderId = rock.Id;
        _tagId = tag.Id;
        _collectionId = collection.Id;
    }

    private async Task<string[]> TitlesAsync(LibraryFilter filter, VideoSortBy sort = VideoSortBy.Title, bool descending = false)
    {
        var page = await _repository.GetPageAsync(filter, sort, descending, 0, 100);
        var count = await _repository.CountAsync(filter);
        count.Should().Be(page.Count, "the count must match the rows of {0}", filter);
        return page.Select(v => v.Title).ToArray();
    }

    [Fact]
    public async Task IsDownloaded_PutsEveryVideoInOneGroup_AndCombinesWithAView()
    {
        await using (var context = _factory.CreateDbContext())
        {
            // Marked as downloaded without a file; and one whose file was deleted
            await context.Videos.Where(v => v.Title == "gamma").ExecuteUpdateAsync(s => s.SetProperty(v => v.FilePath, (string?)null));
            await context.Videos.Where(v => v.Title == "epsilon")
                .ExecuteUpdateAsync(s => s.SetProperty(v => v.FilePath, (string?)null).SetProperty(v => v.FileRemovedAt, DateTime.UtcNow));
        }

        (await TitlesAsync(new LibraryFilter { IsDownloaded = true })).Should().Equal("beta", "gamma");
        (await TitlesAsync(new LibraryFilter { IsDownloaded = false })).Should().Equal("alpha", "delta", "epsilon");
        (await TitlesAsync(new LibraryFilter { IsDownloaded = true, FavoritesOnly = true })).Should().Equal("beta");
        (await TitlesAsync(new LibraryFilter { IsDownloaded = false, FavoritesOnly = true })).Should().BeEmpty();
        (await TitlesAsync(new LibraryFilter { IsDownloaded = false, ChannelId = _channelId })).Should().Equal("alpha", "delta", "epsilon");
    }

    [Fact]
    public async Task ScopedViewCounts_MatchEveryViewWithinTheSourceAndSearch()
    {
        foreach (var scope in new[]
        {
            new LibraryFilter { ChannelId = _channelId },
            new LibraryFilter { PlaylistId = _playlistId },
            new LibraryFilter { LibraryFolderId = _musicFolderId },
            new LibraryFilter { CollectionId = _collectionId },
            new LibraryFilter { ChannelId = _channelId, SearchText = "beta" },
            new LibraryFilter { ChannelId = _channelId, SearchText = "no match" }
        })
        {
            var counts = await _repository.GetSystemViewCountsAsync(scope);
            foreach (var show in Enum.GetValues<LibraryShow>())
            {
                if (counts.For(show) is { } count)
                    count.Should().Be(await _repository.CountAsync(LibraryShowFilter.Apply(scope, show, DateTime.UtcNow)),
                        "{0} should match the filtered list for {1}", show, scope);
            }
        }
    }

    [Fact]
    public async Task NoFilter_ShouldShowEverything()
    {
        (await TitlesAsync(new LibraryFilter())).Should().Equal("alpha", "beta", "delta", "epsilon", "gamma");
    }

    [Fact]
    public async Task EachFilterAlone_ShouldShowOnlyItsVideos()
    {
        (await TitlesAsync(new LibraryFilter { ChannelId = _channelId })).Should().Equal("alpha", "beta", "delta", "epsilon");
        (await TitlesAsync(new LibraryFilter { Status = DownloadStatus.Complete })).Should().Equal("beta", "epsilon", "gamma");
        (await TitlesAsync(new LibraryFilter { FavoritesOnly = true })).Should().Equal("beta");
        (await TitlesAsync(new LibraryFilter { Downloaded = true })).Should().Equal("beta", "epsilon", "gamma");
        (await TitlesAsync(new LibraryFilter { Downloaded = false })).Should().Equal("alpha", "delta");
        (await TitlesAsync(new LibraryFilter { SearchText = "ALP" })).Should().Equal("alpha");
        (await TitlesAsync(new LibraryFilter { TagId = _tagId })).Should().Equal("gamma");
        (await TitlesAsync(new LibraryFilter { CollectionId = _collectionId })).Should().Equal("gamma");
    }

    [Fact]
    public async Task ChannelStatusAndSearch_ShouldCombine()
    {
        var filter = new LibraryFilter { ChannelId = _channelId, Status = DownloadStatus.Complete, SearchText = "about" };
        (await TitlesAsync(filter)).Should().Equal("beta", "epsilon");

        (await TitlesAsync(filter with { SearchText = "eps" })).Should().Equal("epsilon");
    }

    [Fact]
    public async Task Playlist_ShouldHaveItsOwnOrderAndTheOtherSorts()
    {
        (await TitlesAsync(new LibraryFilter { PlaylistId = _playlistId }, VideoSortBy.PlaylistOrder)).Should().Equal("epsilon", "delta");
        (await TitlesAsync(new LibraryFilter { PlaylistId = _playlistId }, VideoSortBy.Title)).Should().Equal("delta", "epsilon");
        (await TitlesAsync(new LibraryFilter { PlaylistId = _playlistId, Status = DownloadStatus.Queued })).Should().Equal("delta");
    }

    [Fact]
    public async Task LibraryFolder_ShouldIncludeItsSubfoldersUnlessAskedNotTo()
    {
        (await TitlesAsync(new LibraryFilter { LibraryFolderId = _musicFolderId })).Should().Equal("alpha", "beta");
        (await TitlesAsync(new LibraryFilter { LibraryFolderId = _musicFolderId, IncludeSubfolders = false })).Should().Equal("alpha");
        (await TitlesAsync(new LibraryFilter { LibraryFolderId = _rockFolderId })).Should().Equal("beta");
        (await TitlesAsync(new LibraryFilter { LibraryFolderId = _musicFolderId, FavoritesOnly = true })).Should().Equal("beta");
    }

    [Fact]
    public async Task WatchStates_ShouldFilter()
    {
        (await TitlesAsync(new LibraryFilter { WatchState = WatchStateFilter.Watched })).Should().Equal("beta");

        // Videos never played have no history row, and are unwatched
        (await TitlesAsync(new LibraryFilter { WatchState = WatchStateFilter.Unwatched })).Should().Equal("alpha", "delta", "epsilon", "gamma");

        (await TitlesAsync(new LibraryFilter { WatchState = WatchStateFilter.Unwatched, ChannelId = _channelId })).Should().Equal("alpha", "delta", "epsilon");
    }

    [Fact]
    public async Task ContinueWatching_ShouldPutTheNewestStartedVideoFirst()
    {
        (await TitlesAsync(new LibraryFilter { WatchState = WatchStateFilter.ContinueWatching })).Should().Equal("epsilon", "gamma");
    }

    [Fact]
    public async Task Page_ShouldCarryTheWatchStateOfEachVideo()
    {
        var page = await _repository.GetPageAsync(new LibraryFilter(), VideoSortBy.Title, false, 0, 100);

        var beta = page.Single(v => v.Title == "beta");
        beta.IsWatched.Should().BeTrue();
        beta.IsPartlyWatched.Should().BeFalse();

        var gamma = page.Single(v => v.Title == "gamma");
        gamma.IsWatched.Should().BeFalse();
        gamma.WatchPercent.Should().Be(50);
        gamma.IsPartlyWatched.Should().BeTrue();

        var alpha = page.Single(v => v.Title == "alpha");
        alpha.IsWatched.Should().BeFalse();
        alpha.IsPartlyWatched.Should().BeFalse();
        alpha.Channel!.Name.Should().Be("Channel");
    }

    [Fact]
    public async Task Paging_ShouldSkipAndTake()
    {
        var filter = new LibraryFilter { ChannelId = _channelId };
        var page = await _repository.GetPageAsync(filter, VideoSortBy.Title, false, 1, 2);
        page.Select(v => v.Title).Should().Equal("beta", "delta");
        (await _repository.CountAsync(filter)).Should().Be(4);
    }

    [Fact]
    public void Filter_ShouldSayWhetherOnlyTheSourceIsSet()
    {
        new LibraryFilter().IsEmpty.Should().BeTrue();
        new LibraryFilter { SearchText = "  " }.IsEmpty.Should().BeTrue();
        new LibraryFilter { LibraryFolderId = 1 }.IsEmpty.Should().BeFalse();
        new LibraryFilter { WatchState = WatchStateFilter.Watched }.IsEmpty.Should().BeFalse();
    }
}
