using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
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
using Moq;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// A check reads the whole list. What checks never read before (past item 200) is listed, but automatic downloads
/// leave it alone the first time.
/// </summary>
public sealed class WholeListCheckTests : IDisposable
{
    private const int Count = 230;
    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly TestDbContextFactory _factory;
    private readonly ChannelRepository _channels;
    private readonly PlaylistRepository _playlists;
    private readonly VideoRepository _videos;
    private readonly AppSettings _settings = new() { YtDlpPath = "yt-dlp", FFmpegPath = "ffmpeg", DownloadFolder = "/tmp/downloads" };
    private List<string> _ids = Enumerable.Range(0, Count).Select(Id).ToList();
    private string[] _errors = [];

    public WholeListCheckTests()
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

    public enum Kind { Background, Details, Streaming }

    private static string Id(int n) => $"whole{n:000000}";
    private static string Url(int n) => "https://www.youtube.com/watch?v=" + Id(n);

    [Theory]
    [InlineData(true, Kind.Background)]
    [InlineData(true, Kind.Details)]
    [InlineData(true, Kind.Streaming)]
    [InlineData(false, Kind.Background)]
    [InlineData(false, Kind.Details)]
    [InlineData(false, Kind.Streaming)]
    public async Task FirstWholeCheck_ListsEverything_AndHoldsOnlyWhatWasNeverRead(bool channel, Kind kind)
    {
        var id = await AddAsync(channel, wholeListRead: false);

        var found = await CheckAsync(channel, kind, id);

        found.Should().HaveCount(Count);
        found.Where(v => v.SkipAutomaticDownload).Select(v => v.Url).Should().Equal(Enumerable.Range(200, 30).Select(Url));
        (await HeldAsync()).Should().BeEquivalentTo(Enumerable.Range(200, 30).Select(Url), "it is stored, for the next checks");
        (await WholeListReadAsync(channel, id)).Should().BeTrue();

        // The next check: a video added since is new, wherever it is in the list; the held ones stay held
        _ids = [Id(900), .. _ids, Id(901)];
        found = await CheckAsync(channel, kind, id);

        found.Should().HaveCount(Count + 2);
        found.Where(v => v.SkipAutomaticDownload).Select(v => v.Url).Should().Equal(Enumerable.Range(200, 30).Select(Url));
    }

    [Theory]
    [InlineData(true, Kind.Background, "source")]
    [InlineData(true, Kind.Details, "source")]
    [InlineData(true, Kind.Streaming, "source")]
    [InlineData(false, Kind.Background, "source")]
    [InlineData(false, Kind.Details, "source")]
    [InlineData(false, Kind.Streaming, "source")]
    [InlineData(true, Kind.Streaming, "folder")]
    [InlineData(true, Kind.Streaming, "video")]
    [InlineData(true, Kind.Streaming, "off")]
    public async Task AlwaysSimulate_ShouldLeaveVideosWithDetailsAlone_SoThatNoCheckFetchesThemAgain(bool channel, Kind kind, string switchedOn)
    {
        _ids = [Id(1), Id(2)];
        var id = await AddAsync(channel, wholeListRead: true);
        await using (var context = _factory.CreateDbContext())
        {
            var folder = new Folder { Name = "Checked only", AlwaysSimulate = switchedOn == "folder" };
            context.Folders.Add(folder);
            await context.SaveChangesAsync();
            if (channel)
                await context.Channels.ExecuteUpdateAsync(u => u.SetProperty(c => c.AlwaysSimulate, switchedOn == "source").SetProperty(c => c.LibraryFolderId, folder.Id));
            else
                await context.Playlists.ExecuteUpdateAsync(u => u.SetProperty(p => p.AlwaysSimulate, switchedOn == "source"));
        }

        (await CheckAsync(channel, kind, id)).Should().HaveCount(2).And.OnlyContain(v => !v.SkipAutomaticDownload, "their details are to be fetched");

        // What checking the first of them instead of downloading it leaves
        await using (var context = _factory.CreateDbContext())
            await context.Videos.Where(v => v.Url == Url(1)).ExecuteUpdateAsync(u => u
                .SetProperty(v => v.UploadDate, new DateTime(2026, 5, 1)).SetProperty(v => v.AlwaysSimulate, switchedOn == "video"));

        (await CheckAsync(channel, kind, id)).Where(v => v.SkipAutomaticDownload).Select(v => v.Url)
            .Should().Equal(switchedOn == "off" ? [] : [Url(1)]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NewSource_HoldsNothing(bool channel)
    {
        var id = await AddAsync(channel, wholeListRead: true);

        var found = await CheckAsync(channel, Kind.Streaming, id);

        found.Should().HaveCount(Count).And.OnlyContain(v => !v.SkipAutomaticDownload);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CheckOfARun_StopsAtItsLimit_AndTheNextOneReadsOn(bool channel)
    {
        var id = await AddAsync(channel, wholeListRead: false);
        var service = Service();
        Task<ChannelCheckResult> CheckInRunAsync(LimitedRun run) => channel
            ? service.CheckChannelForNewVideosStreamingAsync(id, _ => { }, run.CountFound, CancellationToken.None)
            : service.CheckPlaylistForNewVideosStreamingAsync(id, _ => { }, run.CountFound, CancellationToken.None);

        var result = await CheckInRunAsync(new LimitedRun(new BatchLimits(MaxVideos: 5), downloads: false));

        result.Success.Should().BeTrue();
        result.StoppedEarly.Should().BeTrue();
        (await _videos.GetAllAsync()).Select(v => v.Url).Should().BeEquivalentTo(Enumerable.Range(0, 5).Select(Url));
        (await WholeListReadAsync(channel, id)).Should().BeFalse("the rest of the list was not read");

        await CheckInRunAsync(new LimitedRun(new BatchLimits(MaxVideos: 3), downloads: false));

        (await _videos.GetAllAsync()).Should().HaveCount(8, "videos already in the library do not count");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancelledWhilePicturesAreSaved_ShouldStillReturnWhatItFound(bool channel)
    {
        var id = await AddAsync(channel, wholeListRead: true);
        using var cancel = new CancellationTokenSource();
        var pictures = new VideoThumbnailSaver(_settings, null, _ =>
        {
            cancel.Cancel();
            return new System.Net.Http.HttpClientHandler();
        });
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
            {
                Title = "Source",
                Entries = [new VideoData { ID = Id(1), Title = "One", Thumbnail = "https://example.invalid/one.jpg" }]
            }))
        }, thumbnails: pictures);

        var result = channel
            ? await service.CheckChannelForNewVideosStreamingAsync(id, _ => { }, cancel.Token)
            : await service.CheckPlaylistForNewVideosStreamingAsync(id, _ => { }, cancel.Token);

        cancel.IsCancellationRequested.Should().BeTrue();
        result.Success.Should().BeTrue();
        result.NewVideos.Select(v => v.Url).Should().Equal(Url(1));
    }

