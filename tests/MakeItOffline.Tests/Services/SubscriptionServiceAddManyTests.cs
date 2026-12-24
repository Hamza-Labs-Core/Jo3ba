using System;
using System.Collections.Concurrent;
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
using MakeItOffline.Avalonia.Models.Import;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Import;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Adding many channels and playlists at once (an import or several pasted addresses), merging into the
/// channels already in the library instead of adding them twice.
/// </summary>
public sealed class SubscriptionServiceAddManyTests : IDisposable
{
    private const string IdA = "UCaaaaaaaaaaaaaaaaaaaaaa";
    private const string IdB = "UCbbbbbbbbbbbbbbbbbbbbbb";

    // A file, because two detail fetches save at once and one in-memory connection cannot be shared between threads
    private readonly string _database = Path.Combine(Path.GetTempPath(), $"add-many-{Guid.NewGuid():N}.db");
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _factory;
    private readonly ChannelRepository _channels;
    private readonly PlaylistRepository _playlists;
    private readonly FakeYtDlpRunner _runner = new();
    private readonly FakeOperationLog _log = new();
    private readonly SubscriptionService _service;

    public SubscriptionServiceAddManyTests()
    {
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite($"Data Source={_database};Pooling=False").Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        _channels = new ChannelRepository(_factory);
        _playlists = new PlaylistRepository(_factory);
        _service = new SubscriptionService(_channels, _playlists, new VideoRepository(_factory),
            new AppSettings { YtDlpPath = "yt-dlp", FFmpegPath = "ffmpeg", DownloadFolder = "/tmp/downloads" }, _runner)
        {
            OperationLogFactory = title =>
            {
                _log.Title = title;
                return _log;
            }
        };
    }

    public void Dispose()
    {
        _context.Dispose();
        try
        {
            File.Delete(_database);
        }
        catch (IOException)
        {
            // A detail fetch that the test did not wait for still uses it; the temp folder is cleaned by the system
        }
    }

    private static SubscriptionCandidate Channel(string id, string? title = null) =>
        new(SubscriptionKind.Channel, SubscriptionUrls.ChannelUrl(id), id, title);

    private static SubscriptionCandidate Url(string url) => SubscriptionListParserFrom(url);

    private static SubscriptionCandidate SubscriptionListParserFrom(string url) =>
        MakeItOffline.Avalonia.Services.Import.SubscriptionListParser.FromUrls([url]).Single();

    private async Task<Channel> SeedChannelAsync(string url, string name, string? channelId = null, bool subscribed = true,
        string? extraUrls = null, string? folder = null, string? route = null)
    {
        return await _channels.AddAsync(new Channel
        {
            Url = url,
            Name = name,
            ChannelId = channelId,
            IsSubscribed = subscribed,
            ExtraUrls = extraUrls,
            DownloadFolder = folder,
            VpnRoute = route,
            CreatedAt = DateTime.UtcNow
        });
    }

    [Fact]
    public async Task NewChannel_ShouldGetItsTitleAndIdAndNoFolderYet()
    {
        var result = await _service.AddManyAsync([Channel(IdA, "Imported Name")], autoDownload: true, vpnRoute: null);

        var channel = await _context.Channels.AsNoTracking().SingleAsync();
        channel.Name.Should().Be("Imported Name", "the name from the file, not \"Loading...\"");
        channel.ChannelId.Should().Be(IdA);
        channel.Url.Should().Be(SubscriptionUrls.ChannelUrl(IdA));
        channel.DownloadFolder.Should().BeNull("it gets its folder at its first download, like + Add");
        channel.IsSubscribed.Should().BeTrue();
        channel.AutoDownload.Should().BeTrue();
        result.Added.Should().Be(1);
        result.AddedChannelIds.Should().Equal(channel.Id);
        result.Lines.Single().Outcome.Should().Be(AddOutcome.Added);
    }

