using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>Videos found by a check sort in the site's order: newest first in a channel, its own order in a playlist.</summary>
public sealed class ListOrderTests : IDisposable
{
    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly TestDbContextFactory _factory;
    private readonly ChannelRepository _channels;
    private readonly PlaylistRepository _playlists;
    private readonly VideoRepository _videos;
    private readonly AppSettings _settings = new() { YtDlpPath = "yt-dlp", FFmpegPath = "ffmpeg", DownloadFolder = "/tmp/downloads" };
    private (string Id, DateTime? Date)[] _list = [];

    public ListOrderTests()
    {
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        _channels = new ChannelRepository(_factory);
        _playlists = new PlaylistRepository(_factory);
        _videos = new VideoRepository(_factory);
    }

    public void Dispose() => _connection.Dispose();

    private static DateTime Day(int year) => new(year, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(0, VideoSortBy.DateDownloaded)]
    [InlineData(1, VideoSortBy.DateDownloaded)]
    [InlineData(2, VideoSortBy.DateDownloaded)]
    [InlineData(2, VideoSortBy.DateCreated)]
    [InlineData(2, VideoSortBy.UploadDate)]
    [InlineData(2, VideoSortBy.Uploader)]
    public async Task ChannelCheck_SortsNewestFirst_AndTurnsAround(int kind, VideoSortBy sort)
    {
        var id = await AddChannelAsync();
        _list = [("c", Day(2024)), ("b", Day(2020)), ("a", Day(2020))];
        await CheckChannelAsync(id, kind);
        (await TitlesAsync(id, sort, true)).Should().Equal("c", "b", "a");

        _list = [("e", Day(2025)), ("d", Day(2024)), .. _list];
        await CheckChannelAsync(id, kind);

        (await TitlesAsync(id, sort, true)).Should().Equal("e", "d", "c", "b", "a");
        (await TitlesAsync(id, sort, false)).Should().Equal("a", "b", "c", "d", "e");
    }

    [Fact]
    public async Task ListWithoutDates_StillSortsInItsOrder()
    {
        var id = await AddChannelAsync();
        _list = [("b", null), ("a", null)];
        await CheckChannelAsync(id, 2);
        _list = [("c", null), .. _list];
        await CheckChannelAsync(id, 2);

        foreach (var sort in new[] { VideoSortBy.DateDownloaded, VideoSortBy.DateCreated, VideoSortBy.UploadDate })
            (await TitlesAsync(id, sort, true)).Should().Equal("c", "b", "a");
    }

    [Fact]
    public async Task LibraryFromAnEarlierVersion_IsPutRightByTheNextCheck()
    {
        var id = await AddChannelAsync();
        var start = DateTime.UtcNow.AddDays(-1);
        foreach (var (title, i) in new[] { "c", "b", "a" }.Select((t, i) => (t, i)))
            await _videos.AddAsync(new Video { Url = Url(title), Title = title, ChannelId = id, Status = DownloadStatus.Queued, CreatedAt = start.AddMilliseconds(20 * i) });
        (await TitlesAsync(id, VideoSortBy.DateDownloaded, true)).Should().Equal("a", "b", "c");

        _list = [("c", Day(2024)), ("b", Day(2022)), ("a", Day(2020))];
        await CheckChannelAsync(id, 0);

        foreach (var sort in new[] { VideoSortBy.DateDownloaded, VideoSortBy.DateCreated, VideoSortBy.UploadDate })
            (await TitlesAsync(id, sort, true)).Should().Equal("c", "b", "a");
    }

    [Fact]
    public async Task DownloadedVideos_SortAmongTheOthersByUploadDate()
    {
        var id = await AddChannelAsync();
        await _videos.AddAsync(new Video
        {
            Url = Url("b"),
            Title = "b",
            ChannelId = id,
            Status = DownloadStatus.Complete,
            UploadDate = Day(2022),
            DownloadedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        });
        _list = [("c", Day(2024)), ("b", Day(2023)), ("a", Day(2023))]; // the list rounds ages
        await CheckChannelAsync(id, 2);

        (await TitlesAsync(id, VideoSortBy.UploadDate, true)).Should().Equal("c", "b", "a");
        (await TitlesAsync(id, VideoSortBy.DateDownloaded, true)).Should().Equal("b", "c", "a");
        var a = (await _videos.GetAllAsync()).Single(v => v.Title == "a");
        a.UploadDate.Should().BeNull("the list's date is not exact");
        a.ListedDate.Should().Be(Day(2022));
    }

