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

/// <summary>"Stop checking a channel after N videos already in the library", counted as Tartube counts them (DL31).</summary>
public sealed class KnownVideoLimitTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly ChannelRepository _channels;
    private readonly PlaylistRepository _playlists;
    private readonly VideoRepository _videos;
    private readonly AppSettings _settings = new() { YtDlpPath = "yt-dlp", FFmpegPath = "ffmpeg", DownloadFolder = "/tmp/downloads" };

    public KnownVideoLimitTests()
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

    [Fact]
    public void Limit_ShouldStopAnAddressAfterNKnown_AlsoWithNewVideosBetween()
    {
        var limit = new KnownVideoLimit(3);
        var read = new List<int>();
        var pattern = "NKKNKKKN";
        for (var i = 0; i < pattern.Length; i++)
        {
            if (!limit.ShouldRead(i))
                continue;
            read.Add(i);
            if (pattern[i] == 'K')
                limit.Downloaded();
            else
                limit.NotDownloaded(new Video { Url = "u", Title = "New" }, known: false);
        }

        read.Should().Equal(0, 1, 2, 3, 4);
        limit.StoppedEarly.Should().BeTrue();
        limit.StoppedMessage.Should().Be("Stopped after 3 known videos (setting)");
    }

    [Fact]
    public void Limit_ShouldCountEachAddressOnItsOwn()
    {
        var limit = new KnownVideoLimit(2, [0, 3]);
        var read = new List<int>();
        for (var i = 0; i < 6; i++)
        {
            if (!limit.ShouldRead(i))
                continue;
            read.Add(i);
            limit.Downloaded();
        }

        read.Should().Equal(0, 1, 3, 4);
    }

    [Fact]
    public void Limit_Zero_ShouldReadEverything()
    {
        var limit = new KnownVideoLimit(0);
        Enumerable.Range(0, 50).Should().OnlyContain(i => limit.ShouldRead(i) && !limit.Downloaded());
        limit.StoppedEarly.Should().BeFalse();
    }

    [Theory]
    [InlineData(SubscriptionServiceTests.ChannelCheck.Background)]
    [InlineData(SubscriptionServiceTests.ChannelCheck.Details)]
    [InlineData(SubscriptionServiceTests.ChannelCheck.Streaming)]
    public async Task CheckChannel_ShouldStopAfterNKnownVideos(SubscriptionServiceTests.ChannelCheck check)
    {
        _settings.StopCheckAfterKnownVideos = 3;
        var channel = await AddChannelAsync();
        // New, Known, Known, New, Known, New
        string[] ids = ["new00000001", "kno00000002", "kno00000003", "new00000004", "kno00000005", "new00000006"];
        foreach (var id in ids.Where(i => i.StartsWith("kno", StringComparison.Ordinal)))
            await AddDownloadedAsync(id);
        var runner = Returning(_ => ids);
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, runner);

        var (found, stopped, output) = await RunAsync(service, check, channel.Id);

        found.Should().BeEquivalentTo(["https://www.youtube.com/watch?v=new00000001", "https://www.youtube.com/watch?v=new00000004"],
            "the 6th video comes after 3 known ones and is not read; the new 4th did not start the count again");
        if (check != SubscriptionServiceTests.ChannelCheck.Background)
        {
            stopped.Should().BeTrue();
            output.Last().Should().EndWith("Stopped after 3 known videos (setting)");
        }
    }

    [Fact]
    public async Task CheckChannel_WithLimitOff_ShouldCheckAll()
    {
        var channel = await AddChannelAsync();
        string[] ids = ["kno00000001", "kno00000002", "kno00000003", "new00000004"];
        foreach (var id in ids.Take(3))
            await AddDownloadedAsync(id);
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, Returning(_ => ids));

        var result = await service.CheckChannelForNewVideosStreamingAsync(channel.Id, _ => { });

        result.NewVideos.Should().ContainSingle(v => v.Url.EndsWith("new00000004", StringComparison.Ordinal));
        result.StoppedEarly.Should().BeFalse();
    }

    [Fact]
    public async Task CheckChannel_WithTwoAddresses_ShouldResetTheCountForEachAddress()
    {
        _settings.StopCheckAfterKnownVideos = 2;
        var channel = await AddChannelAsync();
        await new SubscriptionService(_channels, _playlists, _videos, _settings)
            .UpdateChannelUrlsAsync(channel.Id, ["https://www.youtube.com/@limit/videos", "https://www.youtube.com/@limit/shorts"]);
        foreach (var id in new[] { "kno0000000a", "kno0000000b", "kno0000000d", "kno0000000e" })
            await AddDownloadedAsync(id);
        var runner = Returning(url => url.EndsWith("/videos", StringComparison.Ordinal)
            ? ["kno0000000a", "kno0000000b", "new0000000c"]
            : ["kno0000000d", "kno0000000e", "new0000000f"]);
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, runner);

        var result = await service.CheckChannelForNewVideosStreamingAsync(channel.Id, _ => { });

        result.NewVideos.Should().BeEmpty("each address stops after its own 2 known videos");
        result.StoppedEarly.Should().BeTrue();
        result.ExistingVideosSkipped.Should().Be(4);
    }

    [Fact]
    public async Task CheckPlaylist_ShouldIgnoreTheLimitAndSaySoOnce()
    {
        _settings.StopCheckAfterKnownVideos = 1;
        var playlist = await _playlists.AddAsync(new Playlist
        {
            Url = "https://www.youtube.com/playlist?list=limit",
            Name = "Limit",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });
        string[] ids = ["kno00000001", "kno00000002", "new00000003"];
        foreach (var id in ids.Take(2))
            await AddDownloadedAsync(id);
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, Returning(_ => ids));
        var output = new List<string>();

        var result = await service.CheckPlaylistForNewVideosStreamingAsync(playlist.Id, output.Add);

        result.NewVideos.Should().ContainSingle();
        result.StoppedEarly.Should().BeFalse();
        output.Count(l => l.Contains("Playlists are not in date order", StringComparison.Ordinal)).Should().Be(1);
    }

    [Theory]
    [InlineData(SubscriptionServiceTests.ChannelCheck.Background)]
    [InlineData(SubscriptionServiceTests.ChannelCheck.Details)]
    [InlineData(SubscriptionServiceTests.ChannelCheck.Streaming)]
    public async Task CheckPlaylist_WithTheLimitOnForPlaylists_ShouldStopAfterNKnownVideos(SubscriptionServiceTests.ChannelCheck check)
    {
        _settings.StopCheckAfterKnownVideos = 2;
        _settings.StopPlaylistCheckAfterKnownVideos = true;
        var playlist = await _playlists.AddAsync(new Playlist
        {
            Url = "https://www.youtube.com/playlist?list=newestfirst",
            Name = "Newest first",
            IsSubscribed = true,
            LastChecked = DateTime.UtcNow,
            ReadList = null, // an earlier check got through it
            CreatedAt = DateTime.UtcNow
        });
        // New, Known, New, Known, New: the last comes after 2 known ones
        string[] ids = ["new00000001", "kno00000002", "new00000003", "kno00000004", "new00000005"];
        foreach (var id in ids.Where(i => i.StartsWith("kno", StringComparison.Ordinal)))
            await AddDownloadedAsync(id);
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, Returning(_ => ids));
        var output = new List<string>();

        string[] found;
        bool stopped;
        switch (check)
        {
            case SubscriptionServiceTests.ChannelCheck.Background:
                found = (await service.CheckPlaylistForNewVideosAsync(playlist.Id)).Select(v => v.Url).ToArray();
                stopped = true;
                break;
            case SubscriptionServiceTests.ChannelCheck.Details:
                var details = await service.CheckPlaylistForNewVideosWithDetailsAsync(playlist.Id);
                found = details.NewVideos.Select(v => v.Url).ToArray();
                stopped = details.StoppedEarly;
                output.AddRange(details.ToolOutput);
                break;
            default:
                var streamed = await service.CheckPlaylistForNewVideosStreamingAsync(playlist.Id, output.Add);
                found = streamed.NewVideos.Select(v => v.Url).ToArray();
                stopped = streamed.StoppedEarly;
                break;
        }

        found.Should().BeEquivalentTo(["https://www.youtube.com/watch?v=new00000001", "https://www.youtube.com/watch?v=new00000003"]);
        stopped.Should().BeTrue();
        if (check != SubscriptionServiceTests.ChannelCheck.Background)
        {
            output.Should().Contain(l => l.EndsWith("Stopped after 2 known videos (setting)", StringComparison.Ordinal));
            output.Should().NotContain(l => l.Contains("Playlists are not in date order", StringComparison.Ordinal));
        }
    }

    private static FakeYtDlpRunner Returning(Func<string, string[]> ids) => new()
    {
        FetchHandler = (url, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
        {
            Title = "Channel",
            Entries = ids(url).Select(id => new VideoData { ID = id, Title = $"Video {id}" }).ToArray()
        }))
    };

    private async Task<Channel> AddChannelAsync() => await _channels.AddAsync(new Channel
    {
        Url = "https://www.youtube.com/@limit",
        Name = "Limit",
        IsSubscribed = true,
        LastChecked = DateTime.UtcNow,
        ReadList = null, // an earlier check got through it
        CreatedAt = DateTime.UtcNow
    });

    private async Task AddDownloadedAsync(string id) => await _videos.AddAsync(new Video
    {
        Url = $"https://www.youtube.com/watch?v={id}",
        Title = id,
        Status = DownloadStatus.Complete,
        CreatedAt = DateTime.UtcNow
    });

    private static async Task<(string[] Found, bool Stopped, List<string> Output)> RunAsync(
        SubscriptionService service, SubscriptionServiceTests.ChannelCheck check, int channelId)
    {
        switch (check)
        {
            case SubscriptionServiceTests.ChannelCheck.Background:
                return ((await service.CheckChannelForNewVideosAsync(channelId)).Select(v => v.Url).ToArray(), false, []);
            case SubscriptionServiceTests.ChannelCheck.Details:
                var details = await service.CheckChannelForNewVideosWithDetailsAsync(channelId);
                return (details.NewVideos.Select(v => v.Url).ToArray(), details.StoppedEarly, details.ToolOutput);
            default:
                var output = new List<string>();
                var streamed = await service.CheckChannelForNewVideosStreamingAsync(channelId, output.Add);
                return (streamed.NewVideos.Select(v => v.Url).ToArray(), streamed.StoppedEarly, output);
        }
    }
}
