using System;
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

namespace MakeItOffline.Tests.Services;

/// <summary>
/// A channel's Videos, Shorts and Live tabs and its playlists: listed with yt-dlp, then each chosen one added as its
/// own playlist subscription under the channel, with the channel's settings.
/// </summary>
public sealed class SubscriptionServiceChannelSourcesTests : IDisposable
{
    private const string ChannelUrl = "https://www.youtube.com/@music";
    private const string NoShorts = "ERROR: [youtube:tab] @music: This channel does not have a shorts tab";

    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly ChannelRepository _channels;
    private readonly PlaylistRepository _playlists;
    private readonly VideoRepository _videos;
    private readonly FakeYtDlpRunner _runner = new();
    private readonly SubscriptionService _service;

    public SubscriptionServiceChannelSourcesTests()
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
        _service = new SubscriptionService(_channels, _playlists, _videos,
            new AppSettings { YtDlpPath = "yt-dlp", FFmpegPath = "ffmpeg", DownloadFolder = "/tmp/downloads" }, _runner);
        _runner.FetchHandler = (url, _, _) => Task.FromResult(Answer(url));
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    /// <summary>The channel has Videos and Live, no Shorts, and two playlists.</summary>
    private static RunResult<VideoData> Answer(string url)
    {
        if (url.EndsWith("/shorts", StringComparison.Ordinal))
            return new RunResult<VideoData>(false, ["WARNING: [youtube:tab] retried", NoShorts], null!);
        if (url.EndsWith("/playlists", StringComparison.Ordinal))
        {
            return new RunResult<VideoData>(true, [], new VideoData
            {
                Title = "Music - Playlists",
                Entries =
                [
                    new VideoData { ID = "PLmix", Title = "Mix", Url = "https://www.youtube.com/playlist?list=PLmix" },
                    new VideoData { ID = "PLsets", Title = "Live sets" },
                    new VideoData { ID = "PLmix", Title = "Mix again" },
                    new VideoData { ID = "", Title = "No ID" }
                ]
            });
        }

        return new RunResult<VideoData>(true, [], new VideoData
        {
            Title = "Music - Tab",
            Entries = [new VideoData { ID = "aaaaaaaaaaa", Title = "A video" }]
        });
    }

    private async Task<Channel> SeedChannelAsync(string url = ChannelUrl) =>
        await _channels.AddAsync(new Channel { Url = url, Name = "Music", IsSubscribed = true, CreatedAt = DateTime.UtcNow });

    [Fact]
    public async Task List_ShouldOfferTheTabsThatExistAndThePlaylists_AndSayWhichTabIsMissing()
    {
        var channel = await SeedChannelAsync();

        var listing = await _service.ListChannelSourcesAsync(channel.Id, ChannelSourceKinds.All);

        listing.Sources.Select(s => (s.Kind, s.Url, s.Title)).Should().Equal(
            (ChannelSourceKind.Videos, "https://www.youtube.com/@music/videos", "Videos"),
            (ChannelSourceKind.Streams, "https://www.youtube.com/@music/streams", "Live"),
            (ChannelSourceKind.Playlist, "https://www.youtube.com/playlist?list=PLmix", "Mix"),
            (ChannelSourceKind.Playlist, "https://www.youtube.com/playlist?list=PLsets", "Live sets"));
        listing.Sources.Where(s => s.Kind == ChannelSourceKind.Playlist).Select(s => s.PlaylistId).Should().Equal("PLmix", "PLsets");
        listing.Sources.Should().OnlyContain(s => !s.AlreadyAdded);
        listing.Problems.Should().ContainSingle().Which.Should().Be("Shorts: " + NoShorts,
            "a missing tab is shown on its own, with yt-dlp's error and without the warning before it");
        _runner.FetchCalls.Should().OnlyContain(c => c.Options != null && c.Options.FlatPlaylist, "a listing only needs the entries");
    }

    [Fact]
    public async Task List_ShouldOnlyFetchWhatWasAskedFor()
    {
        var channel = await SeedChannelAsync();

        var listing = await _service.ListChannelSourcesAsync(channel.Id, ChannelSourceKinds.Shorts | ChannelSourceKinds.Playlists);

        // youtube-dl knows no 1:N
        _runner.FetchCalls.Should().NotBeEmpty()
            .And.OnlyContain(call => YtDlpArgs.Values(call.Options!, "--playlist-items").Single().StartsWith("1-"));

        _runner.FetchCalls.Select(c => c.Url).Should().BeEquivalentTo(
            "https://www.youtube.com/@music/shorts", "https://www.youtube.com/@music/playlists");
        listing.Sources.Should().OnlyContain(s => s.Kind == ChannelSourceKind.Playlist);
    }

