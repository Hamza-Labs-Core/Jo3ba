using System;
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
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using SavedStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;
using UiDownloadStatus = MakeItOffline.Avalonia.Models.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>"Always simulate" (Tartube's dl_sim_flag, SU15): a download only fetches the details and says so.</summary>
public sealed class AlwaysSimulateTests : IDisposable
{
    private const string Url = "https://www.youtube.com/watch?v=aaaaaaaaaaa";

    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly TestDbContextFactory _factory;
    private readonly MakeItOfflineDbContext _context;
    private readonly VideoRepository _videos;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "Simulate", Guid.NewGuid().ToString("N"));
    private readonly FakeYtDlpRunner _runner = new()
    {
        FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [],
            new VideoData { Title = "Title on the site", Uploader = "Someone", Duration = 61, ViewCount = 7 }))
    };

    public AlwaysSimulateTests()
    {
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        _videos = new VideoRepository(_factory);
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
        Directory.Delete(_folder, true);
    }

    private async Task<Video> SeedAsync(Action<Video>? change = null)
    {
        var video = new Video { Url = Url, Title = "Listed title", Status = SavedStatus.Queued };
        change?.Invoke(video);
        _context.Add(video);
        await _context.SaveChangesAsync();
        return video;
    }

    private AppSettings Settings() => new() { DownloadFolder = _folder };

    private DownloadService Service() => new(Settings(), _videos, new TestLoggerService(), null, _runner);

    private async Task<DownloadItem> DownloadAsync(DownloadItem? item = null)
    {
        item ??= new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct };
        await Service().DownloadVideoAsync(item);
        return item;
    }

    private Task<Video> SavedAsync() => _factory.CreateDbContext().Videos.AsNoTracking().SingleAsync();

    [Fact]
    public async Task Download_ShouldOnlyFetchTheDetails_AndSayWhy()
    {
        await SeedAsync(v => v.AlwaysSimulate = true);

        var item = await DownloadAsync();

        _runner.DownloadCalls.Should().BeEmpty();
        _runner.FetchCalls.Should().ContainSingle();
        item.CheckedOnly.Should().BeTrue();
        item.Status.Should().NotBe(UiDownloadStatus.Failed).And.NotBe(UiDownloadStatus.Complete);
        item.StatusText.Should().Be("Checked only");
        item.ProgressInfo.Should().Contain("Always simulate").And.Contain("this video").And.Contain("no file was downloaded");
        item.ErrorMessage.Should().BeEmpty();
        item.Title.Should().Be("Title on the site");
        var saved = await SavedAsync();
        saved.Title.Should().Be("Title on the site");
        saved.Uploader.Should().Be("Someone");
        saved.Duration.Should().Be(TimeSpan.FromSeconds(61));
        saved.Status.Should().Be(SavedStatus.Queued, "it still waits to be downloaded");
    }

    [Theory]
    [InlineData(ArchivePlace.OneFile, true, true)]
    [InlineData(ArchivePlace.BesideVideos, true, true)]
    [InlineData(ArchivePlace.OneFile, true, false)]
    [InlineData(ArchivePlace.OneFile, false, true)]
    public async Task ForceWriteArchive_ShouldListTheCheckedVideoOnce(ArchivePlace place, bool archiveOn, bool forced)
    {
        _runner.FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [],
            new VideoData { ID = "aaaaaaaaaaa", ExtractorKey = "Youtube", Title = "Title on the site" }));
        var channelFolder = Path.Combine(_folder, "Channel folder");
        await SeedAsync(v =>
        {
            v.AlwaysSimulate = true;
            v.DownloadProfile = new DownloadProfile { Name = "Listed", ForceWriteArchive = forced };
            v.Channel = new Channel { Url = "c", Name = "Channel", DownloadFolder = channelFolder };
        });
        var settings = Settings();
        settings.Download.UseDownloadArchive = archiveOn;
        settings.Download.ArchivePlace = place;
        settings.Download.DownloadArchivePath = Path.Combine(_folder, "archive", "one.txt");

        for (var run = 0; run < 2; run++)
        {
            var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct };
            await new DownloadService(settings, _videos, new TestLoggerService(), null, _runner).DownloadVideoAsync(item);
            item.CheckedOnly.Should().BeTrue();
        }

        var written = Directory.GetFiles(_folder, "*.txt", SearchOption.AllDirectories);
        if (!archiveOn || !forced)
        {
            written.Should().BeEmpty();
            return;
        }

        written.Should().Equal(place == ArchivePlace.OneFile ? settings.Download.DownloadArchivePath : Path.Combine(channelFolder, "ytdl-archive.txt"));
        (await File.ReadAllTextAsync(written[0])).Should().Be("youtube aaaaaaaaaaa\n");
    }

    [Fact]
    public async Task ADownloadedVideo_ShouldStayDownloaded()
    {
        var file = Path.Combine(_folder, "kept.mp4");
        await SeedAsync(v => (v.AlwaysSimulate, v.Status, v.FilePath) = (true, SavedStatus.Complete, file));

        await DownloadAsync();

        (await SavedAsync()).Should().BeEquivalentTo(new { Status = SavedStatus.Complete, FilePath = file });
    }

    [Fact]
    public async Task ATemporaryDownload_ShouldNotOnlyFetchTheDetails()
    {
        await SeedAsync(v => v.AlwaysSimulate = true);

        await DownloadAsync(new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct, IsTemporary = true, SaveFolder = _folder });

        _runner.DownloadCalls.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData(SavedStatus.Queued, false, TemporaryEntry.NotDownloaded)]
    [InlineData(SavedStatus.Failed, false, TemporaryEntry.NotDownloaded)]
    [InlineData(SavedStatus.Complete, true, TemporaryEntry.FileRemoved)]
    [InlineData(SavedStatus.Complete, false, TemporaryEntry.None)]
    public async Task ATemporaryDownload_ShouldRememberTheEntryItHad_AndLeaveTheArchiveAlone(SavedStatus status, bool fileRemoved, TemporaryEntry entry)
    {
        await SeedAsync(v => (v.Status, v.FileRemovedAt) = (status, fileRemoved ? DateTime.UtcNow : null));

        await DownloadAsync(new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct, IsTemporary = true, SaveFolder = _folder });

        (await SavedAsync()).Should().BeEquivalentTo(new { IsTemporary = true, TemporaryEntry = entry });
        _runner.DownloadCalls.Should().NotBeEmpty().And.OnlyContain(call => !call.Options!.ToString().Contains("--download-archive"));
    }

    [Fact]
    public async Task WhenTheDetailsCannotBeFetched_ShouldFailWithTheReason()
    {
        await SeedAsync(v => v.AlwaysSimulate = true);
        _runner.FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(false, ["ERROR: [youtube] aaaaaaaaaaa: Video unavailable"], null!));

        var item = await DownloadAsync();

        item.CheckedOnly.Should().BeFalse();
        item.Status.Should().Be(UiDownloadStatus.Failed);
        item.ErrorType.Should().Be(YtDlpErrorType.VideoUnavailable);
        item.ErrorMessage.Should().Contain("unavailable");
        _runner.DownloadCalls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("channel")]
    [InlineData("playlist")]
    [InlineData("folder of the video")]
    [InlineData("folder of the channel")]
    [InlineData("folder of the playlist")]
    [InlineData("channel the playlist belongs to")]
    public async Task TheSwitchOfAParent_ShouldCountWithoutBeingWrittenToTheVideo(string where)
    {
        var top = new Folder { Name = "On", AlwaysSimulate = where.StartsWith("folder") };
        var sub = new Folder { Name = "Sub", ParentFolder = top };
        _context.Add(sub);
        await _context.SaveChangesAsync();
        await SeedAsync(v =>
        {
            if (where == "folder of the video")
                v.FolderId = sub.Id;
            if (where.EndsWith("channel"))
                v.Channel = new Channel { Url = "c", Name = "On", AlwaysSimulate = where == "channel", LibraryFolderId = where == "channel" ? null : sub.Id };
            if (where.StartsWith("channel the"))
                v.PlaylistVideos.Add(new PlaylistVideo { Video = v, Playlist = new Playlist { Url = "t", Name = "Tab", Channel = new Channel { Url = "c", Name = "On", AlwaysSimulate = true } } });
            if (where.EndsWith("playlist"))
            {
                v.PlaylistVideos.Add(new PlaylistVideo { Video = v, Playlist = new Playlist { Url = "a", Name = "A" } });
                v.PlaylistVideos.Add(new PlaylistVideo { Video = v, Playlist = new Playlist { Url = "p", Name = "On", AlwaysSimulate = where == "playlist", LibraryFolderId = where == "playlist" ? null : sub.Id } });
            }
        });

        var item = await DownloadAsync();

        item.CheckedOnly.Should().BeTrue();
        item.ProgressInfo.Should().EndWith("is on for On.");
        (await SavedAsync()).AlwaysSimulate.Should().BeFalse();
    }

    [Fact]
    public async Task WithoutTheSwitch_OrOutsideItsReach_ShouldDownload()
    {
        // As in Tartube, these run on other downloaders that do not look at the switch
        var cases = new (bool On, DownloadItem Item)[]
        {
            (false, new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct }),
            (true, new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct, SkipLibrary = true, SaveFolder = _folder }),
            (true, new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct, DownloadSections = "*00:10-00:20" }),
            (true, new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct, IsLiveRecording = true })
        };
        var video = await SeedAsync();
        foreach (var (on, item) in cases)
        {
            video.AlwaysSimulate = on;
            await _context.Videos.ExecuteUpdateAsync(u => u.SetProperty(v => v.AlwaysSimulate, on));
            _runner.DownloadCalls.Clear();

            await DownloadAsync(item);

            item.CheckedOnly.Should().BeFalse();
            _runner.DownloadCalls.Should().NotBeEmpty();
        }
    }

    [Fact]
    public async Task ASwitchTurnedOffAfterQueueing_ShouldLetTheNextRunDownload()
    {
        await SeedAsync(v => v.AlwaysSimulate = true);
        var item = await DownloadAsync();
        await _context.Videos.ExecuteUpdateAsync(u => u.SetProperty(v => v.AlwaysSimulate, false));

        await DownloadAsync(item);

        item.CheckedOnly.Should().BeFalse();
        _runner.DownloadCalls.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Queue_ShouldEndItAsCheckedOnly_WithoutRetryOrCompletion()
    {
        await SeedAsync(v => v.AlwaysSimulate = true);
        var settings = Settings();
        var logger = new TestLoggerService();
        var queue = new DownloadQueueManager(new DownloadQueueRepository(_factory), Service(), logger,
            new DownloadThrottleService(settings, logger), settings)
        {
            AcquireTerminalAsync = title => Task.FromResult<TerminalInstance?>(new TerminalInstance { Title = title })
        };
        var ended = 0;
        queue.DownloadEnded += (_, _) => Interlocked.Increment(ref ended);
        try
        {
            await TestWait.ForAsync(queue.QueueLoaded);
            await queue.AddToQueueAsync(Url, Avalonia.Models.DownloadPriority.Normal, VpnRoutes.Direct);
            var item = queue.QueueItems.Single();
            await TestWait.UntilAsync(() => item.CompletedDate != null && item.Status == UiDownloadStatus.Cancelled && item.LatestAttempt?.Outcome != null);

            item.StatusText.Should().Be("Checked only");
            item.ProgressInfo.Should().Contain("Always simulate");
            item.Attempts.Should().ContainSingle();
            await TestWait.UntilAsync(() => ended == 1);
            await TestWait.UntilAsync(() => _factory.CreateDbContext().DownloadQueue.Single().CheckedOnlyReason != null);
            (await DownloadAndWatch.WaitForFileAsync(queue, Url)).Should().BeNull("nothing was downloaded");
            (await queue.GetStatisticsAsync()).Should().BeEquivalentTo(new { CompletedItems = 0, FailedItems = 0 });

            var reopened = new DownloadQueueManager(new DownloadQueueRepository(_factory), Service(), logger, new DownloadThrottleService(settings, logger), settings);
            await TestWait.ForAsync(reopened.QueueLoaded);
            reopened.QueueItems.Single().Should().BeEquivalentTo(new { item.StatusText, item.ProgressInfo });

            await _context.Videos.ExecuteUpdateAsync(u => u.SetProperty(v => v.AlwaysSimulate, false));
            await queue.PauseAllAsync();
            await queue.AddToQueueAsync(Url, Avalonia.Models.DownloadPriority.Normal, VpnRoutes.Direct);
            queue.QueueItems.Should().HaveCount(2, "a row that only checked does not keep the video from being queued again");
        }
        finally
        {
            await queue.ClearAllAsync();
        }
    }

    // ===== Add multiple URLs: into a library folder (DL1) =====

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task ALibraryFolder_ShouldGetTheVideo_AndItsProfileAndSwitchCount(bool checkOnly, bool alwaysSimulate)
    {
        var profile = new DownloadProfile { Name = "Of the folder", FormatString = "18" };
        var folder = new Folder { Name = "Jazz", ParentFolder = new Folder { Name = "Music", DownloadProfile = profile, AlwaysSimulate = alwaysSimulate } };
        _context.Add(folder);
        await _context.SaveChangesAsync();
        _runner.DownloadHandler = (_, _, _, _, _) =>
        {
            var path = Path.Combine(_folder, "Video.mp4");
            File.WriteAllBytes(path, new byte[16]);
            return Task.FromResult(new RunResult<string>(true, [], path));
        };

        var item = await DownloadAsync(new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct, CheckOnly = checkOnly, LibraryFolderId = folder.Id });

        var only = checkOnly || alwaysSimulate;
        _runner.DownloadCalls.Should().HaveCount(only ? 0 : 1);
        item.CheckedOnly.Should().Be(only);
        item.ProfileName.Should().Be("Of the folder");
        var saved = await SavedAsync();
        saved.FolderId.Should().Be(folder.Id);
        saved.Status.Should().Be(only ? SavedStatus.Queued : SavedStatus.Complete);
    }

    [Fact]
    public async Task ALibraryFolderDeletedMeanwhile_ShouldLeaveTheVideoInNone()
    {
        await DownloadAsync(new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct, CheckOnly = true, LibraryFolderId = 99 });

        (await SavedAsync()).FolderId.Should().BeNull();
    }

    // ===== Add Download: "Add to the library without downloading" (DL1) =====

    [Fact]
    public async Task CheckOnly_ShouldPutTheVideoInTheLibrary_NotDownloaded_AndSurviveARestart()
    {
        var profile = new DownloadProfile { Name = "Later" };
        var folder = new Folder { Name = "Jazz" };
        _context.AddRange(profile, folder);
        await _context.SaveChangesAsync();
        var settings = Settings();
        var logger = new TestLoggerService();
        DownloadQueueManager Queue() => new(new DownloadQueueRepository(_factory), Service(), logger, new DownloadThrottleService(settings, logger), settings)
        {
            AcquireTerminalAsync = title => Task.FromResult<TerminalInstance?>(new TerminalInstance { Title = title })
        };
        var first = Queue();
        await TestWait.ForAsync(first.QueueLoaded);
        await first.PauseAllAsync();
        await first.AddToQueueAsync(Url, Avalonia.Models.DownloadPriority.Normal, VpnRoutes.Direct, profile.Id, null, false, null, new DownloadChoices(CheckOnly: true) { LibraryFolderId = folder.Id });

        var queue = Queue();
        try
        {
            await TestWait.ForAsync(queue.QueueLoaded);
            var item = queue.QueueItems.Single();
            item.CheckOnly.Should().BeTrue();
            await queue.ResumeAllAsync();
            await TestWait.UntilAsync(() => item.EndedAsCheckedOnly && item.LatestAttempt?.Outcome != null);

            item.ProgressInfo.Should().Be("It is in the library with its details, not downloaded.");
            _runner.DownloadCalls.Should().BeEmpty();
            var saved = await SavedAsync();
            saved.Should().BeEquivalentTo(new { Url, Title = "Title on the site", Uploader = "Someone", Status = SavedStatus.Queued, DownloadProfileId = (int?)profile.Id, FolderId = (int?)folder.Id });
            saved.ShowDownloadAction.Should().BeTrue("it can be downloaded from the library");
            saved.AlwaysSimulate.Should().BeFalse();
        }
        finally
        {
            await queue.ClearAllAsync();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFolderChosenForAWaitingAddress_ShouldBePutOnIt_AndSurviveARestart(bool only)
    {
        var folder = new Folder { Name = "Jazz" };
        _context.Add(folder);
        await _context.SaveChangesAsync();
        var settings = Settings();
        var logger = new TestLoggerService();
        DownloadQueueManager Queue() => new(new DownloadQueueRepository(_factory), Service(), logger, new DownloadThrottleService(settings, logger), settings);
        var first = Queue();
        await TestWait.ForAsync(first.QueueLoaded);
        await first.PauseAllAsync();
        Task AddAsync(int? folderId) => first.AddToQueueAsync(Url, Avalonia.Models.DownloadPriority.Normal, VpnRoutes.Direct, null, null, false, null,
            new DownloadChoices(CheckOnly: only) { LibraryFolderId = folderId });
        await AddAsync(null);

        await AddAsync(folder.Id);
        first.QueueItems.Should().ContainSingle().Which.LibraryFolderId.Should().Be(folder.Id);
        await AddAsync(null);
        first.QueueItems.Single().LibraryFolderId.Should().Be(folder.Id, "adding it again without a folder changes nothing");

        var restarted = Queue();
        await TestWait.ForAsync(restarted.QueueLoaded);
        restarted.QueueItems.Single().LibraryFolderId.Should().Be(folder.Id);
        await restarted.ClearAllAsync();
    }

    [Theory]
    [InlineData("download")]
    [InlineData("batch")]
    [InlineData("disk")]
    [InlineData("recording")]
    public async Task CheckOnly_ShouldBecomeARealDownload_WhenTheVideoIsDownloadedMeanwhile(string how)
    {
        var profile = new DownloadProfile { Name = "Chosen" };
        _context.Add(profile);
        await _context.SaveChangesAsync();
        var settings = Settings();
        var logger = new TestLoggerService();
        DownloadQueueManager Queue() => new(new DownloadQueueRepository(_factory), Service(), logger, new DownloadThrottleService(settings, logger), settings)
        {
            AcquireTerminalAsync = title => Task.FromResult<TerminalInstance?>(new TerminalInstance { Title = title })
        };
        var queue = Queue();
        try
        {
            await TestWait.ForAsync(queue.QueueLoaded);
            await queue.PauseAllAsync();
            await queue.AddToQueueAsync(Url, Avalonia.Models.DownloadPriority.Normal, VpnRoutes.Direct, null, null, false, null, new DownloadChoices(CheckOnly: true));
            await queue.AddToQueueAsync(Url + "/later", Avalonia.Models.DownloadPriority.Normal, VpnRoutes.Direct);

            if (how == "batch")
                (await queue.AddBatchToQueueAsync([new PendingDownload(Url, VpnRoutes.Direct, profile.Id)], new BatchLimits())).Queued.Should().Be(1);
            else if (how == "recording")
                await queue.AddRecordingAsync(Url, VpnRoutes.Direct, false, null);
            else
                await queue.AddToQueueAsync(Url, Avalonia.Models.DownloadPriority.Normal, VpnRoutes.Direct, profile.Id, null, how == "disk", null);

            var items = queue.QueueItems.Where(i => i.Url == Url).ToList();
            var item = items.Single(i => !i.CheckOnly);
            items.Should().HaveCount(how == "disk" ? 2 : 1, "only a download that stays out of the library leaves adding the video to it");
            if (how != "disk")
                queue.QueueItems.IndexOf(item).Should().Be(0, "it keeps its place");
            if (how != "recording")
                item.ProfileId.Should().Be(profile.Id);
            // Asked for once more, it is there already
            await queue.AddToQueueAsync(Url, Avalonia.Models.DownloadPriority.Normal, VpnRoutes.Direct, null, null, false, null, new DownloadChoices(CheckOnly: true));
            queue.QueueItems.Count(i => i.Url == Url).Should().Be(items.Count);

            var reopened = Queue();
            await TestWait.ForAsync(reopened.QueueLoaded);
            reopened.QueueItems.Where(i => i.Url == Url).Select(i => i.CheckOnly).Should().BeEquivalentTo(items.Select(i => i.CheckOnly));
            if (how != "disk")
                reopened.QueueItems[0].Url.Should().Be(Url);
        }
        finally
        {
            await queue.ClearAllAsync();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CheckOnly_ShouldAddNothing_WhenTheAddressIsAListOrFails(bool list)
    {
        _runner.FetchHandler = (_, _, _) => Task.FromResult(list
            ? new RunResult<VideoData>(true, [], new VideoData { Title = "A list", ResultType = MetadataType.Playlist })
            : new RunResult<VideoData>(false, ["ERROR: Unsupported URL"], null!));

        var item = await DownloadAsync(new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct, CheckOnly = true });

        item.Status.Should().Be(UiDownloadStatus.Failed);
        item.ErrorMessage.Should().Contain(list ? "a playlist or a channel" : "Unsupported URL");
        (await _factory.CreateDbContext().Videos.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task CheckOnly_ShouldListAStreamThatHasNotStarted()
    {
        _runner.FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [],
            new VideoData { Title = "Soon", LiveStatus = LiveStatus.IsUpcoming, ReleaseTimestamp = new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc) }));

        await DownloadAsync(new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct, CheckOnly = true });

        _runner.FetchCalls.Single().Options!.ToString().Should().Contain("--ignore-no-formats-error", "yt-dlp has no formats for it yet").And.Contain("--no-playlist");
        (await SavedAsync()).LiveStatus.Should().Be(VideoLiveStatus.Upcoming);
    }

    [Fact]
    public async Task ReDownload_ShouldKeepTheFileOfAVideoThatOnlyGetsChecked()
    {
        var file = Path.Combine(_folder, "kept.mp4");
        await File.WriteAllTextAsync(file, "video");
        await SeedAsync(v => (v.AlwaysSimulate, v.Status, v.FilePath, v.FileSizeBytes) = (true, SavedStatus.Complete, file, 5));
        var settings = Settings();
        var logger = new TestLoggerService();
        var service = new DownloadService(settings, _videos, logger, null, _runner) { OldCopies = new RedownloadKeeper(_factory, _videos, logger, () => _folder) };
        var queue = new DownloadQueueManager(new DownloadQueueRepository(_factory), service, logger, new DownloadThrottleService(settings, logger), settings)
        {
            AcquireTerminalAsync = title => Task.FromResult<TerminalInstance?>(new TerminalInstance { Title = title })
        };
        try
        {
            await TestWait.ForAsync(queue.QueueLoaded);
            await queue.AddToQueueAsync(Url, Avalonia.Models.DownloadPriority.Normal, VpnRoutes.Direct, null, null, false, null, new DownloadChoices(IsRedownload: true));
            var item = queue.QueueItems.Single();
            await TestWait.UntilAsync(() => item.EndedAsCheckedOnly && item.LatestAttempt?.Outcome != null);
        }
        finally
        {
            await queue.ClearAllAsync();
        }

        _runner.DownloadCalls.Should().BeEmpty();
        File.Exists(file).Should().BeTrue();
        Directory.GetFiles(_folder).Should().ContainSingle("nothing was set aside");
        (await SavedAsync()).Should().BeEquivalentTo(new { Status = SavedStatus.Complete, FilePath = file, FileSizeBytes = 5L });

        var library = new LibraryViewModel(_videos, _factory);
        await TestWait.ForIdleAsync(library);
        await library.ReDownloadVideoCommand.ExecuteAsync(library.Videos.Single());
        (await SavedAsync()).Should().BeEquivalentTo(new { Status = SavedStatus.Complete, FilePath = file, FileSizeBytes = 5L });
    }

    [Fact]
    public async Task DownloadOptions_ShouldSaveTheSwitchOfAVideoAndAFolder()
    {
        var folder = new Folder { Name = "Lectures" };
        _context.Add(folder);
        var video = await SeedAsync();
        var editor = new LibraryDownloadOptionsViewModel(_factory, new TestLoggerService(), () => null);

        foreach (var target in new object[] { video, new FolderViewModel(folder) })
        {
            await editor.EditCommand.ExecuteAsync(target);
            editor.AlwaysSimulate.Should().BeFalse();
            editor.AlwaysSimulate = true;
            await editor.SaveCommand.ExecuteAsync(null);
            await editor.EditCommand.ExecuteAsync(target);
            editor.AlwaysSimulate.Should().BeTrue();
            editor.CancelCommand.Execute(null);
        }

        (await SavedAsync()).AlwaysSimulate.Should().BeTrue();
        (await _factory.CreateDbContext().Folders.SingleAsync()).AlwaysSimulate.Should().BeTrue();
    }

    [Theory]
    [InlineData(SavedStatus.Failed)]
    [InlineData(SavedStatus.Complete)]
    public async Task ATemporaryDownload_OfAVideoWithAFileOfItsOwn_ShouldFailAndChangeNothing(SavedStatus status)
    {
        // Emptying the Temporary folder would take the video out of the library; the file can be on a drive that is not connected
        var file = Path.Combine(_folder, "kept.mp4");
        await SeedAsync(v => (v.Status, v.FilePath) = (status, file));

        var item = await DownloadAsync(new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct, IsTemporary = true, SaveFolder = _folder });

        item.Status.Should().Be(UiDownloadStatus.Failed);
        item.ErrorMessage.Should().Contain("already has a file").And.Contain(file);
        DownloadService.IsRetryableError(item.ErrorType).Should().BeFalse();
        _runner.DownloadCalls.Should().BeEmpty();
        (await SavedAsync()).Should().BeEquivalentTo(new { Status = status, FilePath = file, IsTemporary = false, TemporaryEntry = TemporaryEntry.None });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATemporaryDownload_ShouldKeepTheVideosOwnThumbnailAndInfoFile(bool hadThem)
    {
        var thumbnail = Path.Combine(_folder, "Thumbnails", "own.jpg");
        var info = Path.Combine(_folder, "Thumbnails", "own.info.json");
        var temporary = Path.Combine(_folder, TemporaryVideos.FolderName);
        foreach (var file in new[] { thumbnail, info })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, "{}");
        }

        await SeedAsync(v => (v.ThumbnailFilePath, v.InfoJsonPath) = hadThem ? (thumbnail, info) : (null, null));
        _runner.DownloadHandler = (_, _, _, _, _) =>
        {
            Directory.CreateDirectory(temporary);
            foreach (var name in new[] { "New.jpg", "New.info.json", "New.en.vtt", "New.mp4" })
                File.WriteAllText(Path.Combine(temporary, name), "{}");
            return Task.FromResult(new RunResult<string>(true, [], Path.Combine(temporary, "New.mp4")));
        };

        var item = await DownloadAsync(new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct, IsTemporary = true, SaveFolder = temporary });

        item.Status.Should().Be(UiDownloadStatus.Complete, item.ErrorMessage);
        (await SavedAsync()).Should().BeEquivalentTo(new
        {
            FilePath = Path.Combine(temporary, "New.mp4"),
            ThumbnailFilePath = hadThem ? thumbnail : Path.Combine(temporary, "New.jpg"),
            InfoJsonPath = hadThem ? info : Path.Combine(temporary, "New.info.json")
        });

        await new TemporaryVideos(_factory, new TestLoggerService(), () => _folder).EmptyAsync();

        (await SavedAsync()).Should().BeEquivalentTo(new
        {
            Status = SavedStatus.Queued,
            FilePath = (string?)null,
            ThumbnailFilePath = hadThem ? thumbnail : null,
            InfoJsonPath = hadThem ? info : null
        });
        File.Exists(thumbnail).Should().BeTrue();
        Directory.EnumerateFiles(temporary).Should().BeEmpty();
    }
}
