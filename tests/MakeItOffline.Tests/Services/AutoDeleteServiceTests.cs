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
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using MakeItOffline.Tests.Helpers;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Auto-delete of old downloads (issue plan 02, story 12). Every file is in a scratch temp folder.
/// </summary>
public sealed class AutoDeleteServiceTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly string _scratch;
    private readonly AppSettings _settings = new() { AutoDeleteOlderThanDays = 30, AutoDeleteEnabled = true };
    private readonly AutoDeleteService _service;
    private readonly int _channelId;

    public AutoDeleteServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        _scratch = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "AutoDelete", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_scratch);
        _service = new AutoDeleteService(_factory, () => _settings, () => Now);

        // The videos of these tests are in a channel with auto-delete on, unless a test says otherwise
        using var setup = _factory.CreateDbContext();
        var channel = new Channel { Url = "https://www.youtube.com/@autodelete", Name = "Old talks", AutoDelete = true, CreatedAt = Now };
        setup.Channels.Add(channel);
        setup.SaveChanges();
        _channelId = channel.Id;
    }

    public void Dispose()
    {
        _connection.Dispose();
        try
        {
            Directory.Delete(_scratch, recursive: true);
        }
        catch (IOException)
        {
            // A file still open only leaves a temp folder behind
        }
    }

    private static int _nextUrl;

    private static Video Downloaded(int id, int daysAgo, string? path = "x.mp4") => new()
    {
        Id = id,
        Url = $"https://www.youtube.com/watch?v=video{Interlocked.Increment(ref _nextUrl)}",
        Title = $"Video {id}",
        FilePath = path,
        Status = DownloadStatus.Complete,
        DownloadedAt = Now.AddDays(-daysAgo),
        CreatedAt = Now.AddDays(-daysAgo)
    };

    private string Write(string relative, int bytes)
    {
        var path = Path.Combine(_scratch, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    private async Task<int> AddAsync(Video video, bool inAutoDeleteChannel = true)
    {
        video.Id = 0;
        if (inAutoDeleteChannel)
            video.ChannelId = _channelId;
        await using var context = _factory.CreateDbContext();
        context.Videos.Add(video);
        await context.SaveChangesAsync();
        return video.Id;
    }

    [Fact]
    public async Task Delete_ShouldRemoveTheVideoAndItsSideFiles_KeepOtherVideosFiles_AndKeepTheRow()
    {
        var oldVideo = Write("Channel/Old talk.mp4", 5000);
        var thumb = Write("Channel/Old talk.jpg", 100);
        var subtitle = Write("Channel/Old talk.en.vtt", 10);
        var info = Write("Channel/Old talk.info.json", 20);
        var thumbs = Write("Channel/.thumbs/Old talk.webp", 30);
        var partOne = Write("Channel/Old talk part 2.mp4", 700);
        var otherThumb = Write("Channel/Old talk part 2.jpg", 40);
        var archivedFile = Write("Channel/Kept.mp4", 900);

        var old = Downloaded(0, 100, oldVideo);
        old.ThumbnailFilePath = thumb;
        old.InfoJsonPath = info;
        old.FileSizeBytes = 5000;
        old.SubtitleFiles.Add(new SubtitleFile { LanguageCode = "en", Format = "vtt", FilePath = subtitle, Source = "Downloaded", DownloadedAt = Now });
        var oldUrl = old.Url;
        var oldId = await AddAsync(old);
        var recentId = await AddAsync(Downloaded(0, 3, partOne));
        var archived = Downloaded(0, 400, archivedFile);
        archived.IsArchived = true;
        var archivedId = await AddAsync(archived);

        var preview = await _service.PreviewAsync();
        preview.Select(c => c.VideoId).Should().Equal(oldId);
        File.Exists(oldVideo).Should().BeTrue("Preview changes nothing");

        var result = await _service.DeleteAsync();

        result.Deleted.Should().Be(1);
        result.Skipped.Should().Be(0);
        result.FreedBytes.Should().Be(5000 + 100 + 10 + 20 + 30);
        result.Summary.Should().Be("Auto-delete: 1 video, 5.0 KB");
        new[] { oldVideo, thumb, subtitle, info, thumbs }.Should().OnlyContain(f => !File.Exists(f));
        new[] { partOne, otherThumb, archivedFile }.Should().OnlyContain(f => File.Exists(f), "other videos' files stay");

        await using (var context = _factory.CreateDbContext())
        {
            var row = await context.Videos.Include(v => v.SubtitleFiles).SingleAsync(v => v.Id == oldId);
            row.Status.Should().Be(DownloadStatus.Complete);
            row.FilePath.Should().BeNull();
            row.FileRemovedAt.Should().Be(Now);
            row.ThumbnailFilePath.Should().BeNull();
            row.InfoJsonPath.Should().BeNull();
            row.SubtitleFiles.Should().BeEmpty();
            (await context.Videos.SingleAsync(v => v.Id == recentId)).FilePath.Should().Be(partOne);
            (await context.Videos.SingleAsync(v => v.Id == archivedId)).FilePath.Should().Be(archivedFile);
        }

        // Regression: the next channel check still knows the video, so it is not offered again
        (await new VideoRepository(_factory).IsDownloadedByVideoIdAsync(oldUrl[(oldUrl.IndexOf('=') + 1)..])).Should().BeTrue();
        (await _service.PreviewAsync()).Should().BeEmpty("a removed video is not deleted twice");
    }

    [Fact]
    public async Task CountFromUploadDate_ShouldUseTheUploadDate_AndTheDownloadWhenItIsUnknown()
    {
        _settings.AutoDeleteCountFromUploadDate = true;
        var oldUpload = Downloaded(0, 2);
        oldUpload.UploadDate = Now.AddDays(-400);
        var oldUploadId = await AddAsync(oldUpload);
        var newUpload = Downloaded(0, 100);
        newUpload.UploadDate = Now.AddDays(-5);
        await AddAsync(newUpload);
        var noUploadDateId = await AddAsync(Downloaded(0, 100));

        var preview = await _service.PreviewAsync();

        preview.Select(c => c.VideoId).Should().Equal(oldUploadId, noUploadDateId);
    }

    [Fact]
    public async Task RemoveFromLibraryOnly_ShouldTakeTheRowsAndKeepEveryFile()
    {
        _settings.AutoDeleteRemoveFromLibraryOnly = true;
        var file = Write("Channel/Kept talk.mp4", 5000);
        var thumb = Write("Channel/Kept talk.jpg", 100);
        var old = Downloaded(0, 100, file);
        old.ThumbnailFilePath = thumb;
        var oldId = await AddAsync(old);
        var recentId = await AddAsync(Downloaded(0, 3, Write("Channel/Recent.mp4", 10)));

        var result = await _service.DeleteAsync();

        result.Should().BeEquivalentTo(new { Deleted = 1, FreedBytes = 0L, Skipped = 0, RemovedFromLibrary = true });
        result.Summary.Should().Be("Auto-delete: 1 video removed from the library, files kept");
        result.Lines.Should().ContainSingle().Which.Should().Contain("Video 0").And.Contain("Channel Old talks");
        File.Exists(file).Should().BeTrue();
        File.Exists(thumb).Should().BeTrue();
        await using var context = _factory.CreateDbContext();
        (await context.Videos.AnyAsync(v => v.Id == oldId)).Should().BeFalse();
        (await context.Videos.AnyAsync(v => v.Id == recentId)).Should().BeTrue();
    }

    [Fact]
    public async Task Delete_ShouldSkipAVideoWhoseDriveOrFolderIsNotAvailable()
    {
        var missingFolder = Path.Combine(_scratch, "Unplugged drive", "Channel", "Talk.mp4");
        var id = await AddAsync(Downloaded(0, 100, missingFolder));

        var result = await _service.DeleteAsync();

        result.Deleted.Should().Be(0);
        result.Skipped.Should().Be(1);
        result.Lines.Should().ContainSingle().Which.Should().Contain("not available");
        await using var context = _factory.CreateDbContext();
        var row = await context.Videos.SingleAsync(v => v.Id == id);
        row.FilePath.Should().Be(missingFolder, "a drive that is not connected is not missing files");
        row.FileRemovedAt.Should().BeNull();
    }

    [Fact]
    public async Task Delete_ShouldNeverDeleteAFileAnotherLibraryVideoUses()
    {
        var shared = Write("Shared/Talk.mp4", 300);
        await AddAsync(Downloaded(0, 100, shared));
        await AddAsync(Downloaded(0, 1, shared));

        var result = await _service.DeleteAsync();

        result.Deleted.Should().Be(0);
        File.Exists(shared).Should().BeTrue();
    }

    [Fact]
    public async Task Delete_WhenOnlyWatched_ShouldReadTheWatchHistory()
    {
        _settings.AutoDeleteOnlyWatched = true;
        var watchedFile = Write("W/Watched.mp4", 10);
        var unwatchedFile = Write("W/Unwatched.mp4", 10);
        var watchedId = await AddAsync(Downloaded(0, 100, watchedFile));
        await AddAsync(Downloaded(0, 100, unwatchedFile));
        await using (var context = _factory.CreateDbContext())
        {
            context.WatchHistories.Add(new WatchHistory { VideoId = watchedId, IsWatched = true, LastWatchedAt = Now, CreatedAt = Now });
            await context.SaveChangesAsync();
        }

        (await _service.DeleteAsync()).Deleted.Should().Be(1);

        File.Exists(watchedFile).Should().BeFalse();
        File.Exists(unwatchedFile).Should().BeTrue();
    }

    [Fact]
    public void IsDue_ShouldBeOnlyWhenOnAndNotRunInTheLastDay()
    {
        _settings.AutoDeleteEnabled = false;
        _service.IsDue().Should().BeFalse("auto-delete is off");
        _settings.AutoDeleteEnabled = true;
        _service.IsDue().Should().BeTrue();
        _settings.AutoDeleteLastRunUtc = Now.AddHours(-23);
        _service.IsDue().Should().BeFalse();
        _settings.AutoDeleteLastRunUtc = Now.AddDays(-1);
        _service.IsDue().Should().BeTrue();
    }

    [Fact]
    public async Task MasterSwitchOff_ShouldDeleteNothing_ButPreviewShouldStillSayWhatWouldGo()
    {
        var file = Write("Off/Old.mp4", 100);
        await AddAsync(Downloaded(0, 100, file));
        _settings.AutoDeleteEnabled = false;

        (await _service.PreviewAsync()).Should().ContainSingle("Preview shows what would go once it is on");
        var result = await _service.DeleteAsync();

        result.Deleted.Should().Be(0);
        result.Lines.Should().ContainSingle().Which.Should().Contain("off");
        File.Exists(file).Should().BeTrue();
    }

    [Fact]
    public async Task AVideoOfNoItemWithAutoDeleteOn_ShouldNeverBeDeleted()
    {
        var file = Write("Plain/Old.mp4", 100);
        await AddAsync(Downloaded(0, 1000, file), inAutoDeleteChannel: false);

        (await _service.DeleteAsync()).Deleted.Should().Be(0);
        File.Exists(file).Should().BeTrue();
    }

    [Fact]
    public async Task ALibraryFolder_ShouldDeleteItsVideosAndThoseOfItsChannelsAndPlaylists_AfterTheLongestDays()
    {
        await using (var context = _factory.CreateDbContext())
        {
            var folder = new Folder { Name = "Talks", AutoDelete = true, AutoDeleteOlderThanDays = 60 };
            context.Folders.Add(folder);
            await context.SaveChangesAsync();
            var channel = new Channel { Url = "https://www.youtube.com/@infolder", Name = "In folder", LibraryFolderId = folder.Id, CreatedAt = Now };
            var playlist = new Playlist { Url = "https://www.youtube.com/playlist?list=PLfolder", Name = "Lectures", LibraryFolderId = folder.Id, CreatedAt = Now };
            context.AddRange(channel, playlist);
            await context.SaveChangesAsync();

            var direct = Downloaded(0, 70, Write("F/Direct.mp4", 10));
            direct.FolderId = folder.Id;
            var ofChannel = Downloaded(0, 70, Write("F/Channel.mp4", 10));
            ofChannel.ChannelId = channel.Id;
            var ofPlaylist = Downloaded(0, 70, Write("F/Playlist.mp4", 10));
            var tooNew = Downloaded(0, 50, Write("F/New.mp4", 10));
            tooNew.FolderId = folder.Id;
            // In the auto-delete channel (30 days) and in the folder (60 days): the longest applies
            var both = Downloaded(0, 40, Write("F/Both.mp4", 10));
            both.ChannelId = _channelId;
            both.FolderId = folder.Id;
            context.Videos.AddRange(direct, ofChannel, ofPlaylist, tooNew, both);
            await context.SaveChangesAsync();
            context.Set<PlaylistVideo>().Add(new PlaylistVideo { Playlist = playlist, Video = ofPlaylist, Position = 1 });
            await context.SaveChangesAsync();
        }

        var preview = await _service.PreviewAsync();

        preview.Select(c => c.Title).Should().BeEquivalentTo(["Video 0", "Video 0", "Video 0"]);
        preview.Should().OnlyContain(c => c.ItemLabel == "Library folder Talks" && c.Days == 60);
        AutoDeleteGroup.Of(preview).Should().ContainSingle().Which.Text.Should().StartWith("Library folder Talks (older than 60 days): 3 videos");
        File.Exists(Path.Combine(_scratch, "F", "Both.mp4")).Should().BeTrue();
        (await _service.DeleteAsync()).Deleted.Should().Be(3);
        File.Exists(Path.Combine(_scratch, "F", "Both.mp4")).Should().BeTrue("60 days, not the channel's 30, apply to it");
        File.Exists(Path.Combine(_scratch, "F", "New.mp4")).Should().BeTrue();
    }

    [Fact]
    public async Task PreviewWithAnItemTurnedOn_ShouldCountOnlyThatItemsVideos()
    {
        int otherId;
        await using (var context = _factory.CreateDbContext())
        {
            var other = new Channel { Url = "https://www.youtube.com/@other", Name = "Other", CreatedAt = Now };
            context.Channels.Add(other);
            await context.SaveChangesAsync();
            otherId = other.Id;
        }

        var mine = Downloaded(0, 100, Write("P/Mine.mp4", 10));
        mine.ChannelId = otherId;
        mine.FileSizeBytes = 10;
        await AddAsync(mine, inAutoDeleteChannel: false);
        await AddAsync(Downloaded(0, 100, Write("P/Theirs.mp4", 10)));

        var preview = await _service.PreviewAsync(new AutoDeleteItem(AutoDeleteItemKind.Channel, otherId, "Other", 90));

        preview.Should().ContainSingle().Which.Should().Match<AutoDeleteCandidate>(c => c.ItemLabel == "Channel Other" && c.Days == 90);
        (await _service.GetItemAsync(AutoDeleteItemKind.Channel, otherId))!.IsOn.Should().BeFalse("Preview changes nothing");
    }

    [Fact]
    public async Task SetItem_ShouldSaveTheSwitchAndTheDays_AndGetItemsShouldListOnlyThoseOn()
    {
        int folderId;
        await using (var context = _factory.CreateDbContext())
        {
            var folder = new Folder { Name = "Music" };
            context.Folders.Add(folder);
            await context.SaveChangesAsync();
            folderId = folder.Id;
        }

        await _service.SetItemAsync(AutoDeleteItemKind.Folder, folderId, true, 14);
        (await _service.GetItemAsync(AutoDeleteItemKind.Folder, folderId)).Should()
            .Be(new AutoDeleteItemState(new AutoDeleteItem(AutoDeleteItemKind.Folder, folderId, "Music", 14), true));

        await _service.SetItemAsync(AutoDeleteItemKind.Channel, _channelId, false, 0);
        (await _service.GetItemAsync(AutoDeleteItemKind.Channel, _channelId))!.Item.OlderThanDays.Should().BeNull("0 or empty means the default");

        (await _service.GetItemsAsync()).Should().Equal(new AutoDeleteItem(AutoDeleteItemKind.Folder, folderId, "Music", 14));
    }

    [Fact]
    public async Task RunInBackground_ShouldTellWhatItDeleted()
    {
        var autoDelete = new CountingAutoDelete(due: true);
        AutoDeleteResult? told = null;
        using var stop = new CancellationTokenSource();

        await AutoDeleteRunner.RunInBackgroundAsync(autoDelete, () => _settings, null, _ =>
            {
                stop.Cancel();
                return Task.CompletedTask;
            },
            TimeSpan.Zero, TimeSpan.FromMilliseconds(10), () => Now, stop.Token, deleted: r => told = r).WaitAsync(TestWait.Timeout);

        told!.Deleted.Should().Be(2);
    }

    private sealed class CountingAutoDelete(bool due) : IAutoDeleteService
    {
        public int Runs { get; private set; }

        public Task<IReadOnlyList<AutoDeleteCandidate>> PreviewAsync(AutoDeleteItem? alsoOn = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AutoDeleteCandidate>>([]);

        public Task<IReadOnlyList<AutoDeleteItem>> GetItemsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AutoDeleteItem>>([]);

        public Task<AutoDeleteItemState?> GetItemAsync(AutoDeleteItemKind kind, int id, CancellationToken cancellationToken = default) =>
            Task.FromResult<AutoDeleteItemState?>(null);

        public Task SetItemAsync(AutoDeleteItemKind kind, int id, bool on, int? olderThanDays, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<AutoDeleteResult> DeleteAsync(CancellationToken cancellationToken = default)
        {
            Runs++;
            return Task.FromResult(new AutoDeleteResult(2, 2048, 0, ["Deleted 'A'", "Deleted 'B'"]));
        }

        public bool IsDue() => due && Runs == 0;
    }

    [Fact]
    public async Task RunInBackground_ShouldRunWhenDue_RememberItAndSaveTheSettings()
    {
        var autoDelete = new CountingAutoDelete(due: true);
        var saved = 0;
        using var stop = new CancellationTokenSource();

        var loop = AutoDeleteRunner.RunInBackgroundAsync(autoDelete, () => _settings, null,
            _ =>
            {
                saved++;
                stop.Cancel();
                return Task.CompletedTask;
            },
            TimeSpan.Zero, TimeSpan.FromMilliseconds(10), () => Now, stop.Token);
        await loop.WaitAsync(TestWait.Timeout);

        autoDelete.Runs.Should().Be(1);
        saved.Should().Be(1);
        _settings.AutoDeleteLastRunUtc.Should().Be(Now);
    }

    [Fact]
    public async Task RunInBackground_WhenNotDue_ShouldDeleteNothing()
    {
        var autoDelete = new CountingAutoDelete(due: false);
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await AutoDeleteRunner.RunInBackgroundAsync(autoDelete, () => _settings, null, _ => Task.CompletedTask,
            TimeSpan.Zero, TimeSpan.FromMilliseconds(10), () => Now, stop.Token).WaitAsync(TestWait.Timeout);

        autoDelete.Runs.Should().Be(0);
        _settings.AutoDeleteLastRunUtc.Should().BeNull();
    }

    [Fact]
    public async Task ARelativePath_ShouldBeInTheDownloadFolder()
    {
        _settings.DownloadFolder = _scratch;
        var file = Write("Channel/Talk.mp4", 50);
        var picture = Write("Channel/Talk.jpg", 5);
        var shared = Write("Channel/Shared.mp4", 50);
        var talk = Downloaded(0, 100, Path.Combine("Channel", "Talk.mp4"));
        talk.ThumbnailFilePath = Path.Combine("Channel", "Talk.jpg");
        var talkId = await AddAsync(talk);
        await AddAsync(Downloaded(0, 100, shared));
        await AddAsync(Downloaded(0, 1, Path.Combine("Channel", "Shared.mp4")));

        var result = await _service.DeleteAsync();

        result.Deleted.Should().Be(1);
        (File.Exists(file), File.Exists(picture), File.Exists(shared)).Should().Be((false, false, true), "another video uses the last one");
        await using var context = _factory.CreateDbContext();
        (await context.Videos.SingleAsync(v => v.Id == talkId)).Should().BeEquivalentTo(new { FilePath = (string?)null, ThumbnailFilePath = (string?)null });
    }
}