    [Fact]
    public async Task UnchangedList_ChangesNothing_AndAStaleCopyKeepsTheOrder()
    {
        var id = await AddChannelAsync();
        _list = [("c", Day(2024)), ("b", Day(2022)), ("a", null)];
        await CheckChannelAsync(id, 2);
        var before = await _videos.GetAllAsync();
        var lists = new[] { before.OrderByDescending(v => v.ListRank).Select((v, i) => new ListedVideo(v.Id, _list[i].Date)).ToList() };

        (await _videos.SaveListOrderAsync(lists)).Should().Be(0);

        var stale = before.Single(v => v.Title == "b");
        stale.ListRank = null;
        stale.ListedDate = null;
        await _videos.UpdateAsync(stale);
        (await _videos.SaveListOrderAsync(lists)).Should().Be(0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Playlist_FollowsTheSitesOrder(int kind)
    {
        var id = (await _playlists.AddAsync(new Playlist { Url = "https://www.youtube.com/playlist?list=x", Name = "P", IsSubscribed = true })).Id;
        _list = [("a", Day(2020)), ("gone", null), ("b", Day(2021))];
        await CheckPlaylistAsync(id, kind);

        _list = [("new", Day(2024)), ("b", Day(2021)), ("a", Day(2020))];
        await CheckPlaylistAsync(id, kind);

        var page = await _videos.GetPageAsync(new LibraryFilter { PlaylistId = id }, VideoSortBy.DateDownloaded, true, 0, 100);
        page.Select(v => v.Title).Should().Equal("new", "b", "a", "gone");
        page = await _videos.GetPageAsync(new LibraryFilter { PlaylistId = id }, VideoSortBy.UploadDate, true, 0, 100);
        page.Select(v => v.Title).Should().Equal("new", "b", "a", "gone");
    }

    [Theory]
    [InlineData(PlaylistOrder.Normal, "1,2|3,4")]
    [InlineData(PlaylistOrder.Reverse, "2,1|4,3")]
    [InlineData(PlaylistOrder.Random, "")]
    public void EachAddress_IsAListOfItsOwn_NewestFirst(PlaylistOrder order, string expected)
    {
        var list = new ChannelListOrder(order, [0, 2]);
        for (var i = 0; i < 4; i++)
            list.Found(i, new Video { Id = i + 1, Url = Url("v"), Title = "v" }, new VideoData());

        string.Join("|", list.NewestFirst().Select(l => string.Join(",", l.Select(v => v.VideoId)))).Should().Be(expected);
    }

    [Fact]
    public void ListThatIsNotByDate_KeepsEachDate()
    {
        ListPlace Place(int id) => new(id, null, null, null, Day(2026));

        var placed = ChannelListOrder.Arrange([Place(1), Place(2)], [Day(2020), Day(2024)], 100);

        placed.Select(p => p.ListedDate).Should().Equal(Day(2020), Day(2024));
    }

    private static string Url(string id) => "https://www.youtube.com/watch?v=" + id;

    private SubscriptionService Service() => new(_channels, _playlists, _videos, _settings, new FakeYtDlpRunner
    {
        FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
        {
            Title = "Source",
            Entries = _list.Select(v => new VideoData { ID = v.Id, Title = v.Id, Uploader = "Same", Timestamp = v.Date }).ToArray()
        }))
    });

    private async Task<int> AddChannelAsync() =>
        (await _channels.AddAsync(new Channel { Url = "https://www.youtube.com/@x/videos", Name = "Source", IsSubscribed = true })).Id;

    private Task CheckChannelAsync(int id, int kind) => kind switch
    {
        0 => Service().CheckChannelForNewVideosAsync(id),
        1 => Service().CheckChannelForNewVideosWithDetailsAsync(id),
        _ => Service().CheckChannelForNewVideosStreamingAsync(id, _ => { })
    };

    private Task CheckPlaylistAsync(int id, int kind) => kind switch
    {
        0 => Service().CheckPlaylistForNewVideosAsync(id),
        1 => Service().CheckPlaylistForNewVideosWithDetailsAsync(id),
        _ => Service().CheckPlaylistForNewVideosStreamingAsync(id, _ => { })
    };

    private async Task<string[]> TitlesAsync(int channelId, VideoSortBy sort, bool descending) =>
        (await _videos.GetPageAsync(new LibraryFilter { ChannelId = channelId }, sort, descending, 0, 100)).Select(v => v.Title).ToArray();
}