    [Fact]
    public async Task PlaylistCheck_StoppedWhileItReads_ShouldLinkTheVideosItAdded()
    {
        var id = await AddAsync(channel: false, wholeListRead: true);
        using var stop = new CancellationTokenSource();

        var check = () => Service().CheckPlaylistForNewVideosStreamingAsync(id, line =>
        {
            if (line.Contains(Id(2)))
                stop.Cancel();
        }, stop.Token);

        await check.Should().ThrowAsync<OperationCanceledException>();
        await using var db = _factory.CreateDbContext();
        (await db.Videos.CountAsync()).Should().Be(3);
        (await db.PlaylistVideos.Where(p => p.PlaylistId == id).Select(p => p.Video.Url).ToListAsync()).Should().BeEquivalentTo([Url(0), Url(1), Url(2)]);
    }

    [Theory]
    [InlineData(false, 7)]
    [InlineData(true, 2 * Count)]
    public async Task BackgroundCheck_CountsTheVideosOfAllItsSources_UnlessTheyAreDownloaded(bool autoDownload, int expected)
    {
        _settings.BatchStopAfterVideos = 7;
        await _channels.AddAsync(new Channel { Url = "https://www.youtube.com/@one/videos", Name = "One", IsSubscribed = true, AutoDownload = autoDownload, WholeListRead = true });
        await _channels.AddAsync(new Channel { Url = "https://www.youtube.com/@two/videos", Name = "Two", IsSubscribed = true, AutoDownload = autoDownload, WholeListRead = true });
        var perSource = new Queue<List<string>>([_ids, Enumerable.Range(1000, Count).Select(Id).ToList()]);
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
            {
                Title = "Source",
                Entries = perSource.Dequeue().Select(id => new VideoData { ID = id, Title = id }).ToArray()
            }))
        });

        var found = await service.CheckAllSubscriptionsForNewVideosAsync();

        found.Should().HaveCount(expected);
        perSource.Should().HaveCount(autoDownload ? 0 : 1, "nothing more is checked once the limit is reached");
    }

    [Fact]
    public async Task OlderVideoAlreadyInTheLibrary_IsHeldToo()
    {
        await _videos.AddAsync(new Video { Url = Url(220), Title = "Imported", Status = DownloadStatus.Queued, CreatedAt = DateTime.UtcNow });
        var id = await AddAsync(true, wholeListRead: false);

        await CheckAsync(true, Kind.Background, id);

        (await HeldAsync()).Should().Contain(Url(220));
    }

    [Fact]
    public async Task IncompleteCheck_IsNotTheWholeList()
    {
        var id = await AddAsync(true, wholeListRead: false);
        _errors = ["ERROR: page 3 failed"];
        await CheckAsync(true, Kind.Streaming, id);
        (await WholeListReadAsync(true, id)).Should().BeFalse();

        _errors = [];
        await _channels.SetPlaylistRangeAsync(id, PlaylistRange.Of(null, null, 5));
        await CheckAsync(true, Kind.Streaming, id);
        (await WholeListReadAsync(true, id)).Should().BeFalse("it took only 5 new videos");

        await _channels.SetPlaylistRangeAsync(id, PlaylistRange.None);
        _errors = ["WARNING: something harmless"];
        await CheckAsync(true, Kind.Streaming, id);
        (await WholeListReadAsync(true, id)).Should().BeTrue();
    }

    [Fact]
    public async Task AutoDownload_QueuesTheNewVideosAndNotTheHeldOnes()
    {
        var id = await AddAsync(true, wholeListRead: false);
        var service = Service();
        var queue = new Mock<IDownloadQueueManager>();
        var found = await service.CheckChannelForNewVideosAsync(id);

        var queued = await new AutoDownloadService(service, queue.Object, _playlists).QueueVideosForAutoDownloadAsync(found);

        queued.Should().Be(200);
    }

    [Fact]
    public async Task SavingAStaleCopy_KeepsTheMarks()
    {
        var id = await AddAsync(true, wholeListRead: false);
        var staleChannel = (await _channels.GetByIdAsync(id))!;
        await CheckAsync(true, Kind.Background, id);
        var staleVideo = (await _videos.GetAllAsync()).Single(v => v.Url == Url(210));
        staleVideo.IsHeldOlderVideo = false;

        await _channels.UpdateAsync(staleChannel);
        await _videos.UpdateAsync(staleVideo);

        (await WholeListReadAsync(true, id)).Should().BeTrue();
        (await HeldAsync()).Should().Contain(Url(210));
    }

    [Theory]
    [InlineData(PlaylistOrder.Normal, 199, false)]
    [InlineData(PlaylistOrder.Normal, 200, true)]
    [InlineData(PlaylistOrder.Normal, 300, false)] // the second address starts here
    [InlineData(PlaylistOrder.Normal, 500, true)]
    [InlineData(PlaylistOrder.Reverse, 0, true)]
    [InlineData(PlaylistOrder.Reverse, 99, true)]
    [InlineData(PlaylistOrder.Reverse, 100, false)]
    [InlineData(PlaylistOrder.Random, 0, true)]
    public void Hold_CountsEachAddressInItsOrder(PlaylistOrder order, int index, bool held)
    {
        var hold = new OlderVideoHold(false, PlaylistRange.None, order, [0, 300], 600);

        hold.Found(index, new Video { Id = 1, Url = Url(1), Title = "v" });

        hold.Held.Should().HaveCount(held ? 1 : 0);
    }

    [Fact]
    public void Hold_WithARangeThatEnds_HoldsNothing()
    {
        var hold = new OlderVideoHold(false, PlaylistRange.Of(null, 500, null), PlaylistOrder.Normal, [0], 500);

        hold.Found(400, new Video { Id = 1, Url = Url(1), Title = "v" });

        hold.Held.Should().BeEmpty("the person asked for these items");
    }

    private SubscriptionService Service() => new(_channels, _playlists, _videos, _settings, new FakeYtDlpRunner
    {
        FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, _errors, new VideoData
        {
            Title = "Source",
            Entries = _ids.Select(id => new VideoData { ID = id, Title = id }).ToArray()
        }))
    }, folderRepository: new FolderRepository(_factory));

    private async Task<int> AddAsync(bool channel, bool wholeListRead) => channel
        ? (await _channels.AddAsync(new Channel { Url = "https://www.youtube.com/@whole/videos", Name = "Source", IsSubscribed = true, AutoDownload = true, WholeListRead = wholeListRead })).Id
        : (await _playlists.AddAsync(new Playlist { Url = "https://www.youtube.com/playlist?list=whole", Name = "Source", IsSubscribed = true, AutoDownload = true, WholeListRead = wholeListRead })).Id;

    private async Task<List<Video>> CheckAsync(bool channel, Kind kind, int id)
    {
        var service = Service();
        return (kind, channel) switch
        {
            (Kind.Background, true) => (await service.CheckChannelForNewVideosAsync(id)).ToList(),
            (Kind.Details, true) => (await service.CheckChannelForNewVideosWithDetailsAsync(id)).NewVideos.ToList(),
            (_, true) => (await service.CheckChannelForNewVideosStreamingAsync(id, _ => { })).NewVideos.ToList(),
            (Kind.Background, false) => (await service.CheckPlaylistForNewVideosAsync(id)).ToList(),
            (Kind.Details, false) => (await service.CheckPlaylistForNewVideosWithDetailsAsync(id)).NewVideos.ToList(),
            _ => (await service.CheckPlaylistForNewVideosStreamingAsync(id, _ => { })).NewVideos.ToList()
        };
    }

    private async Task<List<string>> HeldAsync() =>
        (await _videos.GetAllAsync()).Where(v => v.IsHeldOlderVideo).Select(v => v.Url).ToList();

    private async Task<bool> WholeListReadAsync(bool channel, int id) => channel
        ? (await _channels.GetByIdAsync(id))!.WholeListRead
        : (await _playlists.GetByIdAsync(id))!.WholeListRead;
}