    [Fact]
    public async Task EachLine_ShouldGetItsOwnTypeNameAndLibraryFolder()
    {
        var folder = new Folder { Name = "Music" };
        _context.Folders.Add(folder);
        await _context.SaveChangesAsync();
        await SeedChannelAsync("https://www.youtube.com/@back", "Back", subscribed: false);

        var result = await _service.AddManyAsync(
        [
            SubscriptionListParser.FromLine("https://www.youtube.com/@a", SubscriptionKind.Channel, "My A", folder.Id),
            SubscriptionListParser.FromLine("https://example.com/list-of-b", SubscriptionKind.Playlist, "My B", folder.Id),
            SubscriptionListParser.FromLine("https://www.youtube.com/@plain", SubscriptionKind.Channel, null, null),
            SubscriptionListParser.FromLine("https://www.youtube.com/@back", SubscriptionKind.Channel, "Mine again", folder.Id)
        ], false, null);
        await result.MetadataFetch;

        result.Added.Should().Be(3);
        result.Details.Should().Contain("Added channel My A").And.Contain("Added playlist My B");
        var channels = await _context.Channels.AsNoTracking().ToDictionaryAsync(c => c.Url);
        channels["https://www.youtube.com/@a"].DisplayName.Should().Be("My A", "the name of the line is shown, also after the site's is fetched");
        channels["https://www.youtube.com/@a"].LibraryFolderId.Should().Be(folder.Id);
        channels["https://www.youtube.com/@plain"].CustomName.Should().BeNull();
        channels["https://www.youtube.com/@plain"].LibraryFolderId.Should().BeNull();
        channels["https://www.youtube.com/@back"].DisplayName.Should().Be("Mine again");
        channels["https://www.youtube.com/@back"].LibraryFolderId.Should().Be(folder.Id);
        var playlist = await _context.Playlists.AsNoTracking().SingleAsync();
        (playlist.Url, playlist.DisplayName, playlist.LibraryFolderId).Should().Be(("https://example.com/list-of-b", "My B", folder.Id));
    }

    [Fact]
    public async Task MatchByChannelId_WithAnotherAddress_ShouldAddTheAddressToTheExistingChannel()
    {
        var existing = await SeedChannelAsync("https://www.youtube.com/@handle", "Existing", IdA);

        var result = await _service.AddManyAsync([Channel(IdA, "Other title")], false, null);

        (await _context.Channels.CountAsync()).Should().Be(1, "no duplicate row");
        var channel = await _channels.GetByIdAsync(existing.Id);
        channel!.Url.Should().Be("https://www.youtube.com/@handle");
        channel.ExtraUrls.Should().Be(SubscriptionUrls.ChannelUrl(IdA));
        channel.Name.Should().Be("Existing");
        result.Merged.Should().Be(1);
        result.Lines.Single().Message.Should().Contain("Existing");
    }

    [Fact]
    public async Task MatchOnAnExtraAddress_ShouldChangeNothing()
    {
        await SeedChannelAsync("https://www.youtube.com/@handle", "Existing", extraUrls: "https://www.youtube.com/@second");

        var result = await _service.AddManyAsync([Url("http://youtube.com/@Second/")], false, null);

        var channel = await _context.Channels.AsNoTracking().SingleAsync();
        channel.ExtraUrls.Should().Be("https://www.youtube.com/@second");
        result.AlreadySubscribed.Should().Be(1);
    }

    [Fact]
    public async Task UnsubscribedChannel_ShouldBeSubscribedAgainKeepingItsFolderRouteAndAddresses()
    {
        var existing = await SeedChannelAsync("https://www.youtube.com/@old", "Old", IdB, subscribed: false,
            extraUrls: "https://www.youtube.com/@old/shorts", folder: "/library/Old", route: "West");

        var result = await _service.AddManyAsync([Channel(IdB)], autoDownload: true, vpnRoute: "East");

        var channel = await _channels.GetByIdAsync(existing.Id);
        channel!.IsSubscribed.Should().BeTrue();
        channel.AutoDownload.Should().BeTrue();
        channel.DownloadFolder.Should().Be("/library/Old");
        channel.VpnRoute.Should().Be("West");
        channel.AllUrls.Should().Equal("https://www.youtube.com/@old", "https://www.youtube.com/@old/shorts", SubscriptionUrls.ChannelUrl(IdB));
        result.Resubscribed.Should().Be(1);
    }

