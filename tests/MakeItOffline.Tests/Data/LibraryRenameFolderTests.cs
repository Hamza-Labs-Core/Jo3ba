using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Data;

/// <summary>
/// Renaming a channel's or playlist's folder on disk with its name (Tartube's rename_container): real folders and
/// files, every stored path follows, and a rename that is refused or fails leaves the folder, its files and the
/// library as they were.
/// </summary>
public sealed class LibraryRenameFolderTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<MakeItOfflineDbContext> _options;
    private readonly TestDbContextFactory _factory;
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"jo3ba-folder-rename-{Guid.NewGuid():N}");
    private readonly string _library;
    private readonly string _downloads;

    public LibraryRenameFolderTests()
    {
        _connection = TestDatabase.InMemory();
        _connection.Open();
        _options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        using (var context = new MakeItOfflineDbContext(_options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(_options);
        _library = Path.Combine(_root, "Library");
        _downloads = Path.Combine(_root, "Downloads");
        Directory.CreateDirectory(_library);
        Directory.CreateDirectory(_downloads);
    }

    private FolderRenameRequest Request(RunningWork? running = null) => new(_downloads, running ?? RunningWork.None);

    private LibraryRename Rename(TestDbContextFactory? factory = null) => new(factory ?? _factory, new Mock<ILoggerService>().Object);

    private static string Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Path.GetFileName(path));
        return path;
    }

    /// <summary>A channel with its own folder, a downloaded video with its files, a playlist and a queued item there.</summary>
    private async Task<(int ChannelId, int VideoId, string Folder)> SeedChannelAsync(string name = "Speaker", bool ownFolder = true)
    {
        var folder = ownFolder ? Path.Combine(_library, name) : Path.Combine(_downloads, name);
        var media = Write(Path.Combine(folder, "Talk [aaaaaaaaaaa].mp4"));
        var thumb = Write(Path.Combine(folder, "Talk [aaaaaaaaaaa].jpg"));
        var info = Write(Path.Combine(folder, "Talk [aaaaaaaaaaa].info.json"));
        var subtitle = Write(Path.Combine(folder, "Talk [aaaaaaaaaaa].en.vtt"));
        var nested = Write(Path.Combine(folder, "Shorts", "Short [bbbbbbbbbbb].mp4"));
        Write(Path.Combine(folder, "notes.txt"));

        await using var context = _factory.CreateDbContext();
        var channel = new Channel
        {
            Url = $"https://www.youtube.com/@{name.Replace(" ", "")}",
            Name = name,
            CreatedAt = DateTime.UtcNow,
            DownloadFolder = ownFolder ? folder : null,
            ThumbnailFilePath = Path.Combine(folder, "channel.jpg")
        };
        var video = new Video
        {
            Url = "https://www.youtube.com/watch?v=aaaaaaaaaaa",
            Title = "Talk",
            Channel = channel,
            FilePath = media,
            ThumbnailFilePath = thumb,
            InfoJsonPath = info,
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        var shortVideo = new Video
        {
            Url = "https://www.youtube.com/watch?v=bbbbbbbbbbb",
            Title = "Short",
            Channel = channel,
            FilePath = nested,
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        context.AddRange(channel, video, shortVideo);
        context.SubtitleFiles.Add(new SubtitleFile { Video = video, LanguageCode = "en", FilePath = subtitle, Format = "vtt" });
        context.Playlists.Add(new Playlist { Url = "https://www.youtube.com/playlist?list=PL1", Name = "Lectures", DownloadFolder = Path.Combine(folder, "Lectures"), CreatedAt = DateTime.UtcNow });
        context.DownloadQueue.Add(new DownloadQueueItem { Url = "https://example.com/x", SaveFolder = folder, Status = DownloadStatus.Failed, QueuedDate = DateTime.UtcNow });
        await context.SaveChangesAsync();
        return (channel.Id, video.Id, folder);
    }

    // ===== Renamed with its folder =====

    [Fact]
    public async Task RenameChannelWithFolder_ShouldMoveTheFileOfAVideoMarkedAsNotDownloaded()
    {
        var (channelId, videoId, _) = await SeedChannelAsync();
        await new VideoStateService(_factory).SetDownloadedAsync([videoId], downloaded: false);

        await Rename().RenameChannelAsync(channelId, "My speaker", Request());

        await using var check = _factory.CreateDbContext();
        (await check.Videos.SingleAsync(v => v.Id == videoId)).UnlinkedFilePath
            .Should().Be(Path.Combine(_library, "My speaker", "Talk [aaaaaaaaaaa].mp4"));
        check.Model.FindEntityType(typeof(Video))!.FindProperty(nameof(Video.UnlinkedFilePath))!.GetValueConverter()
            .Should().NotBeNull("a path in the old data folder is mapped when read");
    }

    [Fact]
    public async Task RenameChannelWithFolder_ShouldMoveTheFolderAndEveryStoredPath()
    {
        var (channelId, videoId, folder) = await SeedChannelAsync();
        var renamed = Path.Combine(_library, "My speaker");

        var result = await Rename().RenameChannelAsync(channelId, "My speaker", Request());

        result.Name.Should().Be("My speaker");
        result.Folder.Should().Be(renamed);
        Directory.Exists(folder).Should().BeFalse();
        File.Exists(Path.Combine(renamed, "Talk [aaaaaaaaaaa].mp4")).Should().BeTrue();
        File.Exists(Path.Combine(renamed, "Shorts", "Short [bbbbbbbbbbb].mp4")).Should().BeTrue();
        File.Exists(Path.Combine(renamed, "notes.txt")).Should().BeTrue("files the library doesn't know move with the folder");

        await using var check = _factory.CreateDbContext();
        var channel = await check.Channels.SingleAsync();
        channel.Name.Should().Be("Speaker");
        channel.CustomName.Should().Be("My speaker");
        channel.DownloadFolder.Should().Be(renamed);
        channel.ThumbnailFilePath.Should().Be(Path.Combine(renamed, "channel.jpg"));
        var video = await check.Videos.Include(v => v.SubtitleFiles).SingleAsync(v => v.Id == videoId);
        video.FilePath.Should().Be(Path.Combine(renamed, "Talk [aaaaaaaaaaa].mp4"));
        video.ThumbnailFilePath.Should().Be(Path.Combine(renamed, "Talk [aaaaaaaaaaa].jpg"));
        video.InfoJsonPath.Should().Be(Path.Combine(renamed, "Talk [aaaaaaaaaaa].info.json"));
        video.SubtitleFiles.Single().FilePath.Should().Be(Path.Combine(renamed, "Talk [aaaaaaaaaaa].en.vtt"));
        (await check.Videos.SingleAsync(v => v.Id != videoId)).FilePath.Should().Be(Path.Combine(renamed, "Shorts", "Short [bbbbbbbbbbb].mp4"));
        (await check.Playlists.SingleAsync()).DownloadFolder.Should().Be(Path.Combine(renamed, "Lectures"));
        (await check.DownloadQueue.SingleAsync()).SaveFolder.Should().Be(renamed);
        result.PathsUpdated.Should().Be(9, "4 video paths, 1 subtitle, the channel's folder and picture, the playlist's folder and the queued item's folder");
    }

    [Fact]
    public async Task RenameChannelWithFolder_WithoutAFolderOfItsOwn_ShouldRenameTheFolderNamedAfterIt()
    {
        var (channelId, _, folder) = await SeedChannelAsync(ownFolder: false);

        var result = await Rename().RenameChannelAsync(channelId, "Renamed", Request());

        result.Folder.Should().Be(Path.Combine(_downloads, "Renamed"));
        Directory.Exists(folder).Should().BeFalse();
        await using var check = _factory.CreateDbContext();
        (await check.Channels.SingleAsync()).DownloadFolder.Should().Be(result.Folder,
            "new downloads go to the renamed folder, not to a new folder named after the site's name");
    }

    [Fact]
    public async Task RenameChannelWithFolder_BackToTheSiteName_ShouldRenameTheFolderBack()
    {
        var (channelId, _, _) = await SeedChannelAsync();
        await Rename().RenameChannelAsync(channelId, "My speaker", Request());

        var result = await Rename().RenameChannelAsync(channelId, "", Request());

        result.Name.Should().Be("Speaker");
        result.Folder.Should().Be(Path.Combine(_library, "Speaker"));
        File.Exists(Path.Combine(_library, "Speaker", "Talk [aaaaaaaaaaa].mp4")).Should().BeTrue();
    }

    [Fact]
    public async Task RenameChannelWithFolder_ToTheNameItsFolderHas_ShouldChangeNothingOnDisk()
    {
        var (channelId, _, folder) = await SeedChannelAsync();

        var result = await Rename().RenameChannelAsync(channelId, "Speaker", Request());

        result.Folder.Should().Be(folder);
        result.PathsUpdated.Should().Be(0);
        Directory.Exists(folder).Should().BeTrue();
    }

    [Fact]
    public async Task RenameChannelWithFolder_ChangingOnlyTheCase_ShouldRenameTheFolder()
    {
        var (channelId, _, _) = await SeedChannelAsync();

        var result = await Rename().RenameChannelAsync(channelId, "SPEAKER", Request());

        result.Folder.Should().Be(Path.Combine(_library, "SPEAKER"));
        Directory.GetDirectories(_library).Select(Path.GetFileName).Should().Equal("SPEAKER");
        File.Exists(Path.Combine(_library, "SPEAKER", "Talk [aaaaaaaaaaa].mp4")).Should().BeTrue();
    }

    [Fact]
    public async Task RenamePlaylistWithFolder_ShouldMoveItsFolder()
    {
        var folder = Path.Combine(_library, "Lectures");
        var media = Write(Path.Combine(folder, "Lecture 1.mp4"));
        int playlistId;
        await using (var context = _factory.CreateDbContext())
        {
            var playlist = new Playlist { Url = "https://www.youtube.com/playlist?list=PL2", Name = "Lectures", DownloadFolder = folder, CreatedAt = DateTime.UtcNow };
            var video = new Video { Url = "https://www.youtube.com/watch?v=ccccccccccc", Title = "Lecture 1", FilePath = media, CreatedAt = DateTime.UtcNow };
            context.AddRange(playlist, video);
            context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = video, Position = 1 });
            await context.SaveChangesAsync();
            playlistId = playlist.Id;
        }

        var result = await Rename().RenamePlaylistAsync(playlistId, "Course: part 1", Request());

        result.Folder.Should().Be(Path.Combine(_library, DownloadService.SanitizeFolderName("Course: part 1")));
        File.Exists(Path.Combine(result.Folder, "Lecture 1.mp4")).Should().BeTrue();
        await using var check = _factory.CreateDbContext();
        (await check.Playlists.SingleAsync()).DownloadFolder.Should().Be(result.Folder);
        (await check.Videos.SingleAsync()).FilePath.Should().Be(Path.Combine(result.Folder, "Lecture 1.mp4"));
    }

    // ===== Refused: nothing changes =====

    [Fact]
    public async Task RenameChannelWithFolder_WhenAFolderOfTheNewNameIsThere_ShouldChangeNothing()
    {
        var (channelId, _, folder) = await SeedChannelAsync();
        var taken = Write(Path.Combine(_library, "Taken", "other.mp4"));

        var act = () => Rename().RenameChannelAsync(channelId, "Taken", Request());

        (await act.Should().ThrowAsync<RenameRefusedException>()).Which.Message.Should().Contain("already there");
        await ShouldBeUnchangedAsync(folder);
        (await File.ReadAllTextAsync(taken)).Should().Be("other.mp4");
        Directory.GetFiles(Path.Combine(_library, "Taken")).Should().HaveCount(1);
    }

    [Fact]
    public async Task RenameChannelWithFolder_WhileACheckRuns_ShouldChangeNothing()
    {
        var (channelId, _, folder) = await SeedChannelAsync();

        var act = () => Rename().RenameChannelAsync(channelId, "New", Request(new RunningWork(true, [])));

        (await act.Should().ThrowAsync<RenameRefusedException>()).Which.Message.Should().Contain("check");
        await ShouldBeUnchangedAsync(folder);
    }

    [Fact]
    public async Task RenameChannelWithFolder_WhileOneOfItsVideosDownloads_ShouldChangeNothing()
    {
        var (channelId, _, folder) = await SeedChannelAsync();
        var running = new RunningWork(false, [new RunningDownload("https://www.youtube.com/watch?v=aaaaaaaaaaa", null, null)]);

        var act = () => Rename().RenameChannelAsync(channelId, "New", Request(running));

        (await act.Should().ThrowAsync<RenameRefusedException>()).Which.Message.Should().Contain("download");
        await ShouldBeUnchangedAsync(folder);
    }

    [Fact]
    public async Task RenameChannelWithFolder_WhileADownloadWritesInTheFolder_ShouldChangeNothing()
    {
        var (channelId, _, folder) = await SeedChannelAsync();
        var running = new RunningWork(false, [new RunningDownload("https://example.com/other", Path.Combine(folder, "x.mp4.part"), null)]);

        var act = () => Rename().RenameChannelAsync(channelId, "New", Request(running));

        await act.Should().ThrowAsync<RenameRefusedException>();
        await ShouldBeUnchangedAsync(folder);
    }

    [Fact]
    public async Task RenameChannelWithFolder_ADownloadElsewhere_ShouldNotStopIt()
    {
        var (channelId, _, _) = await SeedChannelAsync();
        var running = new RunningWork(false,
            [new RunningDownload("https://example.com/other", Path.Combine(_library, "Speaker 2", "x.mp4"), Path.Combine(_library, "Speaker 2"))]);

        var result = await Rename().RenameChannelAsync(channelId, "New", Request(running));

        result.Folder.Should().Be(Path.Combine(_library, "New"));
    }

    [Fact]
    public async Task RenameChannelWithFolder_WithoutAFolderOnDisk_ShouldChangeNothing()
    {
        await using (var context = _factory.CreateDbContext())
        {
            context.Channels.Add(new Channel { Url = "https://www.youtube.com/@none", Name = "Nobody", CreatedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();
        }

        var act = () => Rename().RenameChannelAsync(1, "New", Request());

        (await act.Should().ThrowAsync<RenameRefusedException>()).Which.Message.Should().Contain("no folder");
        await using var check = _factory.CreateDbContext();
        (await check.Channels.SingleAsync()).CustomName.Should().BeNull();
    }

    [Fact]
    public async Task RenameChannelWithFolder_WhenItsFolderHoldsTheDownloadFolder_ShouldChangeNothing()
    {
        await using (var context = _factory.CreateDbContext())
        {
            context.Channels.Add(new Channel { Url = "https://www.youtube.com/@root", Name = "Root", DownloadFolder = _root, CreatedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();
        }

        var act = () => Rename().RenameChannelAsync(1, "New", Request());

        await act.Should().ThrowAsync<RenameRefusedException>();
        Directory.Exists(_downloads).Should().BeTrue();
    }

    [Fact]
    public async Task RenameChannelWithFolder_WhenSavingFails_ShouldPutTheFolderBack()
    {
        var (channelId, _, folder) = await SeedChannelAsync();
        var failing = new TestDbContextFactory(new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite(_connection.ConnectionString).AddInterceptors(new FailingSave()).Options);

        var act = () => Rename(failing).RenameChannelAsync(channelId, "New", Request());

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("disk full");
        Directory.Exists(Path.Combine(_library, "New")).Should().BeFalse();
        await ShouldBeUnchangedAsync(folder);
    }

    [Fact]
    public async Task RenamePlaylistWithFolder_WithoutAFolderOfItsOwn_ShouldChangeNothing()
    {
        await using (var context = _factory.CreateDbContext())
        {
            context.Playlists.Add(new Playlist { Url = "https://www.youtube.com/playlist?list=PL3", Name = "Mix", CreatedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();
        }

        var act = () => Rename().RenamePlaylistAsync(1, "New", Request());

        await act.Should().ThrowAsync<RenameRefusedException>();
        await using var check = _factory.CreateDbContext();
        (await check.Playlists.SingleAsync()).CustomName.Should().BeNull();
    }

    /// <summary>The folder, its files and every stored path are as they were seeded, and the channel has no new name.</summary>
    private async Task ShouldBeUnchangedAsync(string folder)
    {
        File.Exists(Path.Combine(folder, "Talk [aaaaaaaaaaa].mp4")).Should().BeTrue();
        File.Exists(Path.Combine(folder, "Shorts", "Short [bbbbbbbbbbb].mp4")).Should().BeTrue();
        File.Exists(Path.Combine(folder, "notes.txt")).Should().BeTrue();
        await using var check = _factory.CreateDbContext();
        var channel = await check.Channels.SingleAsync();
        channel.CustomName.Should().BeNull();
        var videos = await check.Videos.Include(v => v.SubtitleFiles).ToListAsync();
        videos.Should().OnlyContain(v => v.FilePath!.StartsWith(folder));
        videos.SelectMany(v => v.SubtitleFiles).Should().OnlyContain(s => s.FilePath.StartsWith(folder));
        (await check.Playlists.SingleAsync()).DownloadFolder.Should().Be(Path.Combine(folder, "Lectures"));
    }

    private sealed class FailingSave : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("disk full");
    }

    // ===== Paths in a folder =====

    [Theory]
    [InlineData(@"D:\Library\Speaker\a.mp4", @"D:\Library\Speaker", @"D:\Library\New", true, @"D:\Library\New\a.mp4")]
    [InlineData(@"d:/library/speaker/Sub/a.mp4", @"D:\Library\Speaker", @"D:\Library\New", true, @"D:\Library\New/Sub/a.mp4")]
    [InlineData(@"D:\Library\Speaker", @"D:\Library\Speaker\", @"D:\Library\New", true, @"D:\Library\New")]
    [InlineData(@"D:\Library\Speaker 2\a.mp4", @"D:\Library\Speaker", @"D:\Library\New", true, null)]
    [InlineData(@"D:\Library\Speakers", @"D:\Library\Speaker", @"D:\Library\New", true, null)]
    [InlineData("/home/me/Library/Speaker/a.mp4", "/home/me/Library/Speaker", "/home/me/Library/New", false, "/home/me/Library/New/a.mp4")]
    [InlineData("/home/me/Library/speaker/a.mp4", "/home/me/Library/Speaker", "/home/me/Library/New", false, null)]
    [InlineData(null, "/home/me/Library/Speaker", "/home/me/Library/New", false, null)]
    public void MovedPath_ShouldFollowTheFolderOnly(string? stored, string from, string to, bool windows, string? expected) =>
        LibraryRename.MovedPath(stored, from, to, windows).Should().Be(expected);

    [Fact]
    public void RunningWorkOf_ShouldKeepOnlyDownloadsThatCanStillWrite()
    {
        MakeItOffline.Avalonia.Models.DownloadItem Item(string url, MakeItOffline.Avalonia.Models.DownloadStatus status) =>
            new() { Url = url, Status = status, SaveFolder = "/saves" };
        var queue = new[]
        {
            Item("queued", MakeItOffline.Avalonia.Models.DownloadStatus.Queued),
            Item("downloading", MakeItOffline.Avalonia.Models.DownloadStatus.Downloading),
            Item("paused", MakeItOffline.Avalonia.Models.DownloadStatus.Paused),
            Item("complete", MakeItOffline.Avalonia.Models.DownloadStatus.Complete),
            Item("failed", MakeItOffline.Avalonia.Models.DownloadStatus.Failed),
            Item("cancelled", MakeItOffline.Avalonia.Models.DownloadStatus.Cancelled)
        };

        var running = MakeItOffline.Avalonia.ViewModels.SubscriptionsViewModel.RunningWorkOf(queue, checkRunning: true);

        running.CheckRunning.Should().BeTrue();
        running.Downloads.Select(d => d.Url).Should().Equal("queued", "downloading", "paused");
        running.Downloads.Should().OnlyContain(d => d.SaveFolder == "/saves");
    }

    public void Dispose()
    {
        _connection.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task AnOldCopyThatWaitsInTheFolder_ShouldBeFoundInTheNewOne()
    {
        var (channelId, videoId, folder) = await SeedChannelAsync();
        var media = Path.Combine(folder, "Talk [aaaaaaaaaaa].mp4");
        File.Move(media, media + ".old");
        await using (var context = _factory.CreateDbContext())
        {
            context.RedownloadCopies.Add(new RedownloadCopy
            {
                VideoId = videoId,
                StartedUtc = DateTime.UtcNow,
                Status = DownloadStatus.Complete,
                FilePath = media,
                SetAside = [new SetAsideFile(media, media + ".old", media + " (2).mp4")]
            });
            await context.SaveChangesAsync();
        }

        var result = await Rename().RenameChannelAsync(channelId, "New name", Request());

        await using var after = _factory.CreateDbContext();
        var copy = await after.RedownloadCopies.SingleAsync();
        var moved = Path.Combine(result.Folder, Path.GetFileName(media));
        copy.FilePath.Should().Be(moved);
        copy.SetAside.Should().Equal(new SetAsideFile(moved, moved + ".old", moved + " (2).mp4"));
        File.Exists(moved + ".old").Should().BeTrue();
    }
}
