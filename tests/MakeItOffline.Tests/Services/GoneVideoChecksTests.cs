using System;
using System.Collections.Generic;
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
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using Check = MakeItOffline.Tests.Services.SubscriptionServiceTests.ChannelCheck;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>A video whose file a scan found gone is not downloaded again by the next check of its channel or playlist.</summary>
public sealed class GoneVideoChecksTests : IDisposable
{
    private const string Watch = "https://www.youtube.com/watch?v=";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "GoneVideoChecks", Guid.NewGuid().ToString("N"));
    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly TestDbContextFactory _factory;

    public GoneVideoChecksTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Source"));
        _connection.Open();
        _factory = new TestDbContextFactory(new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options);
        using var context = _factory.CreateDbContext();
        context.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _connection.Dispose();
        Directory.Delete(_root, true);
    }

    [Theory]
    [InlineData(Check.Background, false)]
    [InlineData(Check.Details, false)]
    [InlineData(Check.Streaming, false)]
    [InlineData(Check.Background, true)]
    [InlineData(Check.Details, true)]
    [InlineData(Check.Streaming, true)]
    public async Task AScanThenACheck_DownloadsOnlyWhatIsNew(Check check, bool inPlaylist)
    {
        var channels = new ChannelRepository(_factory);
        var playlists = new PlaylistRepository(_factory);
        var videos = new VideoRepository(_factory);
        var channel = inPlaylist ? null : await channels.AddAsync(new Channel { Url = "https://www.youtube.com/@gone", Name = "Source", IsSubscribed = true, AutoDownload = true, WholeListRead = true });
        var playlist = inPlaylist ? await playlists.AddAsync(new Playlist { Url = "https://www.youtube.com/playlist?list=gone", Name = "Source", IsSubscribed = true, AutoDownload = true, WholeListRead = true }) : null;
        await File.WriteAllTextAsync(Path.Combine(_root, "Source", "Kept.mp4"), "media");
        await using (var context = _factory.CreateDbContext())
        {
            foreach (var (id, title) in new[] { ("gone0000001", "Deleted"), ("kept0000001", "Kept") })
            {
                var video = new Video { Url = Watch + id, Title = title, FilePath = Path.Combine(_root, "Source", title + ".mp4"), Status = DownloadStatus.Complete, DownloadedAt = DateTime.UtcNow, ChannelId = channel?.Id };
                context.Videos.Add(video);
                if (playlist != null)
                    context.PlaylistVideos.Add(new PlaylistVideo { PlaylistId = playlist.Id, Playlist = null!, Video = video });
            }

            await context.SaveChangesAsync();
        }

        await using (var context = _factory.CreateDbContext())
            (await new FileScannerService(context).ScanAndMatchFilesAsync([_root], FileScanScope.All, null, default, new NewVideoFiles([_root])))
                .MarkedNotDownloaded.Should().Be(1);
        var service = new SubscriptionService(channels, playlists, videos, new AppSettings { YtDlpPath = "yt-dlp", FFmpegPath = "ffmpeg", DownloadFolder = _root }, new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
            {
                Title = "Source",
                Entries = new[] { "newer000001", "gone0000001", "kept0000001" }.Select(id => new VideoData { ID = id, Title = "Video " + id, Url = Watch + id }).ToArray()
            }))
        });
        (await service.GetPendingDownloadsAsync(null, null)).Should().BeEmpty();
        (await service.GetSubscriptionStatsAsync()).TotalPendingDownloads.Should().Be(0);

        IEnumerable<Video> found = (check, inPlaylist) switch
        {
            (Check.Background, false) => await service.CheckChannelForNewVideosAsync(channel!.Id),
            (Check.Details, false) => (await service.CheckChannelForNewVideosWithDetailsAsync(channel!.Id)).NewVideos,
            (_, false) => (await service.CheckChannelForNewVideosStreamingAsync(channel!.Id, _ => { })).NewVideos,
            (Check.Background, true) => await service.CheckPlaylistForNewVideosAsync(playlist!.Id),
            (Check.Details, true) => (await service.CheckPlaylistForNewVideosWithDetailsAsync(playlist!.Id)).NewVideos,
            _ => (await service.CheckPlaylistForNewVideosStreamingAsync(playlist!.Id, _ => { })).NewVideos
        };
        var queue = new Mock<IDownloadQueueManager>();
        (await new AutoDownloadService(service, queue.Object, playlists).QueueVideosForAutoDownloadAsync(found)).Should().Be(1);

        queue.Invocations.Should().ContainSingle().Which.Arguments[0].Should().Be(Watch + "newer000001");
        (await service.GetPendingDownloadsAsync(channel?.Id, playlist?.Id)).Select(p => p.Url).Should().Equal(Watch + "newer000001");
    }
}