    [Fact]
    public async Task List_ShouldMarkWhatIsAlreadySubscribed()
    {
        var channel = await SeedChannelAsync();
        await _playlists.AddAsync(new Playlist { Url = "http://youtube.com/@Music/streams/", Name = "Music - Live", IsSubscribed = true, CreatedAt = DateTime.UtcNow });
        await _playlists.AddAsync(new Playlist { Url = "https://www.youtube.com/watch?v=x&list=PLmix", PlaylistId = "PLmix", Name = "Mix", IsSubscribed = true, CreatedAt = DateTime.UtcNow });
        await _playlists.AddAsync(new Playlist { Url = "https://www.youtube.com/playlist?list=PLsets", Name = "Live sets", IsSubscribed = false, CreatedAt = DateTime.UtcNow });

        var listing = await _service.ListChannelSourcesAsync(channel.Id, ChannelSourceKinds.All);

        listing.Sources.Where(s => s.AlreadyAdded).Select(s => s.Title).Should().BeEquivalentTo("Live", "Mix");
        listing.Sources.Where(s => s.AlreadyAdded).Should().OnlyContain(s => !s.IsChosen);
    }

    [Fact]
    public async Task List_WhenThePlaylistsCannotBeRead_ShouldStillOfferTheTabs()
    {
        var channel = await SeedChannelAsync();
        _runner.FetchHandler = (url, _, _) => Task.FromResult(url.EndsWith("/playlists", StringComparison.Ordinal)
            ? new RunResult<VideoData>(false, ["ERROR: [youtube:tab] HTTP Error 404"], null!)
            : Answer(url));

        var listing = await _service.ListChannelSourcesAsync(channel.Id, ChannelSourceKinds.All);

        listing.Sources.Select(s => s.Kind).Should().Equal(ChannelSourceKind.Videos, ChannelSourceKind.Streams);
        listing.Problems.Should().Contain("Playlists: ERROR: [youtube:tab] HTTP Error 404");
    }

    [Fact]
    public async Task List_WithNoPlaylists_ShouldSaySo()
    {
        var channel = await SeedChannelAsync();
        _runner.FetchHandler = (url, _, _) => Task.FromResult(url.EndsWith("/playlists", StringComparison.Ordinal)
            ? new RunResult<VideoData>(true, [], new VideoData { Title = "None", Entries = [] })
            : Answer(url));

        var listing = await _service.ListChannelSourcesAsync(channel.Id, ChannelSourceKinds.Playlists);

        listing.Sources.Should().BeEmpty();
        listing.Problems.Should().Equal("Playlists: This channel has no public playlists.");
    }

