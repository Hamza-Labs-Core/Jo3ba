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

/// <summary>
/// The playlist range of a channel or playlist (its own, else its profile's): which items a check asks yt-dlp for,
/// and at most how many new videos one check takes. Like Tartube's playlist_start, playlist_end and max_downloads.
/// </summary>
public sealed class SubscriptionPlaylistRangeTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly ChannelRepository _channels;
    private readonly PlaylistRepository _playlists;
    private readonly VideoRepository _videos;
    private readonly ProfileRepository _profiles;
    private readonly AppSettings _settings = new() { YtDlpPath = "yt-dlp", FFmpegPath = "ffmpeg", DownloadFolder = "/tmp/downloads" };
    private static readonly string[] Ids = ["rng00000001", "rng00000002", "rng00000003", "rng00000004", "rng00000005"];

    public SubscriptionPlaylistRangeTests()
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
        _profiles = new ProfileRepository(factory);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    [Theory]
    [InlineData(SubscriptionServiceTests.ChannelCheck.Background)]
    [InlineData(SubscriptionServiceTests.ChannelCheck.Details)]
    [InlineData(SubscriptionServiceTests.ChannelCheck.Streaming)]
    public async Task ChannelCheck_AsksForTheItemsOfItsRange_AndTakesAtMostTheNewVideosSet(SubscriptionServiceTests.ChannelCheck check)
    {
        var channel = await AddChannelAsync();
        var runner = Returning(Ids);
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, runner);
        await service.SetChannelPlaylistRangeAsync(channel.Id, PlaylistRange.Of(2, 40, 2));

        var found = await CheckChannelAsync(service, check, channel.Id);

        // The channel's plain address is first asked for its tabs, which this one does not have
        runner.FetchCalls.Should().HaveCount(2);
        var fetch = runner.FetchCalls[1].Options!;
        YtDlpArgs.Values(fetch, "--playlist-start").Should().Equal("2");
        YtDlpArgs.Values(fetch, "--playlist-end").Should().Equal("40");
        found.Should().Equal("https://www.youtube.com/watch?v=rng00000001", "https://www.youtube.com/watch?v=rng00000002");
    }

    [Fact]
    public async Task ChannelCheck_WithoutARange_ReadsTheWholeList()
    {
        var channel = await AddChannelAsync();
        var runner = Returning(Ids);

        var result = await new SubscriptionService(_channels, _playlists, _videos, _settings, runner)
            .CheckChannelForNewVideosStreamingAsync(channel.Id, _ => { });

        result.NewVideos.Should().HaveCount(5);
        var fetch = runner.FetchCalls.Single().Options!;
        YtDlpArgs.Values(fetch, "--playlist-start").Should().BeEmpty();
        YtDlpArgs.Values(fetch, "--playlist-end").Should().BeEmpty();
    }

    [Fact]
    public async Task ChannelCheck_KnownVideosDoNotCountAgainstTheMostNewVideos()
    {
        var channel = await AddChannelAsync();
        await AddDownloadedAsync(Ids[0]);
        await AddDownloadedAsync(Ids[1]);
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, Returning(Ids));
        await service.SetChannelPlaylistRangeAsync(channel.Id, PlaylistRange.Of(null, null, 2));
        var output = new List<string>();

        var result = await service.CheckChannelForNewVideosStreamingAsync(channel.Id, output.Add);

        result.NewVideos.Select(v => v.Url).Should().Equal(
            "https://www.youtube.com/watch?v=rng00000003", "https://www.youtube.com/watch?v=rng00000004");
        output.Should().Contain(l => l.Contains("Took the most new videos for one check (2, playlist range)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ChannelCheck_WithoutARangeOfItsOwn_UsesItsProfilesRange()
    {
        var profile = await _profiles.AddAsync(new DownloadProfile { Name = "Newest 3", PlaylistEnd = 3, MaxNewDownloads = 1 });
        var channel = await AddChannelAsync();
        var runner = Returning(Ids);
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, runner);
        await service.SetChannelDownloadProfileAsync(channel.Id, profile.Id);

        var result = await service.CheckChannelForNewVideosWithDetailsAsync(channel.Id);

        YtDlpArgs.Values(runner.FetchCalls.Last().Options!, "--playlist-end").Should().Equal("3");
        result.NewVideos.Should().ContainSingle();
    }

    [Fact]
    public async Task PlaylistCheck_UsesItsRange_InEveryKindOfCheck()
    {
        var playlist = await _playlists.AddAsync(new Playlist
        {
            Url = "https://www.youtube.com/playlist?list=range",
            Name = "Range",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });
        var runner = Returning(Ids);
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, runner);
        await service.SetPlaylistPlaylistRangeAsync(playlist.Id, PlaylistRange.Of(3, null, 1));

        (await service.CheckPlaylistForNewVideosAsync(playlist.Id)).Should().ContainSingle();
        (await service.CheckPlaylistForNewVideosWithDetailsAsync(playlist.Id)).NewVideos.Should().ContainSingle();
        (await service.CheckPlaylistForNewVideosStreamingAsync(playlist.Id, _ => { })).NewVideos.Should().ContainSingle();

        runner.FetchCalls.Should().HaveCount(3).And.OnlyContain(call =>
            YtDlpArgs.Values(call.Options!, "--playlist-start").SequenceEqual(new[] { "3" }) &&
            YtDlpArgs.Values(call.Options!, "--playlist-end").Count == 0);
    }

    [Fact]
    public async Task SetRange_RefusesAnEndBeforeTheStart_AndKeepsTheOldRange()
    {
        var channel = await AddChannelAsync();
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, Returning(Ids));
        await service.SetChannelPlaylistRangeAsync(channel.Id, PlaylistRange.Of(1, 10, null));

        var refused = () => service.SetChannelPlaylistRangeAsync(channel.Id, PlaylistRange.Of(10, 2, null));

        await refused.Should().ThrowAsync<ArgumentException>().WithMessage("The last item comes before the first one.*");
        PlaylistRange.Of((await _channels.GetByIdAsync(channel.Id))!).Should().Be(PlaylistRange.Of(1, 10, null));
    }

    [Fact]
    public async Task SavingAChannelReadBeforehand_KeepsTheRangeSetMeanwhile()
    {
        var channel = await AddChannelAsync();
        var stale = (await _channels.GetByIdAsync(channel.Id))!;
        await _channels.SetPlaylistRangeAsync(channel.Id, PlaylistRange.Of(null, 25, 4));

        stale.Description = "Read before the range was set";
        await _channels.UpdateAsync(stale);

        PlaylistRange.Of((await _channels.GetByIdAsync(channel.Id))!).Should().Be(PlaylistRange.Of(null, 25, 4));
    }

    private static FakeYtDlpRunner Returning(string[] ids) => new()
    {
        FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
        {
            Title = "Range",
            Entries = ids.Select(id => new VideoData { ID = id, Title = $"Video {id}" }).ToArray()
        }))
    };

    private async Task<Channel> AddChannelAsync() => await _channels.AddAsync(new Channel
    {
        Url = "https://www.youtube.com/@range",
        Name = "Range",
        IsSubscribed = true,
        CreatedAt = DateTime.UtcNow
    });

    private async Task AddDownloadedAsync(string id) => await _videos.AddAsync(new Video
    {
        Url = $"https://www.youtube.com/watch?v={id}",
        Title = id,
        Status = DownloadStatus.Complete,
        CreatedAt = DateTime.UtcNow
    });

    private static async Task<string[]> CheckChannelAsync(SubscriptionService service, SubscriptionServiceTests.ChannelCheck check, int channelId) =>
        check switch
        {
            SubscriptionServiceTests.ChannelCheck.Background => (await service.CheckChannelForNewVideosAsync(channelId)).Select(v => v.Url).ToArray(),
            SubscriptionServiceTests.ChannelCheck.Details => (await service.CheckChannelForNewVideosWithDetailsAsync(channelId)).NewVideos.Select(v => v.Url).ToArray(),
            _ => (await service.CheckChannelForNewVideosStreamingAsync(channelId, _ => { })).NewVideos.Select(v => v.Url).ToArray()
        };
}