    [Fact]
    public async Task ExistingPlaylist_ShouldBeSkipped()
    {
        await _playlists.AddAsync(new Playlist
        {
            Url = "https://www.youtube.com/playlist?list=PLkeep",
            Name = "Kept",
            PlaylistId = "PLkeep",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });

        var result = await _service.AddManyAsync(
            [Url("https://www.youtube.com/watch?v=abcdefghijk&list=PLkeep"), Url("https://www.youtube.com/playlist?list=PLnew")], false, null);

        (await _context.Playlists.CountAsync()).Should().Be(2);
        result.AlreadySubscribed.Should().Be(1);
        result.Added.Should().Be(1);
        (await _context.Playlists.SingleAsync(p => p.PlaylistId == "PLnew")).DownloadFolder.Should().BeNull();
    }

    [Fact]
    public async Task InvalidAddress_ShouldBeReportedNotThrown()
    {
        var result = await _service.AddManyAsync([Url("not a url"), Url("https://www.youtube.com/@fine")], false, null);

        result.Failed.Should().Be(1);
        result.Added.Should().Be(1);
        result.Lines[0].Outcome.Should().Be(AddOutcome.Invalid);
        result.Lines[0].Message.Should().Contain("not a url");
        result.Summary.Should().Be("1 added, 1 not a valid URL");
    }

    [Fact]
    public async Task SameNameWithoutAnyMatch_ShouldAddButWarnOfAPossibleDuplicate()
    {
        await SeedChannelAsync("https://www.youtube.com/@twin", "Twin Name");

        var result = await _service.AddManyAsync([Channel(IdA, "twin name")], false, null);

        (await _context.Channels.CountAsync()).Should().Be(2, "a name alone never merges");
        result.Lines.Single().Message.Should().Contain("possible duplicate").And.Contain("Twin Name");
    }

    [Fact]
    public async Task Cancelling_ShouldKeepWhatWasAlreadyAdded()
    {
        using var cancel = new CancellationTokenSource();
        var progress = new SynchronousProgress<int>(done =>
        {
            if (done == 3)
                cancel.Cancel();
        });
        var candidates = Enumerable.Range(0, 10).Select(i => Url($"https://www.youtube.com/@many{i}")).ToList();

        var result = await _service.AddManyAsync(candidates, false, null, progress, cancel.Token);

        result.WasCancelled.Should().BeTrue();
        result.Added.Should().Be(3);
        (await _context.Channels.CountAsync()).Should().Be(3);
        result.Summary.Should().EndWith("(stopped)");
    }

    [Fact]
    public async Task ManyChannels_ShouldBeSavedInBatches()
    {
        var candidates = Enumerable.Range(0, 120).Select(i => Url($"https://www.youtube.com/@batch{i}")).ToList();

        var result = await _service.AddManyAsync(candidates, false, null);

        result.Added.Should().Be(120);
        (await _context.Channels.CountAsync()).Should().Be(120);
    }

    [Fact]
    public async Task SameChannelTwiceInOneList_ShouldBeAddedOnce()
    {
        var result = await _service.AddManyAsync([Url("https://www.youtube.com/@twice"), Url("https://www.youtube.com/@twice/")], false, null);

        (await _context.Channels.CountAsync()).Should().Be(1);
        result.Added.Should().Be(1);
        result.AlreadySubscribed.Should().Be(1);
    }

    [Fact]
    public async Task MatchMany_ShouldTellWhatAddingWouldDo()
    {
        await SeedChannelAsync("https://www.youtube.com/@handle", "Existing", IdA);
        await SeedChannelAsync("https://www.youtube.com/@gone", "Gone", subscribed: false);
        await SeedChannelAsync("https://www.youtube.com/@here", "Here");

        var matches = await _service.MatchManyAsync([
            Channel(IdA), Url("https://www.youtube.com/@gone"), Url("https://www.youtube.com/@here"), Url("https://www.youtube.com/@new"), Url("bad")
        ]);

        matches.Select(m => (m.State, m.ExistingName)).Should().Equal(
            (MatchState.Merge, "Existing"),
            (MatchState.Resubscribe, "Gone"),
            (MatchState.AlreadySubscribed, "Here"),
            (MatchState.New, null),
            (MatchState.Invalid, null));
        (await _context.Channels.CountAsync()).Should().Be(3, "matching changes nothing");
    }