    [Fact]
    public async Task List_ForAChannelThatIsNotOnYouTube_ShouldExplainAndFetchNothing()
    {
        var channel = await SeedChannelAsync("https://vimeo.com/someone");

        var listing = await _service.ListChannelSourcesAsync(channel.Id, ChannelSourceKinds.All);

        listing.Sources.Should().BeEmpty();
        listing.Problems.Should().ContainSingle().Which.Should().Contain("YouTube");
        _runner.FetchCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task List_ForAnUnknownChannel_ShouldThrow()
    {
        var act = () => _service.ListChannelSourcesAsync(404, ChannelSourceKinds.All);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task Add_ShouldMakeEachChosenOneAPlaylistUnderTheChannelWithTheChannelsSettings()
    {
        var folder = _context.Folders.Add(new Folder { Name = "Music folder" }).Entity;
        await _context.SaveChangesAsync();
        var channel = await SeedChannelAsync();
        channel.AutoDownload = true;
        channel.VpnRoute = "Direct";
        channel.DownloadFolder = "/media/music";
        channel.LibraryFolderId = folder.Id;
        channel.DontDownload = true;
        channel.AlwaysSimulate = true;
        await _channels.UpdateAsync(channel);
        var listing = await _service.ListChannelSourcesAsync(channel.Id, ChannelSourceKinds.All);

        var result = await _service.AddChannelSourcesAsync(channel.Id, listing.Sources.Where(s => s.Kind != ChannelSourceKind.Videos).ToList());

        result.Added.Should().Equal("Live", "Mix", "Live sets");
        result.AlreadyAdded.Should().BeEmpty();
        result.Failed.Should().BeEmpty();
        var saved = await _context.Playlists.AsNoTracking().OrderBy(p => p.Id).ToListAsync();
        saved.Select(p => p.Name).Should().Equal("Music - Live", "Mix", "Live sets");
        saved.Select(p => p.PlaylistId).Should().Equal(null, "PLmix", "PLsets");
        saved.Should().OnlyContain(p => p.ChannelId == channel.Id && p.IsSubscribed && p.AutoDownload && p.VpnRoute == "Direct" &&
            p.DownloadFolder == "/media/music" && p.LibraryFolderId == folder.Id && p.DontDownload && !p.AlwaysSimulate && !p.DontCheck,
            "the channel's Always simulate is looked up, never copied");
    }

    [Fact]
    public async Task Add_ShouldGiveThePlaylistsTheChannelsDontAddVideos()
    {
        var channel = await SeedChannelAsync();
        channel.DontAddVideos = true;
        await _channels.UpdateAsync(channel);
        var listing = await _service.ListChannelSourcesAsync(channel.Id, ChannelSourceKinds.Playlists);

        await _service.AddChannelSourcesAsync(channel.Id, listing.Sources);

        (await _context.Playlists.AsNoTracking().ToListAsync()).Should().NotBeEmpty().And.OnlyContain(p => p.DontAddVideos);
    }

    [Fact]
    public async Task Add_ShouldSkipWhatIsSubscribedAndSubscribeAgainWhatWasNot()
    {
        var channel = await SeedChannelAsync();
        var listing = await _service.ListChannelSourcesAsync(channel.Id, ChannelSourceKinds.Playlists);
        await _service.AddChannelSourcesAsync(channel.Id, listing.Sources);
        var sets = await _context.Playlists.AsNoTracking().SingleAsync(p => p.PlaylistId == "PLsets");
        await _service.UnsubscribeFromPlaylistAsync(sets.Id);

        var again = await _service.AddChannelSourcesAsync(channel.Id, listing.Sources);

        again.Added.Should().Equal("Live sets");
        again.AlreadyAdded.Should().Equal("Mix");
        (await _context.Playlists.CountAsync()).Should().Be(2, "no duplicate rows");
        (await _context.Playlists.AsNoTracking().SingleAsync(p => p.Id == sets.Id)).IsSubscribed.Should().BeTrue();
        again.Summary.Should().Be("1 added, 1 already subscribed");
    }

    [Fact]
    public async Task Add_ShouldReportAFailureWithoutStoppingTheRest()
    {
        var channel = await SeedChannelAsync();
        var sources = new[]
        {
            new ChannelSource(ChannelSourceKind.Playlist, "Broken", "not a web address", "PLbroken"),
            new ChannelSource(ChannelSourceKind.Shorts, "Shorts", "https://www.youtube.com/@music/shorts", null)
        };

        var result = await _service.AddChannelSourcesAsync(channel.Id, sources);

        result.Added.Should().Equal("Shorts");
        result.Failed.Should().ContainSingle().Which.Should().StartWith("Broken: ");
        result.Summary.Should().Be("1 added, 1 failed");
        result.Details.Should().Contain("Added: Shorts").And.Contain("Failed: Broken: ");
    }

    [Fact]
    public async Task AVideoInTheChannelAndInItsShortsTab_ShouldBeOneLibraryItem()
    {
        var channel = await SeedChannelAsync();
        await _service.AddChannelSourcesAsync(channel.Id,
            [new ChannelSource(ChannelSourceKind.Shorts, "Shorts", "https://www.youtube.com/@music/shorts", null)]);
        var shorts = await _context.Playlists.AsNoTracking().SingleAsync();
        _runner.FetchHandler = (url, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
        {
            Title = "Music",
            Entries = url.EndsWith("/shorts", StringComparison.Ordinal)
                ? [new VideoData { ID = "shared00001", Title = "Shared" }, new VideoData { ID = "shortonly01", Title = "Short" }]
                : [new VideoData { ID = "shared00001", Title = "Shared" }]
        }));

        await _service.CheckChannelForNewVideosAsync(channel.Id);
        await _service.CheckPlaylistForNewVideosAsync(shorts.Id);
        await _service.CheckPlaylistForNewVideosAsync(shorts.Id);

        var videos = await _context.Videos.AsNoTracking().ToListAsync();
        videos.Should().HaveCount(2, "the video found in both is one item");
        videos.Should().OnlyContain(v => v.ChannelId == channel.Id, "a video found in the tab belongs to the channel");
        (await _context.PlaylistVideos.CountAsync(pv => pv.PlaylistId == shorts.Id)).Should().Be(2);
    }
}
