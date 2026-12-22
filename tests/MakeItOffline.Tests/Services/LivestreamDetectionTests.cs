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
using Moq;
using Xunit;
using DownloadPriority = MakeItOffline.Avalonia.Models.DownloadPriority;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Channel checks tell upcoming, live and finished streams apart, and normal downloads leave the streams that have not
/// ended out.
/// </summary>
public sealed class LivestreamDetectionTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly ChannelRepository _channels;
    private readonly PlaylistRepository _playlists;
    private readonly VideoRepository _videos;
    private readonly AppSettings _settings = new() { DownloadFolder = "/tmp/downloads" };

    public LivestreamDetectionTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        var factory = new TestDbContextFactory(options);
        _channels = new ChannelRepository(factory);
        _playlists = new PlaylistRepository(factory);
        _videos = new VideoRepository(factory);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    private static readonly DateTime Release = new(2026, 12, 1, 18, 0, 0, DateTimeKind.Utc);

    private static VideoData Entry(string id, LiveStatus status) => new()
    {
        ID = id,
        Title = $"Video {id}",
        LiveStatus = status,
        ReleaseTimestamp = status == LiveStatus.IsUpcoming ? Release : null
    };

    private (SubscriptionService Service, FakeYtDlpRunner Runner) ServiceReturning(params VideoData[] entries)
    {
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData { Title = "Channel", Entries = entries }))
        };
        return (new SubscriptionService(_channels, _playlists, _videos, _settings, runner), runner);
    }

    private Task<Channel> AddChannelAsync() => _channels.AddAsync(new Channel
    {
        Url = "https://www.youtube.com/@livech",
        Name = "Live channel",
        IsSubscribed = true,
        CreatedAt = DateTime.UtcNow
    });

    [Fact]
    public async Task ChannelCheck_ShouldStoreEachVideosLiveStatusAndStartTime()
    {
        var channel = await AddChannelAsync();
        var (service, runner) = ServiceReturning(
            Entry("upcoming001", LiveStatus.IsUpcoming),
            Entry("livenow0001", LiveStatus.IsLive),
            Entry("waslive0001", LiveStatus.WasLive),
            Entry("postlive001", LiveStatus.PostLive),
            Entry("normal00001", LiveStatus.NotLive));
        var output = new List<string>();

        var result = await service.CheckChannelForNewVideosStreamingAsync(channel.Id, output.Add);

        result.NewVideos.Should().HaveCount(5);
        var byId = (await _videos.GetByChannelIdAsync(channel.Id)).ToDictionary(v => v.Url.Split("v=")[1]);
        byId["upcoming001"].LiveStatus.Should().Be(VideoLiveStatus.Upcoming);
        byId["upcoming001"].LiveStartsAt.Should().Be(Release);
        byId["livenow0001"].LiveStatus.Should().Be(VideoLiveStatus.Live);
        byId["waslive0001"].LiveStatus.Should().Be(VideoLiveStatus.WasLive);
        byId["postlive001"].LiveStatus.Should().Be(VideoLiveStatus.PostLive);
        byId["normal00001"].LiveStatus.Should().Be(VideoLiveStatus.NotLive);

        output.Should().Contain(l => l.Contains($"UPCOMING (starts {Release.ToLocalTime():HH:mm}): upcoming001"));
        output.Should().Contain(l => l.Contains("LIVE: livenow0001"));
        output.Should().Contain(l => l.Contains("WAS LIVE: waslive0001"));
        output.Should().Contain(l => l.Contains("NEW: normal00001"));
        runner.FetchCalls.Single().Options!.ToString().Should().Contain("--ignore-no-formats-error",
            "upcoming streams have no formats and would otherwise be left out");
    }

    [Fact]
    public async Task KnownUpcomingVideoThatHasEnded_ShouldBeUpdatedByTheNextCheck()
    {
        var channel = await AddChannelAsync();
        await ServiceReturning(Entry("upcoming002", LiveStatus.IsUpcoming)).Service.CheckChannelForNewVideosAsync(channel.Id);

        await ServiceReturning(Entry("upcoming002", LiveStatus.WasLive)).Service.CheckChannelForNewVideosAsync(channel.Id);

        var video = (await _videos.GetByChannelIdAsync(channel.Id)).Single();
        video.LiveStatus.Should().Be(VideoLiveStatus.WasLive);
        video.LiveStatusChangedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task PlaylistCheck_ShouldStoreTheLiveStatusToo()
    {
        var playlist = await _playlists.AddAsync(new Playlist
        {
            Url = "https://www.youtube.com/playlist?list=livelist",
            Name = "Live playlist",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });
        var (service, _) = ServiceReturning(Entry("livenow0002", LiveStatus.IsLive));

        await service.CheckPlaylistForNewVideosStreamingAsync(playlist.Id, _ => { });

        (await _videos.GetByUrlAsync("https://www.youtube.com/watch?v=livenow0002"))!.LiveStatus.Should().Be(VideoLiveStatus.Live);
    }

    private static Video Found(string id, VideoLiveStatus status) => new()
    {
        Url = $"https://www.youtube.com/watch?v={id}",
        Title = id,
        LiveStatus = status,
        ChannelId = 1
    };

    [Fact]
    public async Task AutoDownload_ShouldSkipUpcomingAndLiveStreamsButDownloadFinishedOnes()
    {
        var subscriptions = new Mock<ISubscriptionService>();
        subscriptions.Setup(s => s.GetChannelByIdAsync(1))
            .ReturnsAsync(new Channel { Id = 1, Name = "Auto", Url = "https://www.youtube.com/@auto", IsSubscribed = true, AutoDownload = true });
        var queue = new Mock<IDownloadQueueManager>();
        var service = new AutoDownloadService(subscriptions.Object, queue.Object, new Mock<IPlaylistRepository>().Object);

        var queued = await service.QueueVideosForAutoDownloadAsync([
            Found("upcoming003", VideoLiveStatus.Upcoming),
            Found("livenow0003", VideoLiveStatus.Live),
            Found("waslive0003", VideoLiveStatus.WasLive),
            Found("normal00003", VideoLiveStatus.NotLive)
        ]);

        queued.Should().Be(2);
        queue.Verify(q => q.AddToQueueAsync(It.Is<string>(u => u.Contains("upcoming003") || u.Contains("livenow0003")),
            It.IsAny<DownloadPriority>(), It.IsAny<string?>()), Times.Never);
        queue.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=waslive0003", DownloadPriority.Normal, It.IsAny<string?>()), Times.Once);
    }

    [Fact]
    public async Task DownloadAll_ShouldLeaveOutStreamsThatHaveNotEndedAndSaySo()
    {
        var queue = new Mock<IDownloadQueueManager>();
        var entry = new OperationHistoryEntry();
        entry.AddFoundVideos([
            Found("upcoming004", VideoLiveStatus.Upcoming),
            Found("livenow0004", VideoLiveStatus.Live),
            Found("waslive0004", VideoLiveStatus.WasLive),
            Found("normal00004", VideoLiveStatus.NotLive)
        ]);

        var added = await new FoundVideoQueuer(queue.Object, action =>
        {
            action();
            return Task.CompletedTask;
        }).QueueAsync(entry);

        added.Should().Be(2);
        queue.Verify(q => q.AddToQueueAsync(It.Is<string>(u => u.Contains("upcoming004") || u.Contains("livenow0004")), It.IsAny<DownloadPriority>()), Times.Never);
        entry.Description.Should().Be("Queued 2 of 2 videos; 2 livestreams are waiting (see Library → Livestreams)");
        entry.HasFoundVideos.Should().BeFalse();
    }

    [Fact]
    public async Task DownloadAll_WithOnlyStreams_ShouldQueueNothingAndSaySo()
    {
        var queue = new Mock<IDownloadQueueManager>();
        var entry = new OperationHistoryEntry();
        entry.AddFoundVideos([Found("upcoming005", VideoLiveStatus.Upcoming)]);

        (await new FoundVideoQueuer(queue.Object, action =>
        {
            action();
            return Task.CompletedTask;
        }).QueueAsync(entry)).Should().Be(0);

        entry.Description.Should().Be("Queued 0 of 0 videos; 1 livestream is waiting (see Library → Livestreams)");
    }

    [Fact]
    public async Task Recorder_ShouldQueueARecordingThroughTheChannelsRouteAndWaitForAnUpcomingStream()
    {
        var channel = await _channels.AddAsync(new Channel { Url = "https://www.youtube.com/@rec", Name = "Rec", VpnRoute = "Proton 3", CreatedAt = DateTime.UtcNow });
        var video = await _videos.AddAsync(new Video
        {
            Url = "https://www.youtube.com/watch?v=upcoming006",
            Title = "Stream",
            ChannelId = channel.Id,
            LiveStatus = VideoLiveStatus.Upcoming,
            LiveStartsAt = Release,
            CreatedAt = DateTime.UtcNow
        });
        var queue = new Mock<IDownloadQueueManager>();
        (await new LivestreamRecorder(queue.Object, _videos).RecordAsync(video)).Should().BeFalse("the queue did not take it");
        (await _videos.GetByIdAsync(video.Id))!.LiveRecording.Should().NotBe(LiveRecordingState.Recording);

        queue.Invocations.Clear();
        queue.Setup(q => q.AddRecordingAsync(video.Url, "Proton 3", true, Release)).ReturnsAsync(true);
        (await new LivestreamRecorder(queue.Object, _videos).RecordAsync(video)).Should().BeTrue();

        queue.Verify(q => q.AddRecordingAsync(video.Url, "Proton 3", true, Release), Times.Once);
        (await _videos.GetByIdAsync(video.Id))!.LiveRecording.Should().Be(LiveRecordingState.Recording);
        (await new LivestreamRecorder(queue.Object, _videos).RecordAsync(new Video { Url = "u", Title = "t" }))
            .Should().BeFalse("an ordinary video is not recorded");
    }
}
