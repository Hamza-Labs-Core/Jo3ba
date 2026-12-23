using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;
using LibraryFilter = MakeItOffline.Avalonia.Models.LibraryFilter;

namespace MakeItOffline.Tests.Data;

/// <summary>
/// Sort by database order, like Tartube's catalogue (its <c>dbid</c> sort): the order the videos were added in, and
/// the reverse. Nothing else counts, not even a playlist's own order.
/// </summary>
public sealed class DatabaseOrderSortTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly VideoRepository _repository;
    private int _channelId;
    private int _playlistId;

    public DatabaseOrderSortTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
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
    /// zebra (uploaded 2021), alpha (2020) and middle (2022), added in that order and downloaded in another (alpha,
    /// zebra, middle), so that no other sort gives the database order. The playlist holds middle, zebra and alpha, in that order.
    /// </summary>
    private void Seed()
    {
        using var context = _factory.CreateDbContext();
        var channel = new Channel { Url = "https://example.com/c", Name = "Channel", CreatedAt = DateTime.UtcNow };
        context.Channels.Add(channel);
        context.SaveChanges();
        _channelId = channel.Id;

        Video Add(string name, int year, int downloaded) => new()
        {
            Url = $"https://example.com/{name}",
            Title = $"{name} talk",
            UploadDate = new DateTime(year, 5, 1),
            ChannelId = channel.Id,
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            DownloadedAt = new DateTime(2024, 1, downloaded)
        };

        foreach (var video in new[] { Add("zebra", 2021, 2), Add("alpha", 2020, 1), Add("middle", 2022, 3) })
        {
            context.Videos.Add(video);
            context.SaveChanges();
        }

        var playlist = new Playlist { Url = "https://example.com/p", Name = "Playlist", ChannelId = channel.Id, CreatedAt = DateTime.UtcNow };
        context.Playlists.Add(playlist);
        context.SaveChanges();
        _playlistId = playlist.Id;
        var position = 0;
        foreach (var name in new[] { "middle", "zebra", "alpha" })
        {
            var video = context.Videos.Single(v => v.Title == $"{name} talk");
            context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = video, PlaylistId = playlist.Id, VideoId = video.Id, Position = position++ });
        }

        context.SaveChanges();
    }

    private async Task<string[]> TitlesAsync(LibraryFilter filter, VideoSortBy sort, bool descending)
    {
        var page = await _repository.GetPageAsync(filter, sort, descending, 0, 100);
        return page.Select(v => v.Title).ToArray();
    }

    [Fact]
    public async Task DatabaseOrder_ShouldBeTheOrderTheVideosWereAddedIn()
    {
        (await TitlesAsync(new LibraryFilter(), VideoSortBy.DatabaseOrder, descending: false)).Should().Equal(
            "zebra talk", "alpha talk", "middle talk");
        (await TitlesAsync(new LibraryFilter(), VideoSortBy.DatabaseOrder, descending: true)).Should().Equal(
            "middle talk", "alpha talk", "zebra talk");
    }

    [Fact]
    public async Task DatabaseOrder_ShouldDifferFromTheOtherSorts()
    {
        (await TitlesAsync(new LibraryFilter(), VideoSortBy.Title, descending: false)).Should().Equal(
            "alpha talk", "middle talk", "zebra talk");
        (await TitlesAsync(new LibraryFilter(), VideoSortBy.UploadDate, descending: true)).Should().Equal(
            "middle talk", "zebra talk", "alpha talk");
    }

    [Fact]
    public async Task ChannelView_ShouldSortByDatabaseOrder()
    {
        (await TitlesAsync(new LibraryFilter { ChannelId = _channelId }, VideoSortBy.DatabaseOrder, descending: false)).Should().Equal(
            "zebra talk", "alpha talk", "middle talk");
        (await TitlesAsync(new LibraryFilter { ChannelId = _channelId }, VideoSortBy.DatabaseOrder, descending: true)).Should().Equal(
            "middle talk", "alpha talk", "zebra talk");
    }

    [Fact]
    public async Task PlaylistView_ShouldSortByDatabaseOrder_InsteadOfItsOwnOrder()
    {
        var playlist = new LibraryFilter { PlaylistId = _playlistId };

        (await TitlesAsync(playlist, VideoSortBy.DatabaseOrder, descending: false)).Should().Equal("zebra talk", "alpha talk", "middle talk");
        (await TitlesAsync(playlist, VideoSortBy.DatabaseOrder, descending: true)).Should().Equal("middle talk", "alpha talk", "zebra talk");

        // Any other sort keeps the playlist's own order
        (await TitlesAsync(playlist, VideoSortBy.Title, descending: false)).Should().Equal("middle talk", "zebra talk", "alpha talk");
    }

    [Fact]
    public async Task Search_ShouldSortByDatabaseOrder_NotByRelevance()
    {
        var search = new LibraryFilter { SearchText = "talk" };

        (await TitlesAsync(search, VideoSortBy.DatabaseOrder, descending: true)).Should().Equal("middle talk", "alpha talk", "zebra talk");
    }

    [Fact]
    public async Task PagedQueries_ShouldSortByDatabaseOrder()
    {
        (await _repository.GetPagedAsync(1, 2, VideoSortBy.DatabaseOrder, descending: false)).Select(v => v.Title).Should().Equal("alpha talk", "middle talk");
        (await _repository.SearchPagedAsync("talk", 0, 10, VideoSortBy.DatabaseOrder, descending: true)).Select(v => v.Title).Should().Equal(
            "middle talk", "alpha talk", "zebra talk");
    }

    [Fact]
    public void DatabaseOrder_ShouldComeLast_SoThatTheOtherSortsKeepTheirNumbers()
    {
        // The numbers are what a saved sort or another window means by a sort
        Enum.GetNames<VideoSortBy>().Should().Equal(
            "DateDownloaded", "DateCreated", "Title", "FileSize", "Duration", "Uploader", "HasThumbnail", "Relevance", "UploadDate", "DatabaseOrder");
    }
}
