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
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using QueuePriority = MakeItOffline.Avalonia.Models.DownloadPriority;
using SavedStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// "Don't add videos to the library" (Tartube's dl_no_db_flag) of a channel, playlist or library folder: downloads go
/// to disk, no library rows are made.
/// </summary>
public sealed class UnlistedDownloadsTests : IDisposable
{
    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly TestDbContextFactory _factory;
    private readonly ChannelRepository _channels;
    private readonly PlaylistRepository _playlists;
    private readonly VideoRepository _videos;
    private readonly FolderRepository _folders;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "Unlisted", Guid.NewGuid().ToString("N"));
    private readonly AppSettings _settings;
    private readonly FakeYtDlpRunner _runner = new();
    private List<VideoData> _list = [Entry("aaaaaaaaaaa"), Entry("bbbbbbbbbbb")];

    public UnlistedDownloadsTests()
    {
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        _channels = new ChannelRepository(_factory);
        _playlists = new PlaylistRepository(_factory);
        _videos = new VideoRepository(_factory);
        _folders = new FolderRepository(_factory);
        Directory.CreateDirectory(_folder);
        _settings = new AppSettings { YtDlpPath = "yt-dlp", FFmpegPath = "ffmpeg", DownloadFolder = _folder };
        _runner.FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [],
            new VideoData { Title = "Source", Entries = _list.ToArray() }));
    }

    public void Dispose()
    {
        _connection.Dispose();
        Directory.Delete(_folder, true);
    }

    private static VideoData Entry(string id) => new() { ID = id, Title = "Title " + id };

    private static string Url(string id) => "https://www.youtube.com/watch?v=" + id;

    private SubscriptionService Service() => new(_channels, _playlists, _videos, _settings, _runner, folderRepository: _folders);

    private async Task<int> AddAsync(bool channel, bool on = true, Action<Channel>? change = null, int? folderId = null)
    {
        if (!channel)
        {
            return (await _playlists.AddAsync(new Playlist
            {
                Url = "https://www.youtube.com/playlist?list=PLone",
                Name = "List",
                IsSubscribed = true,
                AutoDownload = true,
                DontAddVideos = on,
                LibraryFolderId = folderId
            })).Id;
        }

        var row = new Channel { Url = "https://www.youtube.com/@one/videos", Name = "One", IsSubscribed = true, AutoDownload = true, DontAddVideos = on, LibraryFolderId = folderId };
        change?.Invoke(row);
        return (await _channels.AddAsync(row)).Id;
    }

    private async Task<int> CountVideosAsync() => await _factory.CreateDbContext().Videos.CountAsync();

    // ===== The switch =====

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Switch_AndTheOthers_ShouldTurnEachOtherOff(bool channel)
    {
        var id = await AddAsync(channel, on: false);
        var service = Service();
        async Task<(bool, bool, bool, bool)> SavedAsync() => channel
            ? await _channels.GetByIdAsync(id) is { } c ? (c.DontCheck, c.DontDownload, c.AlwaysSimulate, c.DontAddVideos) : default
            : await _playlists.GetByIdAsync(id) is { } p ? (p.DontCheck, p.DontDownload, p.AlwaysSimulate, p.DontAddVideos) : default;
        Task Switches(bool check, bool download) => channel ? service.SetChannelSwitchesAsync(id, check, download) : service.SetPlaylistSwitchesAsync(id, check, download);
        Task Simulate(bool on) => channel ? service.SetChannelAlwaysSimulateAsync(id, on) : service.SetPlaylistAlwaysSimulateAsync(id, on);
        Task DontAdd(bool on) => channel ? service.SetChannelDontAddVideosAsync(id, on) : service.SetPlaylistDontAddVideosAsync(id, on);

        await Switches(true, true);
        await Simulate(true);
        await DontAdd(true);
        (await SavedAsync()).Should().Be((false, false, false, true));

        await Switches(false, false);
        (await SavedAsync()).Should().Be((false, false, false, true), "turning nothing on changes nothing");
        await Switches(false, true);
        (await SavedAsync()).Should().Be((false, true, false, false));
        await DontAdd(true);
        await Simulate(true);
        (await SavedAsync()).Should().Be((false, false, true, false));
        await DontAdd(false);
        (await SavedAsync()).Should().Be((false, false, true, false), "turning it off leaves the others");
    }

    [Fact]
    public void ShownRow_ShouldTurnTheOthersOffToo()
    {
        var channel = new Channel { Url = "c", Name = "c", DontCheck = true, DontDownload = true, AlwaysSimulate = true };
        channel.DontAddVideos = true;
        channel.Should().BeEquivalentTo(new { DontCheck = false, DontDownload = false, AlwaysSimulate = false, DontAddVideos = true });
        channel.DontAddVideosMenuHeader.Should().Be("Add videos to the library again");
        channel.AlwaysSimulate = true;
        channel.DontAddVideos.Should().BeFalse();
    }

    [Fact]
    public async Task FolderOptions_ShouldSaveIt_AndTurnTheOthersOff()
    {
        var folder = await _folders.AddAsync(new Folder { Name = "Lectures", AlwaysSimulate = true });
        var editor = new LibraryDownloadOptionsViewModel(_factory, new TestLoggerService(), () => null);

        await editor.EditCommand.ExecuteAsync(new FolderViewModel(folder));
        editor.IsFolder.Should().BeTrue();
        editor.DontAddVideos = true;
        editor.AlwaysSimulate.Should().BeFalse();
        await editor.SaveCommand.ExecuteAsync(null);

        (await _factory.CreateDbContext().Folders.AsNoTracking().SingleAsync())
            .Should().BeEquivalentTo(new { AlwaysSimulate = false, DontAddVideos = true });
    }

    // ===== Listing =====

    public enum Kind { Background, Details, Streaming }

    [Theory]
    [InlineData(true, Kind.Background)]
    [InlineData(true, Kind.Details)]
    [InlineData(true, Kind.Streaming)]
    [InlineData(false, Kind.Background)]
    [InlineData(false, Kind.Details)]
    [InlineData(false, Kind.Streaming)]
    public async Task Listing_ShouldFindTheVideos_AndAddNone(bool channel, Kind kind)
    {
        var id = await AddAsync(channel);

        var found = await ListAsync(channel, kind, id);

        found.Select(v => v.Url).Should().Equal(Url("aaaaaaaaaaa"), Url("bbbbbbbbbbb"));
        found.Select(v => v.Unlisted).Should().Equal(
            new UnlistedSource(channel ? id : null, channel ? null : id, 1), new UnlistedSource(channel ? id : null, channel ? null : id, 2));
        (await CountVideosAsync()).Should().Be(0);
        (channel ? (await _channels.GetByIdAsync(id))!.LastChecked : (await _playlists.GetByIdAsync(id))!.LastChecked).Should().NotBeNull();
    }

    private async Task<List<Video>> ListAsync(bool channel, Kind kind, int id)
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

    [Fact]
    public async Task Listing_ShouldLeaveOutWhatWasDownloadedAndStreams_AndKeepLibraryVideosAsTheyAre()
    {
        var id = await AddAsync(true);
        await _videos.AddUnlistedDownloadAsync(Url("aaaaaaaaaaa"), new UnlistedSource(id, null));
        await _videos.AddAsync(new Video { Url = Url("bbbbbbbbbbb"), Title = "Known", ChannelId = id, Status = SavedStatus.Queued });
        await _videos.AddAsync(new Video { Url = Url("ccccccccccc"), Title = "Saved", ChannelId = id, Status = SavedStatus.Complete, FilePath = Path.Combine(_folder, "c.mp4") });
        _list = [Entry("aaaaaaaaaaa"), Entry("bbbbbbbbbbb"), Entry("ccccccccccc"), new VideoData { ID = "ddddddddddd", Title = "Live", LiveStatus = LiveStatus.IsUpcoming }, Entry("eeeeeeeeeee")];

        var found = await ListAsync(true, Kind.Streaming, id);

        found.Select(v => (v.Url, Unlisted: v.Unlisted != null)).Should().Equal((Url("bbbbbbbbbbb"), false), (Url("eeeeeeeeeee"), true));
        (await CountVideosAsync()).Should().Be(2);
    }

    [Fact]
    public async Task FolderSwitch_ShouldCountForWhatIsInItsSubfolders()
    {
        var top = await _folders.AddAsync(new Folder { Name = "Top", DontAddVideos = true });
        var sub = await _folders.AddAsync(new Folder { Name = "Sub", ParentFolderId = top.Id });
        var id = await AddAsync(false, on: false, folderId: sub.Id);

        (await Service().AddsNoVideosAsync(null, id)).Should().BeTrue();
        (await ListAsync(false, Kind.Streaming, id)).Should().HaveCount(2).And.OnlyContain(v => v.Unlisted != null);
        (await CountVideosAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Listing_InAFolderThatDownloadsNothing_ShouldNotEvenAskTheSite(bool simulate)
    {
        var folder = await _folders.AddAsync(new Folder { Name = "Top", AlwaysSimulate = simulate, DontDownload = !simulate });
        var id = await AddAsync(true, folderId: folder.Id);

        (await ListAsync(true, Kind.Streaming, id)).Should().BeEmpty();
        _runner.FetchCalls.Should().BeEmpty();
    }

    /// <summary>What the background check does.</summary>
    private static async Task<int> CheckAndQueueAsync(SubscriptionService service, AutoDownloadService auto) =>
        await auto.QueueVideosForAutoDownloadAsync(await service.CheckAllSubscriptionsForNewVideosAsync());

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Listing_ShouldStopAtTheLimitOfItsRun(bool channel)
    {
        var id = await AddAsync(channel);
        var run = new LimitedRun(new BatchLimits(MaxVideos: 1), downloads: false);
        var service = Service();

        var result = channel
            ? await service.CheckChannelForNewVideosStreamingAsync(id, _ => { }, run.CountFound, default)
            : await service.CheckPlaylistForNewVideosStreamingAsync(id, _ => { }, run.CountFound, default);

        result.NewVideos.Select(v => v.Url).Should().Equal(Url("aaaaaaaaaaa"));
        result.StoppedEarly.Should().BeTrue();
        run.Reached.Should().Be("1 videos");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Listing_InACheckOfAll_ShouldStopAtTheLimitOfItsRun(bool channel)
    {
        await AddAsync(channel);
        await using (var db = _factory.CreateDbContext())
        {
            await db.Channels.ExecuteUpdateAsync(u => u.SetProperty(c => c.AutoDownload, false));
            await db.Playlists.ExecuteUpdateAsync(u => u.SetProperty(p => p.AutoDownload, false));
        }

        // A rule that can download from it is why it is listed at all
        var rules = new DownloadRuleRepository(_factory);
        var rule = new DownloadRule { Name = "Rule", IsEnabled = true, ConditionsJson = "[]", ActionsJson = "{}" };
        rule.SetActions(new RuleAction { Effect = RuleEffect.Download });
        rule.SetConditions([new() { Type = RuleConditionType.TitleContains, Value = "bbb" }]);
        await rules.AddAsync(rule);
        _settings.BatchStopAfterVideos = 1;
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, _runner, folderRepository: _folders, ruleRepository: rules);

        (await service.CheckAllSubscriptionsForNewVideosAsync()).Select(v => v.Url).Should().Equal(Url("aaaaaaaaaaa"));
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 0)]
    public async Task BackgroundCheck_ShouldListItOnlyWhenItDownloads(bool autoDownload, int queued)
    {
        await AddAsync(true, change: c => (c.AutoDownload, c.VpnRoute) = (autoDownload, "Direct"));
        var queue = new Mock<IDownloadQueueManager>();
        var service = Service();

        (await CheckAndQueueAsync(service, new AutoDownloadService(service, queue.Object, _playlists))).Should().Be(queued);

        _runner.FetchCalls.Should().HaveCount(autoDownload ? 1 : 0);
        queue.Verify(q => q.AddToQueueAsync(It.IsAny<string>(), QueuePriority.Normal, "Direct", null, null, true, null,
            It.Is<DownloadChoices>(c => c.Unlisted != null)), Times.Exactly(queued));
        (await CountVideosAsync()).Should().Be(0);
    }

    [Fact]
    public async Task BackgroundCheck_OfAPlaylist_ShouldQueueAsOneBatchWithItsSource()
    {
        var id = await AddAsync(false);
        _settings.BatchStopAfterVideos = 5;
        IReadOnlyList<PendingDownload>? batch = null;
        var queue = new Mock<IDownloadQueueManager>();
        queue.Setup(q => q.AddBatchToQueueAsync(It.IsAny<IReadOnlyList<PendingDownload>>(), It.IsAny<BatchLimits>()))
            .Callback<IReadOnlyList<PendingDownload>, BatchLimits>((items, _) => batch = items)
            .ReturnsAsync(new DownloadBatch(BatchLimits.None, DateTime.UtcNow));

        var service = Service();
        await CheckAndQueueAsync(service, new AutoDownloadService(service, queue.Object, _playlists, settings: _settings));

        batch!.Select(b => b.Unlisted).Should().Equal(new UnlistedSource(null, id, 1), new UnlistedSource(null, id, 2));
    }

    // ===== Downloading =====

    private async Task<DownloadItem> DownloadAsync(UnlistedSource source, string id = "aaaaaaaaaaa")
    {
        _runner.FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData { ID = id, Title = "Site title", Extension = "mp4" }));
        _runner.DownloadHandler = (_, _, _, _, options) =>
        {
            var file = Path.Combine(Path.GetDirectoryName(options!.Output)!, id + ".mp4");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "video");
            return Task.FromResult(new RunResult<string>(true, [], file));
        };
        var item = new DownloadItem { Url = Url(id), VpnRoute = VpnRoutes.Direct, SkipLibrary = true, Unlisted = source };
        (await new DownloadService(_settings, _videos, new TestLoggerService(), null, _runner).DownloadVideoAsync(item)).Should().BeTrue(item.ErrorMessage);
        return item;
    }

    [Fact]
    public async Task Download_ShouldUseTheChannelsFolderProfileAndNames_AddNoRow_AndNotBeListedAgain()
    {
        var own = Path.Combine(_folder, "Own folder");
        await using (var db = _factory.CreateDbContext())
        {
            db.DownloadProfiles.Add(new DownloadProfile { Name = "Small", VideoQuality = "360p" });
            await db.SaveChangesAsync();
        }

        var profileId = (await _factory.CreateDbContext().DownloadProfiles.SingleAsync(p => p.Name == "Small")).Id;
        var id = await AddAsync(true, change: c => (c.DownloadFolder, c.DownloadProfileId, c.FileNames) =
            (own, profileId, new FileNameRules { Template = "%(id)s own name.%(ext)s" }.ToJson()));

        var item = await DownloadAsync(new UnlistedSource(id, null, 1));

        var output = _runner.DownloadCalls.Single().Options!.Output;
        Path.GetDirectoryName(output).Should().Be(own);
        output.Should().Contain("own name");
        _runner.DownloadCalls.Single().Options!.Format.Should().Contain("360");
        item.Source.Should().Contain("One");
        (await CountVideosAsync()).Should().Be(0);

        _runner.FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData { Entries = _list.ToArray() }));
        (await ListAsync(true, Kind.Streaming, id)).Select(v => v.Url).Should().Equal(Url("bbbbbbbbbbb"));
        await _channels.DeleteAsync(id);
        (await _factory.CreateDbContext().UnlistedDownloads.CountAsync()).Should().Be(0, "it goes with its channel");
    }

    [Fact]
    public async Task Download_OfAPlaylist_ShouldUseItsFolder()
    {
        var own = Path.Combine(_folder, "List folder");
        var id = await AddAsync(false);
        await _playlists.SetDownloadFolderAsync(id, own);

        await DownloadAsync(new UnlistedSource(null, id, 1));

        Path.GetDirectoryName(_runner.DownloadCalls.Single().Options!.Output).Should().Be(own);
        (await CountVideosAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Queue_ShouldRememberTheSourceAcrossARestart()
    {
        var id = await AddAsync(true);
        var source = new UnlistedSource(id, null, 4);
        async Task<DownloadQueueManager> OpenAsync()
        {
            var logger = new TestLoggerService();
            var queue = new DownloadQueueManager(new DownloadQueueRepository(_factory), new DownloadService(_settings, _videos, logger, null, _runner), logger,
                new DownloadThrottleService(_settings, logger), _settings)
            {
                AcquireTerminalAsync = _ => Task.FromResult<TerminalInstance?>(null)
            };
            await TestWait.ForAsync(queue.QueueLoaded);
            await queue.PauseAllAsync();
            return queue;
        }

        var first = await OpenAsync();
        await first.AddBatchToQueueAsync([new PendingDownload(Url("aaaaaaaaaaa"), null, null) { Unlisted = source }], BatchLimits.None);
        await first.AddToQueueAsync(Url("bbbbbbbbbbb"), QueuePriority.Normal, null, null, null, false, null, new DownloadChoices { Unlisted = source });
        await first.StopQueueAsync();
        var second = await OpenAsync();
        await second.StopQueueAsync();

        foreach (var items in new[] { first.QueueItems, second.QueueItems })
            items.Should().HaveCount(2).And.OnlyContain(i => i.SkipLibrary && i.Unlisted == source);
    }

    [Fact]
    public async Task Download_ShouldNotBeWrittenToTheArchive_SoTheLibraryCanHaveItOnceTheSwitchIsOff()
    {
        _settings.Download.UseDownloadArchive = true;
        _settings.Download.DownloadArchivePath = Path.Combine(_folder, "archive.txt");

        await DownloadAsync(new UnlistedSource(await AddAsync(true), null, 1));

        _runner.DownloadCalls.Should().ContainSingle().Which.Options!.ToString().Should().NotContain("--download-archive");
    }

    public enum RuleKind { AnySource, ThisSource, AnotherSource, Skips, Off }

    [Theory]
    [InlineData(true, RuleKind.AnySource, true)]
    [InlineData(true, RuleKind.ThisSource, true)]
    [InlineData(true, RuleKind.AnotherSource, false)]
    [InlineData(true, RuleKind.Skips, false)]
    [InlineData(true, RuleKind.Off, false)]
    [InlineData(false, RuleKind.ThisSource, true)]
    [InlineData(false, RuleKind.AnotherSource, false)]
    public async Task WithoutAutoDownload_ADownloadRuleShouldStillSeeItsVideos(bool channel, RuleKind kind, bool applies)
    {
        var id = await AddAsync(channel);
        await using (var db = _factory.CreateDbContext())
        {
            await db.Channels.ExecuteUpdateAsync(u => u.SetProperty(c => c.AutoDownload, false));
            await db.Playlists.ExecuteUpdateAsync(u => u.SetProperty(p => p.AutoDownload, false));
        }

        var rules = new DownloadRuleRepository(_factory);
        var rule = new DownloadRule { Name = "Rule", IsEnabled = kind != RuleKind.Off, ConditionsJson = "[]", ActionsJson = "{}" };
        rule.SetActions(new RuleAction { Effect = kind == RuleKind.Skips ? RuleEffect.Skip : RuleEffect.Download });
        List<RuleCondition> conditions = [new() { Type = RuleConditionType.TitleContains, Value = "bbb" }];
        if (kind is RuleKind.ThisSource or RuleKind.AnotherSource)
        {
            var source = kind == RuleKind.ThisSource ? id : id + 1;
            conditions.Add(new()
            {
                Type = RuleConditionType.ChannelIs,
                Value = System.Text.Json.JsonSerializer.Serialize(new RuleScope { ChannelIds = channel ? [source] : [], PlaylistIds = channel ? [] : [source] })
            });
        }

        rule.SetConditions(conditions);
        await rules.AddAsync(rule);
        var service = new SubscriptionService(_channels, _playlists, _videos, _settings, _runner, folderRepository: _folders, ruleRepository: rules);
        var queue = new Mock<IDownloadQueueManager>();

        var queued = await CheckAndQueueAsync(service, new AutoDownloadService(service, queue.Object, _playlists, new DownloadRuleService(rules, queue.Object)));

        queued.Should().Be(applies ? 1 : 0);
        _runner.FetchCalls.Should().HaveCount(applies ? 1 : 0);
        queue.Verify(q => q.AddToQueueAsync(Url("bbbbbbbbbbb"), It.IsAny<QueuePriority>(), It.IsAny<string?>(), null, null, true, null,
            It.Is<DownloadChoices>(c => c.Unlisted == new UnlistedSource(channel ? id : null, channel ? null : id, 2))), Times.Exactly(applies ? 1 : 0));
        (await service.RuleDownloadsFromAsync(channel ? id : null, channel ? null : id)).Should().Be(applies);
    }
}