    [Fact]
    public async Task NewChannels_ShouldFetchTheirDetailsAtMostTwoAtATime()
    {
        var running = 0;
        var started = 0;
        var most = 0;
        var gate = new SemaphoreSlim(0);
        _runner.FetchHandler = async (url, _, _) =>
        {
            Interlocked.Increment(ref started);
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref most, now);
            await gate.WaitAsync();
            Interlocked.Decrement(ref running);
            return new RunResult<VideoData>(true, [], new VideoData { Title = "Real " + url.Split('@').Last(), ChannelID = "UC" + url.Split('@').Last().PadRight(22, 'x') });
        };
        var candidates = Enumerable.Range(0, 6).Select(i => Url($"https://www.youtube.com/@meta{i}")).ToList();

        var result = await _service.AddManyAsync(candidates, false, null);
        for (var i = 0; i < 6; i++)
        {
            // "Running" alone is not enough: right after a release it still counts the released fetch until it returns.
            // A new fetch starts only after a released one returned, so the started count tells they all did.
            var expected = Math.Min(MetadataFetchQueue.MaxParallel, 6 - i);
            var startedBy = Math.Min(i + MetadataFetchQueue.MaxParallel, 6);
            await WaitUntilAsync(() => Volatile.Read(ref started) == startedBy && Volatile.Read(ref running) == expected);
            gate.Release();
        }
        await result.MetadataFetch;

        most.Should().Be(MetadataFetchQueue.MaxParallel);
        (await _context.Channels.AsNoTracking().Select(c => c.Name).ToListAsync()).Should().OnlyContain(n => n.StartsWith("Real "));
        _log.Title.Should().Be("Fetch details of 6 channel(s) and playlist(s)");
        _log.Finished.Should().BeTrue();
        _log.Lines.Should().HaveCount(6);
    }

    [Fact]
    public async Task ImportedChannel_ShouldGetItsFolderAtFirstDownloadLikeOneAddedWithAdd()
    {
        var root = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "AddMany", Guid.NewGuid().ToString("N"));
        await SeedChannelAsync("https://www.youtube.com/@library", "Library channel", folder: Path.Combine(root, "Library channel"));
        _runner.FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(false, ["ERROR: offline"], null!));
        var added = (await _service.AddManyAsync([Channel(IdA, "Imported")], false, null)).AddedChannelIds.Single();
        var subscribed = await _service.SubscribeToChannelAsync("https://www.youtube.com/@plus", false, null);
        var videos = new VideoRepository(_factory);

        var importedFolder = await videos.GetChannelFolderAsync(added, "/tmp/downloads");
        var plusFolder = await videos.GetChannelFolderAsync(subscribed.Id, "/tmp/downloads");

        importedFolder.Should().Be(LibraryFolderRepair.ChannelFolderInLibrary(root, "Imported"));
        plusFolder.Should().Be(LibraryFolderRepair.ChannelFolderInLibrary(root, subscribed.Name));
        Path.GetDirectoryName(importedFolder).Should().Be(Path.GetDirectoryName(plusFolder));
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
        {
        }
    }

    private static Task WaitUntilAsync(Func<bool> condition) => TestWait.UntilAsync(condition);

    private sealed class FakeOperationLog : IOperationLog
    {
        public string? Title { get; set; }
        public ConcurrentQueue<string> Lines { get; } = new();
        public bool Finished { get; private set; }

        public void Line(string text) => Lines.Enqueue(text);
        public void Progress(int done, int total) { }
        public void Finish(bool success, string summary) => Finished = true;
    }
}
