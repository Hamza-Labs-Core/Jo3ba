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
/// Sort by upload date, like Tartube's catalogue: newest or oldest first, videos without a date last either way.
/// </summary>
public sealed class UploadDateSortTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly VideoRepository _repository;
    private int _channelId;
    private int _playlistId;

    public UploadDateSortTests()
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
    /// old (2020), undated-a, middle (2022), new (2024), undated-b, same-day-a and same-day-b (2022, added in that
    /// order). All in one channel; the playlist holds new, undated-a and old, in that order.
    /// </summary>
    private void Seed()
    {
        using var context = _factory.CreateDbContext();
        var channel = new Channel { Url = "https://example.com/c", Name = "Channel", CreatedAt = DateTime.UtcNow };
        context.Channels.Add(channel);
        context.SaveChanges();
        _channelId = channel.Id;

        Video Add(string title, DateTime? uploaded) => new()
        {
            Url = $"https://example.com/{title}",
            Title = title,
            UploadDate = uploaded,
            ChannelId = channel.Id,
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            DownloadedAt = DateTime.UtcNow
        };

        var videos = new[]
        {
            Add("old", new DateTime(2020, 5, 1)),
            Add("undated-a", null),
            Add("middle", new DateTime(2022, 1, 1)),
            Add("new", new DateTime(2024, 3, 9)),
            Add("undated-b", null),
            Add("same-day-a", new DateTime(2022, 7, 7)),
            Add("same-day-b", new DateTime(2022, 7, 7))
        };
        foreach (var video in videos)
        {
            context.Videos.Add(video);
            context.SaveChanges();
        }

        var playlist = new Playlist { Url = "https://example.com/p", Name = "Playlist", ChannelId = channel.Id, CreatedAt = DateTime.UtcNow };
        context.Playlists.Add(playlist);
        context.SaveChanges();
        _playlistId = playlist.Id;
        var position = 0;
        foreach (var title in new[] { "new", "undated-a", "old" })
        {
            var video = context.Videos.Single(v => v.Title == title);
            context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = video, PlaylistId = playlist.Id, VideoId = video.Id, Position = position++ });
        }

        context.SaveChanges();
    }

    private async Task<string[]> TitlesAsync(LibraryFilter filter, bool descending)
    {
        var page = await _repository.GetPageAsync(filter, VideoSortBy.UploadDate, descending, 0, 100);
        return page.Select(v => v.Title).ToArray();
    }

    [Fact]
    public async Task NewestFirst_ShouldPutVideosWithoutADateLast()
    {
        (await TitlesAsync(new LibraryFilter(), descending: true)).Should().Equal(
            "new", "same-day-b", "same-day-a", "middle", "old", "undated-b", "undated-a");
    }

    [Fact]
    public async Task OldestFirst_ShouldAlsoPutVideosWithoutADateLast()
    {
        (await TitlesAsync(new LibraryFilter(), descending: false)).Should().Equal(
            "old", "middle", "same-day-a", "same-day-b", "new", "undated-a", "undated-b");
    }

    [Fact]
    public async Task ChannelView_ShouldSortByUploadDate()
    {
        (await TitlesAsync(new LibraryFilter { ChannelId = _channelId }, descending: false)).Should().Equal(
            "old", "middle", "same-day-a", "same-day-b", "new", "undated-a", "undated-b");
    }

    [Fact]
    public async Task PlaylistView_ShouldSortByUploadDate_InsteadOfItsOwnOrder()
    {
        (await TitlesAsync(new LibraryFilter { PlaylistId = _playlistId }, descending: false)).Should().Equal("old", "new", "undated-a");
        (await TitlesAsync(new LibraryFilter { PlaylistId = _playlistId }, descending: true)).Should().Equal("new", "old", "undated-a");

    }

    [Fact]
    public async Task PlaylistView_ShouldHaveItsOwnOrder_ItsReverse_AndEveryOtherSort()
    {
        async Task<IEnumerable<string>> Titles(VideoSortBy sort, bool descending) =>
            (await _repository.GetPageAsync(new LibraryFilter { PlaylistId = _playlistId }, sort, descending, 0, 100)).Select(v => v.Title);

        (await Titles(VideoSortBy.PlaylistOrder, false)).Should().Equal("new", "undated-a", "old");
        (await Titles(VideoSortBy.PlaylistOrder, true)).Should().Equal("old", "undated-a", "new");
        (await Titles(VideoSortBy.Title, false)).Should().Equal("new", "old", "undated-a");
        (await Titles(VideoSortBy.Title, true)).Should().Equal("undated-a", "old", "new");
    }

    [Fact]
    public async Task SetUploadDateIfMissing_ShouldFillOnlyAMissingDate()
    {
        using (var context = _factory.CreateDbContext())
        {
            var undated = context.Videos.Single(v => v.Title == "undated-a").Id;
            var dated = context.Videos.Single(v => v.Title == "old").Id;

            (await _repository.SetUploadDateIfMissingAsync(undated, new DateTime(2019, 2, 3))).Should().BeTrue();
            (await _repository.SetUploadDateIfMissingAsync(dated, new DateTime(2019, 2, 3))).Should().BeFalse();
            (await _repository.SetUploadDateIfMissingAsync(-1, new DateTime(2019, 2, 3))).Should().BeFalse();
        }

        using var check = _factory.CreateDbContext();
        check.Videos.Single(v => v.Title == "undated-a").UploadDate.Should().Be(new DateTime(2019, 2, 3));
        check.Videos.Single(v => v.Title == "old").UploadDate.Should().Be(new DateTime(2020, 5, 1));
    }
}
