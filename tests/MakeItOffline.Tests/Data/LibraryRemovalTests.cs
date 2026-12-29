using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Data;

/// <summary>
/// Removing a channel or playlist removes its library entries; files on disk stay unless asked to delete them too.
/// </summary>
public sealed class LibraryRemovalTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _factory;
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"mio-removal-{Guid.NewGuid():N}.mp4");
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", $"removal-{Guid.NewGuid():N}")).FullName;
    private readonly FakeTrash _trash = new();

    public LibraryRemovalTests()
    {
        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        File.WriteAllBytes(_file, new byte[8]);
    }

    [Fact]
    public async Task RemoveChannel_ShouldKeepVideosThatAreInAPlaylist()
    {
        var channel = Channel("Remove me");
        var onlyHere = Video(channel, null);
        var shared = Video(channel, _file);
        var playlist = new Playlist { Url = "https://youtube.com/playlist?list=PL", Name = "Mixed", Channel = channel, CreatedAt = DateTime.UtcNow };
        _context.Playlists.Add(playlist);
        _context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = shared, AddedAt = DateTime.UtcNow });
        await _context.SaveChangesAsync();
        _context.WatchHistories.Add(new WatchHistory { VideoId = shared.Id, IsWatched = true, LastWatchedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow });
        await _context.SaveChangesAsync();

        (await Removal().RemoveChannelAsync(channel.Id)).Should().Be(1);

        await using var check = _factory.CreateDbContext();
        var kept = await check.Videos.SingleAsync();
        (kept.Id, kept.ChannelId, kept.FilePath).Should().Be((shared.Id, null, _file));
        (await check.PlaylistVideos.CountAsync()).Should().Be(1);
        (await check.WatchHistories.SingleAsync()).IsWatched.Should().BeTrue();
        onlyHere.Id.Should().NotBe(kept.Id);
    }

    [Fact]
    public async Task RemoveChannel_ShouldRemoveItsEntriesButKeepFilesAndOtherChannels()
    {
        var channel = Channel("Remove me");
        var other = Channel("Keep me");
        var video = Video(channel, _file);
        var kept = Video(other, null);
        var playlist = new Playlist { Url = "https://youtube.com/playlist?list=PL", Name = "Mixed", Channel = channel, CreatedAt = DateTime.UtcNow };
        _context.Playlists.Add(playlist);
        _context.SubtitleFiles.Add(new SubtitleFile { Video = video, LanguageCode = "ar", FilePath = "a.vtt", Format = "vtt" });
        await _context.SaveChangesAsync();
        _context.WatchHistories.Add(new WatchHistory { VideoId = video.Id, LastWatchedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow });
        await _context.SaveChangesAsync();

        var removed = await Removal().RemoveChannelAsync(channel.Id);

        removed.Should().Be(1);
        await using var check = _factory.CreateDbContext();
        (await check.Channels.Select(c => c.Name).ToListAsync()).Should().Equal("Keep me");
        (await check.Videos.Select(v => v.Id).ToListAsync()).Should().Equal(kept.Id);
        (await check.SubtitleFiles.CountAsync()).Should().Be(0);
        (await check.WatchHistories.CountAsync()).Should().Be(0);
        (await check.Playlists.SingleAsync()).ChannelId.Should().BeNull("the playlist stays, just without its channel");
        File.Exists(_file).Should().BeTrue("files on disk are never deleted");
    }

    [Fact]
    public async Task RemoveChannelAndPlaylist_ShouldTakeOnlyTheRemovedVideosOffTheQueue()
    {
        var channel = Channel("Remove me");
        var ofChannel = Video(channel, null);
        var onlyInPlaylist = Video(null, null);
        ofChannel.Url = "https://example.org/channel";
        onlyInPlaylist.Url = "https://example.org/playlist";
        var playlist = new Playlist { Url = "https://youtube.com/playlist?list=PL", Name = "Mixed", CreatedAt = DateTime.UtcNow };
        _context.Playlists.Add(playlist);
        _context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = ofChannel, AddedAt = DateTime.UtcNow });
        _context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = onlyInPlaylist, AddedAt = DateTime.UtcNow });
        await _context.SaveChangesAsync();
        var left = new List<string>();
        var removal = new LibraryRemoval(_factory, new Mock<ILoggerService>().Object, urls =>
        {
            left.AddRange(urls);
            return Task.CompletedTask;
        });

        await removal.RemovePlaylistAsync(playlist.Id);
        left.Should().Equal("https://example.org/playlist");
        await removal.RemoveChannelAsync(channel.Id);
        left.Should().Equal("https://example.org/playlist", "https://example.org/channel");
    }

    [Fact]
    public async Task RemovePlaylist_ShouldKeepVideosThatBelongToAChannelOrAnotherPlaylist()
    {
        var channel = Channel("Channel");
        var channelVideo = Video(channel, _file);
        var onlyHere = Video(null, null);
        var shared = Video(null, null);
        var playlist = new Playlist { Url = "https://youtube.com/playlist?list=A", Name = "Remove me", CreatedAt = DateTime.UtcNow };
        var otherPlaylist = new Playlist { Url = "https://youtube.com/playlist?list=B", Name = "Keep me", CreatedAt = DateTime.UtcNow };
        _context.Playlists.AddRange(playlist, otherPlaylist);
        foreach (var video in new[] { channelVideo, onlyHere, shared })
            _context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = video, AddedAt = DateTime.UtcNow });
        _context.PlaylistVideos.Add(new PlaylistVideo { Playlist = otherPlaylist, Video = shared, AddedAt = DateTime.UtcNow });
        await _context.SaveChangesAsync();

        var removed = await Removal().RemovePlaylistAsync(playlist.Id);

        removed.Should().Be(1);
        await using var check = _factory.CreateDbContext();
        (await check.Playlists.Select(p => p.Name).ToListAsync()).Should().Equal("Keep me");
        (await check.Videos.Select(v => v.Id).OrderBy(id => id).ToListAsync()).Should().Equal(new[] { channelVideo.Id, shared.Id }.Order());
        (await check.PlaylistVideos.CountAsync()).Should().Be(1);
        File.Exists(_file).Should().BeTrue();
    }

    [Fact]
    public async Task RemoveChannelWithFiles_ShouldDeleteItsFilesAndItsFolderOnceEmpty()
    {
        var folder = Folder("Channel A");
        var file = Write(folder, "Talk.mp4");
        var subtitles = Write(folder, "Talk.en.vtt");
        var dub = Write(folder, "Talk.es.m4a");
        var channel = Channel("Remove me");
        channel.DownloadFolder = folder;
        Video(channel, file);
        await _context.SaveChangesAsync();

        (await Removal().PlanSourceAsync(true, channel.Id, Remover()))!.Summary.FileCount.Should().Be(3);
        var result = await RemoveAsync(true, channel.Id);

        result.Removed.Should().BeTrue();
        result.Files.RemovedIds.Should().HaveCount(1);
        _trash.Trashed.Should().BeEquivalentTo(new[] { file, subtitles, dub });
        Directory.Exists(folder).Should().BeFalse("its folder is deleted once nothing is left in it");
        await using var check = _factory.CreateDbContext();
        (await check.Channels.CountAsync()).Should().Be(0);
        (await check.Videos.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task RemoveChannelWithFiles_ShouldKeepTheChannelAndThatVideoWhenAFileCannotBeDeleted()
    {
        var folder = Folder("Channel B");
        var gone = Write(folder, "One.mp4");
        var inUse = Write(folder, "Two.mp4");
        var channel = Channel("Keep me for now");
        channel.DownloadFolder = folder;
        Video(channel, gone);
        var kept = Video(channel, inUse);
        await _context.SaveChangesAsync();
        _trash.Refuse.Add(inUse);

        var result = await RemoveAsync(true, channel.Id);

        result.Removed.Should().BeFalse("removing again later can finish the job");
        result.Files.Problems.Should().ContainSingle();
        File.Exists(gone).Should().BeFalse();
        File.Exists(inUse).Should().BeTrue();
        Directory.Exists(folder).Should().BeTrue();
        await using var check = _factory.CreateDbContext();
        (await check.Channels.Select(c => c.Id).ToListAsync()).Should().Equal(channel.Id);
        (await check.Videos.Select(v => v.Id).ToListAsync()).Should().Equal(kept.Id);
    }

    [Fact]
    public async Task RemoveChannelWithFiles_ShouldKeepAFolderWithOtherFilesAndNeverTheDownloadFolder()
    {
        var folder = Folder("Channel C");
        var file = Write(folder, "Talk.mp4");
        var notOurs = Write(folder, "notes.txt");
        var channel = Channel("Own folder");
        channel.DownloadFolder = folder;
        Video(channel, file);
        var second = Channel("Download folder");
        second.DownloadFolder = _root;
        Video(second, Write(_root, "Loose.mp4"));
        await _context.SaveChangesAsync();

        (await RemoveAsync(true, channel.Id)).Removed.Should().BeTrue();
        (await RemoveAsync(true, second.Id)).Removed.Should().BeTrue();

        File.Exists(notOurs).Should().BeTrue("only files of its videos are deleted");
        Directory.Exists(folder).Should().BeTrue();
        Directory.Exists(_root).Should().BeTrue("the download folder is never deleted, even when empty");
    }

    [Fact]
    public async Task RemovePlaylistWithFiles_ShouldDeleteOnlyTheFilesOfVideosThatLeaveTheLibrary()
    {
        var folder = Folder("Playlist");
        var channel = Channel("Channel");
        var channelVideo = Video(channel, Write(folder, "Of the channel.mp4"));
        var onlyHere = Video(null, Write(folder, "Only here.mp4"));
        var shared = Video(null, Write(folder, "Shared.mp4"));
        var playlist = new Playlist { Url = "https://youtube.com/playlist?list=A", Name = "Remove me", DownloadFolder = folder, CreatedAt = DateTime.UtcNow };
        var otherPlaylist = new Playlist { Url = "https://youtube.com/playlist?list=B", Name = "Keep me", CreatedAt = DateTime.UtcNow };
        _context.Playlists.AddRange(playlist, otherPlaylist);
        foreach (var video in new[] { channelVideo, onlyHere, shared })
            _context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = video, AddedAt = DateTime.UtcNow });
        _context.PlaylistVideos.Add(new PlaylistVideo { Playlist = otherPlaylist, Video = shared, AddedAt = DateTime.UtcNow });
        await _context.SaveChangesAsync();

        (await Removal().PlanSourceAsync(false, playlist.Id, Remover()))!.Summary.FileCount.Should().Be(1);
        var result = await RemoveAsync(false, playlist.Id);

        result.Removed.Should().BeTrue();
        _trash.Trashed.Should().Equal(onlyHere.FilePath);
        File.Exists(channelVideo.FilePath).Should().BeTrue();
        File.Exists(shared.FilePath).Should().BeTrue();
        await using var check = _factory.CreateDbContext();
        (await check.Playlists.Select(p => p.Name).ToListAsync()).Should().Equal("Keep me");
        (await check.Videos.Select(v => v.Id).OrderBy(id => id).ToListAsync()).Should().Equal(new[] { channelVideo.Id, shared.Id }.Order());
    }

    [Fact]
    public async Task ChannelRemoval_ShouldKeepPlaylistVideosAndTheCompanionsOfSharedDownloads()
    {
        var folder = Folder("Shared");
        var channel = Channel("Source");
        var inPlaylist = Video(channel, Write(folder, "Listed.mp4"));
        var playlist = new Playlist { Name = "Keep", Url = "https://youtube.com/playlist?list=P", Channel = channel };
        _context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = inPlaylist });
        var duplicate = Video(channel, Write(folder, "Copy.mp4"));
        Video(Channel("Other"), duplicate.FilePath);
        var dub = Write(folder, "Copy.es.webm");
        var sub = Write(folder, "Copy.fr.srt");
        await _context.SaveChangesAsync();

        var plan = await Removal().PlanSourceAsync(true, channel.Id, Remover());
        plan!.Summary.FileCount.Should().Be(0);
        (await Removal().RemoveSourceAsync(plan, Remover(), _root)).Removed.Should().BeTrue();

        _trash.Trashed.Should().BeEmpty();
        File.Exists(dub).Should().BeTrue();
        File.Exists(sub).Should().BeTrue();
        await using var check = _factory.CreateDbContext();
        (await check.Videos.SingleAsync(v => v.Id == inPlaylist.Id)).ChannelId.Should().BeNull();
        (await check.PlaylistVideos.SingleAsync()).VideoId.Should().Be(inPlaylist.Id);
    }

    [Fact]
    public async Task Confirmation_ShouldNotIncludeNewVideosOrFiles()
    {
        var folder = Folder("Changing");
        var channel = Channel("Changing");
        Video(channel, Write(folder, "First.mp4"));
        await _context.SaveChangesAsync();
        var plan = await Removal().PlanSourceAsync(true, channel.Id, Remover());
        Video(channel, Write(folder, "Second.mp4"));
        await _context.SaveChangesAsync();
        (await Removal().RemoveSourceAsync(plan!, Remover(), _root)).Removed.Should().BeFalse();
        _trash.Trashed.Should().BeEmpty();

        var updated = await Removal().PlanSourceAsync(true, channel.Id, Remover());
        var sub = Write(folder, "First.ar.srt");
        (await Removal().RemoveSourceAsync(updated!, Remover(), _root)).Removed.Should().BeFalse();
        File.Exists(sub).Should().BeTrue();
    }

    [Fact]
    public async Task SharedEmptyFolder_ShouldStayUntilTheLastChannelIsRemoved()
    {
        var folder = Folder("Common");
        var first = Channel("First");
        first.DownloadFolder = folder;
        var second = Channel("Common");
        await _context.SaveChangesAsync();
        (await RemoveAsync(true, first.Id)).FolderDeleted.Should().BeFalse();
        Directory.Exists(folder).Should().BeTrue();
        var plan = await Removal().PlanSourceAsync(true, second.Id, Remover(), downloadFolder: _root);
        (await Removal().RemoveSourceAsync(plan!, Remover(), _root)).FolderDeleted.Should().BeTrue();
    }

    [Fact]
    public async Task EmptySubfolders_ShouldNotBeDeletedRecursively()
    {
        var channel = Channel("Empty");
        channel.DownloadFolder = Folder("Source");
        var nested = Folder(Path.Combine("Source", "My empty directory"));
        await _context.SaveChangesAsync();
        (await RemoveAsync(true, channel.Id)).FolderDeleted.Should().BeFalse();
        Directory.Exists(nested).Should().BeTrue();
    }

    [Fact]
    public async Task SourceRemovalDialog_ShouldRequireConfirmationAndAllowRetryAfterFailure()
    {
        var channel = Channel("Confirm me");
        var file = Write(Folder("Confirm"), "Talk.mp4");
        Video(channel, file);
        await _context.SaveChangesAsync();
        bool? removed = null;
        var dialog = new SourceRemovalViewModel(() => _factory, new Mock<ILoggerService>().Object, () => _root,
            (_, success) => { removed = success; return Task.CompletedTask; }, _trash);
        await dialog.RequestCommand.ExecuteAsync(channel);
        dialog.Ready.Should().BeTrue();
        dialog.CancelCommand.Execute(null);
        await dialog.ConfirmCommand.ExecuteAsync(null);
        _trash.Trashed.Should().BeEmpty();
        removed.Should().BeNull();

        _trash.Refuse.Add(file);
        await dialog.RequestCommand.ExecuteAsync(channel);
        await dialog.ConfirmCommand.ExecuteAsync(null);
        removed.Should().BeFalse();
        dialog.HasError.Should().BeTrue();
        dialog.Ready.Should().BeFalse();
        dialog.CancelCommand.Execute(null);

        _trash.Refuse.Clear();
        await dialog.RequestCommand.ExecuteAsync(channel);
        await dialog.ConfirmCommand.ExecuteAsync(null);
        removed.Should().BeTrue();
        dialog.IsOpen.Should().BeFalse();
        _trash.Trashed.Should().Equal(file);
    }

    [Fact]
    public async Task SourceRemoval_WithoutAsking_ShouldRemoveTheSourceAndItsFiles()
    {
        var channel = Channel("No question");
        var file = Write(Folder("No question"), "Talk.mp4");
        Video(channel, file);
        await _context.SaveChangesAsync();
        var dialog = new SourceRemovalViewModel(() => _factory, new Mock<ILoggerService>().Object, () => _root, (_, _) => Task.CompletedTask, _trash);

        await dialog.RemoveWithoutAskingAsync(channel);

        dialog.IsOpen.Should().BeFalse();
        _trash.Trashed.Should().Equal(file);
        await using var check = _factory.CreateDbContext();
        (await check.Channels.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task SourceRemoval_WithoutAsking_ShouldNotAnswerTheQuestionOfAnotherSource()
    {
        var asked = Channel("Asked");
        var file = Write(Folder("Asked"), "Talk.mp4");
        Video(asked, file);
        var other = Channel("Other");
        Video(other, Write(Folder("Other"), "Talk.mp4"));
        await _context.SaveChangesAsync();
        var dialog = new SourceRemovalViewModel(() => _factory, new Mock<ILoggerService>().Object, () => _root, (_, _) => Task.CompletedTask, _trash);
        await dialog.RequestCommand.ExecuteAsync(asked);

        await dialog.RemoveWithoutAskingAsync(other);

        _trash.Trashed.Should().BeEmpty();
        dialog.IsOpen.Should().BeTrue();
        dialog.SourceName.Should().Be("Asked");
        dialog.Ready.Should().BeTrue();
    }

    /// <summary>A check that adds a video while the channel is removed keeps the channel, and then its subfolder too.</summary>
    [Fact]
    public async Task EmptyFolder_WhenAChannelStays_ShouldSaySo_AndKeepItsSubfolder()
    {
        var folder = new Folder { Name = "Talks", CreatedAt = DateTime.UtcNow };
        var subfolder = new Folder { Name = "Old", ParentFolder = folder, CreatedAt = DateTime.UtcNow };
        _context.Folders.Add(subfolder);
        await _context.SaveChangesAsync();
        var channel = Channel("Inside");
        channel.LibraryFolderId = subfolder.Id;
        Video(channel, Write(Folder("Inside"), "Talk.mp4"));
        await _context.SaveChangesAsync();
        var remover = new LibraryVideoRemover(_factory, _trash, new Mock<ILoggerService>().Object, () => _root, leaveQueue: async _ =>
        {
            await using var checking = _factory.CreateDbContext();
            if (await checking.Videos.AnyAsync(v => v.Title == "Found now"))
                return;
            checking.Videos.Add(new Video { Url = "https://youtu.be/now", Title = "Found now", ChannelId = channel.Id, CreatedAt = DateTime.UtcNow });
            await checking.SaveChangesAsync();
        });
        LibraryFolderContents contents;
        await using (var context = _factory.CreateDbContext())
            contents = await LibraryFolderContents.ReadAsync(context, folder.Id);

        var problems = await contents.RemoveAsync(_factory, Removal(), remover, deleteFiles: true, _root);

        problems.Should().ContainSingle().Which.Should().Contain("Inside");
        await using var check = _factory.CreateDbContext();
        (await check.Folders.CountAsync()).Should().Be(2);
        (await check.Channels.SingleAsync()).LibraryFolderId.Should().Be(subfolder.Id);
    }

    [Fact]
    public async Task EmptyFolder_WithFiles_ShouldDeleteThem_AndKeepWhatCouldNotBeDeleted()
    {
        var folder = new Folder { Name = "Talks", CreatedAt = DateTime.UtcNow };
        _context.Folders.Add(folder);
        await _context.SaveChangesAsync();
        var channel = Channel("Inside");
        channel.LibraryFolderId = folder.Id;
        var ofChannel = Write(Folder("Inside"), "Talk.mp4");
        Video(channel, ofChannel);
        var own = Write(_root, "Own.mp4");
        Video(null, own).FolderId = folder.Id;
        Video(Channel("Outside"), Write(_root, "Outside.mp4"));
        await _context.SaveChangesAsync();

        _trash.Refuse.Add(own);
        (await EmptyAsync()).Should().ContainSingle();
        _trash.Trashed.Should().Equal(ofChannel);
        _trash.Refuse.Clear();
        (await EmptyAsync()).Should().BeEmpty();

        _trash.Trashed.Should().Equal(ofChannel, own);
        await using var check = _factory.CreateDbContext();
        (await check.Channels.Select(c => c.Name).ToListAsync()).Should().Equal("Outside");
        (await check.Videos.CountAsync()).Should().Be(1);
        (await check.Folders.CountAsync()).Should().Be(1);

        async Task<IReadOnlyList<string>> EmptyAsync()
        {
            await using var context = _factory.CreateDbContext();
            var contents = await LibraryFolderContents.ReadAsync(context, folder.Id);
            return await contents.RemoveAsync(_factory, Removal(), Remover(), deleteFiles: true, _root);
        }
    }

    [Fact]
    public async Task EmptyFolder_ShouldDeleteAFileOfTwoOfItsChannels_AndKeepOneThatAVideoOutsideUses()
    {
        var folder = new Folder { Name = "Talks", CreatedAt = DateTime.UtcNow };
        _context.Folders.Add(folder);
        await _context.SaveChangesAsync();
        var (first, second) = (Channel("First"), Channel("Second"));
        first.LibraryFolderId = second.LibraryFolderId = folder.Id;
        var shared = Write(_root, "Shared.mp4");
        Video(first, shared);
        Video(second, shared);
        var outside = Write(_root, "Outside.mp4");
        Video(second, outside);
        Video(Channel("Outside"), outside);
        await _context.SaveChangesAsync();

        LibraryFolderContents contents;
        await using (var context = _factory.CreateDbContext())
            contents = await LibraryFolderContents.ReadAsync(context, folder.Id);
        (await contents.RemoveAsync(_factory, Removal(), Remover(), deleteFiles: true, _root)).Should().BeEmpty();

        _trash.Trashed.Should().Equal(shared);
        await using var check = _factory.CreateDbContext();
        (await check.Channels.Select(c => c.Name).ToListAsync()).Should().Equal("Outside");
    }

    [Fact]
    public async Task RemovingSomethingAlreadyGone_ShouldDoNothing()
    {
        (await Removal().RemoveChannelAsync(999)).Should().Be(0);
        (await Removal().RemovePlaylistAsync(999)).Should().Be(0);
        (await Removal().PlanSourceAsync(true, 999, Remover())).Should().BeNull();
        (await Removal().PlanSourceAsync(false, 999, Remover())).Should().BeNull();
    }

    private async Task<ContainerRemovalResult> RemoveAsync(bool channel, int id)
    {
        var plan = await Removal().PlanSourceAsync(channel, id, Remover());
        return await Removal().RemoveSourceAsync(plan!, Remover(), _root);
    }

    private LibraryRemoval Removal() => new(_factory, new Mock<ILoggerService>().Object);

    private LibraryVideoRemover Remover() => new(_factory, _trash, new Mock<ILoggerService>().Object, () => _root);

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    private static string Write(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, new byte[8]);
        return path;
    }

    private Channel Channel(string name)
    {
        var channel = new Channel { Url = $"https://youtube.com/@{Guid.NewGuid():N}", Name = name, CreatedAt = DateTime.UtcNow };
        _context.Channels.Add(channel);
        return channel;
    }

    private Video Video(Channel? channel, string? path)
    {
        var video = new Video { Url = $"https://youtu.be/{Guid.NewGuid():N}", Title = "Video", Channel = channel, FilePath = path, CreatedAt = DateTime.UtcNow };
        _context.Videos.Add(video);
        return video;
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
        File.Delete(_file);
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}
