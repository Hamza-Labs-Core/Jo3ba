using System;
using System.Collections.Generic;
using System.IO;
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
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using Check = MakeItOffline.Tests.Services.SubscriptionServiceTests.ChannelCheck;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Downloaded videos gone from the list of their channel or playlist (LI19, Tartube's track_missing_videos_flag and
/// track_missing_time_days): marked only by a check that read the whole list, and unmarked when they are back.
/// </summary>
public sealed class RemovedFromListTests : IDisposable
{
    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly TestDbContextFactory _factory;
    private readonly ChannelRepository _channels;
    private readonly PlaylistRepository _playlists;
    private readonly VideoRepository _videos;
    private readonly AppSettings _settings = new() { YtDlpPath = "yt-dlp", FFmpegPath = "ffmpeg", DownloadFolder = "/tmp/downloads", TrackRemovedVideos = true };
    private VideoData[] _list = [];
    private string[] _errors = [];

    public RemovedFromListTests()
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

    private SubscriptionService Service() => new(_channels, _playlists, _videos, _settings, new FakeYtDlpRunner
    {
        FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, _errors, new VideoData { Title = "List", Entries = _list }))
    });

    private static VideoData Entry(string id, int daysAgo = 1) =>
        new() { ID = id, Title = $"Video {id}", Timestamp = DateTime.UtcNow.AddDays(-daysAgo) };

    private async Task CheckAsync(Check check, int? channelId, int? playlistId)
    {
        var service = Service();
        if (channelId is { } channel)
        {
            await (check switch
            {
                Check.Background => service.CheckChannelForNewVideosAsync(channel),
                Check.Details => service.CheckChannelForNewVideosWithDetailsAsync(channel),
                _ => (Task)service.CheckChannelForNewVideosStreamingAsync(channel, _ => { })
            });
            return;
        }

        await (check switch
        {
            Check.Background => service.CheckPlaylistForNewVideosAsync(playlistId!.Value),
            Check.Details => service.CheckPlaylistForNewVideosWithDetailsAsync(playlistId!.Value),
            _ => (Task)service.CheckPlaylistForNewVideosStreamingAsync(playlistId!.Value, _ => { })
        });
    }

    /// <summary>A channel or playlist whose three listed videos are downloaded; the third is 100 days old.</summary>
    private async Task<(int? Channel, int? Playlist)> SeedAsync(bool playlist = false)
    {
        _list = [Entry("remove00001"), Entry("remove00002", 5), Entry("remove00003", 100)];
        int? channelId = null, playlistId = null;
        if (playlist)
            playlistId = (await _playlists.AddAsync(new Playlist { Url = "https://www.youtube.com/playlist?list=rem", Name = "List", IsSubscribed = true, CreatedAt = DateTime.UtcNow })).Id;
        else
            channelId = (await _channels.AddAsync(new Channel { Url = "https://www.youtube.com/@removed", Name = "Channel", IsSubscribed = true, CreatedAt = DateTime.UtcNow })).Id;
        await CheckAsync(Check.Background, channelId, playlistId);
        await using var context = _factory.CreateDbContext();
        await context.Videos.ExecuteUpdateAsync(s => s.SetProperty(v => v.Status, DownloadStatus.Complete).SetProperty(v => v.FilePath, "/tmp/downloads/a.mp4"));
        return (channelId, playlistId);
    }

    private async Task<string[]> MissingAsync()
    {
        await using var context = _factory.CreateDbContext();
        return await context.Videos.Where(v => v.IsMissing).OrderBy(v => v.Url).Select(v => v.Url.Substring(v.Url.Length - 1)).ToArrayAsync();
    }

    [Theory]
    [InlineData(Check.Background, false)]
    [InlineData(Check.Details, false)]
    [InlineData(Check.Streaming, false)]
    [InlineData(Check.Background, true)]
    [InlineData(Check.Details, true)]
    [InlineData(Check.Streaming, true)]
    public async Task ACheck_ShouldGiveTheRealTitleToAVideoNamedAfterItsId_AndLeaveOtherTitles(Check check, bool playlist)
    {
        var (channelId, playlistId) = await SeedAsync(playlist);
        await using (var context = _factory.CreateDbContext())
        {
            var stored = await context.Videos.OrderBy(v => v.Url).ToListAsync();
            stored[0].Title = "youtube video #remove00001";
            stored[1].Title = "Named by me";
            stored[1].OriginalTitle = "youtube video #remove00002";
            stored[2].Title = "An older title";
            await context.SaveChangesAsync();
        }

        await CheckAsync(check, channelId, playlistId);

        await using var after = _factory.CreateDbContext();
        var videos = await after.Videos.OrderBy(v => v.Url).ToListAsync();
        videos.Select(v => v.Title).Should().Equal("Video remove00001", "Named by me", "An older title");
        videos[1].OriginalTitle.Should().Be("Video remove00002");
        videos.Should().OnlyContain(v => v.Status == DownloadStatus.Complete && v.FilePath == "/tmp/downloads/a.mp4", "only the title changes");
    }

    [Theory]
    [InlineData(Check.Background, false)]
    [InlineData(Check.Details, false)]
    [InlineData(Check.Streaming, false)]
    [InlineData(Check.Background, true)]
    [InlineData(Check.Details, true)]
    [InlineData(Check.Streaming, true)]
    public async Task ACheck_ShouldNameTheFilesAfterTheRealTitle_AndNeverAskForTheVideoAgain(Check check, bool playlist)
    {
        var folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", $"titles-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var (channelId, playlistId) = await SeedAsync(playlist);
            string At(string name) => Path.Combine(folder, name);
            await File.WriteAllTextAsync(At("youtube video #remove00001.mp4"), "video");
            await File.WriteAllTextAsync(At("youtube video #remove00001.jpg"), "picture");
            await using (var context = _factory.CreateDbContext())
            {
                var stored = await context.Videos.OrderBy(v => v.Url).ToListAsync();
                stored[0].Title = "youtube video #remove00001";
                stored[0].FilePath = At("youtube video #remove00001.mp4");
                stored[0].ThumbnailFilePath = At("youtube video #remove00001.jpg");
                // Its drive is not there now
                stored[1].Title = "youtube video #remove00002";
                stored[1].FilePath = At("gone/youtube video #remove00002.mp4");
                await context.SaveChangesAsync();
            }

            // The second check must find everything as the first left it
            for (var run = 0; run < 2; run++)
            {
                await CheckAsync(check, channelId, playlistId);

                Directory.GetFiles(folder).Select(Path.GetFileName).Should().BeEquivalentTo("Video remove00001.mp4", "Video remove00001.jpg");
                await using var after = _factory.CreateDbContext();
                var videos = await after.Videos.OrderBy(v => v.Url).ToListAsync();
                videos.Should().HaveCount(3).And.OnlyContain(v => v.IsDownloaded && !v.IsMissing);
                videos[0].FilePath.Should().Be(At("Video remove00001.mp4"));
                videos[0].ThumbnailFilePath.Should().Be(At("Video remove00001.jpg"));
                videos[1].Title.Should().Be("Video remove00002");
                videos[1].FilePath.Should().Be(At("gone/youtube video #remove00002.mp4"), "a file that is not there now is not renamed");
                (await Service().GetPendingDownloadsAsync(channelId, playlistId)).Should().BeEmpty();
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACheck_ShouldLeaveTheTitleOfAVideoThatIsNotChecked(bool byFolder)
    {
        var (channelId, _) = await SeedAsync();
        await using (var context = _factory.CreateDbContext())
        {
            var stored = await context.Videos.OrderBy(v => v.Url).FirstAsync();
            stored.Title = "youtube video #remove00001";
            if (byFolder)
                stored.Folder = new Folder { Name = "Not checked", DontCheck = true };
            else
                stored.DontCheck = true;
            await context.SaveChangesAsync();
        }

        await CheckAsync(Check.Background, channelId, null);

        await using var after = _factory.CreateDbContext();
        (await after.Videos.OrderBy(v => v.Url).FirstAsync()).Title.Should().Be("youtube video #remove00001");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACheckThatStopsAtTheRunsLimit_ShouldMarkNothingAsMissing(bool playlist)
    {
        var (channel, list) = await SeedAsync(playlist);
        _list = [Entry("remove00009"), .. _list];
        var run = new LimitedRun(new BatchLimits(MaxVideos: 1), downloads: false);

        await (channel is { } id
            ? Service().CheckChannelForNewVideosStreamingAsync(id, _ => { }, run.CountFound, CancellationToken.None)
            : Service().CheckPlaylistForNewVideosStreamingAsync(list!.Value, _ => { }, run.CountFound, CancellationToken.None));

        run.Reached.Should().Be("1 videos");
        (await MissingAsync()).Should().BeEmpty("it never reached them in the list");
    }

    [Theory]
    [InlineData(Check.Background, false)]
    [InlineData(Check.Details, false)]
    [InlineData(Check.Streaming, false)]
    [InlineData(Check.Background, true)]
    [InlineData(Check.Details, true)]
    [InlineData(Check.Streaming, true)]
    public async Task ACheck_ShouldMarkDownloadedVideosThatAreGone_AndUnmarkThemWhenTheyAreBack(Check check, bool playlist)
    {
        var (channelId, playlistId) = await SeedAsync(playlist);
        var all = _list;
        _list = [all[0], new VideoData { ID = "remove00002", Title = "[Private video]" }];

        await CheckAsync(check, channelId, playlistId);
        (await MissingAsync()).Should().Equal("2", "3");
        await using (var context = _factory.CreateDbContext())
        {
            var gone = await context.Videos.FirstAsync(v => v.IsMissing);
            gone.MissingReason.Should().Be(MissingVideoDetector.RemovedFromListReason);
            gone.Status.Should().Be(DownloadStatus.Complete, "the file is still there");
            gone.FilePath.Should().NotBeNull();
        }

        _list = all;
        await CheckAsync(check, channelId, playlistId);
        (await MissingAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task OnlyVideosUploadedWithinTheDays_ShouldBeMarked()
    {
        var (channelId, _) = await SeedAsync();
        _settings.TrackRemovedWithinDays = 14;
        _list = [_list[0]];

        await CheckAsync(Check.Background, channelId, null);

        (await MissingAsync()).Should().Equal("2");
    }

    [Theory]
    [InlineData("off")]
    [InlineData("range")]
    [InlineData("error")]
    [InlineData("incomplete")]
    [InlineData("empty")]
    public async Task NothingShouldBeMarked_WhenTheWholeListWasNotRead_OrTheSettingIsOff(string why)
    {
        var (channelId, _) = await SeedAsync();
        _list = why == "empty" ? [] : [_list[0]];
        if (why == "off")
            _settings.TrackRemovedVideos = false;
        if (why == "range")
            await Service().SetChannelPlaylistRangeAsync(channelId!.Value, PlaylistRange.Of(1, 1, null));
        if (why == "error")
            _errors = ["ERROR: [youtube:tab] unable to download"];
        if (why == "incomplete")
            _errors = ["WARNING: [youtube:tab] Incomplete data received. Giving up after 3 retries"];

        await CheckAsync(Check.Background, channelId, null);

        (await MissingAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task AVideoThatWasNeverInTheList_ShouldNotBeMarked()
    {
        var (channelId, _) = await SeedAsync();
        await _videos.AddAsync(new Video
        {
            Url = "https://www.youtube.com/watch?v=pasted00009",
            Title = "Pasted",
            ChannelId = channelId,
            Status = DownloadStatus.Complete,
            FilePath = "/tmp/downloads/b.mp4",
            CreatedAt = DateTime.UtcNow
        });

        await CheckAsync(Check.Background, channelId, null);

        (await MissingAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task APlaylist_ShouldNotDecideAboutAVideoItsChannelStillLists()
    {
        var (_, _) = await SeedAsync();
        var channelList = _list;
        var playlist = await _playlists.AddAsync(new Playlist { Url = "https://www.youtube.com/playlist?list=two", Name = "Two", IsSubscribed = true, CreatedAt = DateTime.UtcNow });
        await CheckAsync(Check.Background, null, playlist.Id);
        _list = [channelList[0]];

        await CheckAsync(Check.Background, null, playlist.Id);

        (await MissingAsync()).Should().BeEmpty("taking a video out of a playlist does not remove it from its channel");
    }
}
