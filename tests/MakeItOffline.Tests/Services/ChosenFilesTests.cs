using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>Video and audio files dropped on the window become videos of the library (Tartube: drop on the Videos tab).</summary>
public sealed class ChosenFilesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "ChosenFiles", Guid.NewGuid().ToString("N"));
    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly TestDbContextFactory _factory;

    public ChosenFilesTests()
    {
        Directory.CreateDirectory(_root);
        _connection.Open();
        _factory = new TestDbContextFactory(new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options);
        using var context = _factory.CreateDbContext();
        context.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _connection.Dispose();
        Directory.Delete(_root, true);
    }

    private string Write(string name, string text = "media")
    {
        var path = Path.GetFullPath(Path.Combine(_root, name));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private async Task<int> SaveAsync<T>(T entity, Func<T, int> id) where T : class
    {
        await using var context = _factory.CreateDbContext();
        context.Add(entity);
        await context.SaveChangesAsync();
        return id(entity);
    }

    private async Task<ChosenFilesResult> AddAsync(IReadOnlyList<string> files, int? folderId = null, bool favorite = false)
    {
        await using var context = _factory.CreateDbContext();
        return await new FileScannerService(context, readLength: (_, _) => Task.FromResult<TimeSpan?>(TimeSpan.FromMinutes(3)))
            .AddFilesAsync(files, new NewVideoFiles([Path.Combine(_root, "Library")]), folderId, favorite);
    }

    private async Task<List<Video>> VideosAsync()
    {
        await using var context = _factory.CreateDbContext();
        return await context.Videos.AsNoTracking().OrderBy(v => v.Id).ToListAsync();
    }

    [Fact]
    public async Task Files_AreAddedWhereTheyAre_WithTheirThumbnailLengthAndFolder()
    {
        var folder = await SaveAsync(new Folder { Name = "Talks" }, f => f.Id);
        var file = Write("Desktop/My talk.mp4", "12345");
        var thumbnail = Write("Desktop/My talk.jpg");
        var neighbour = Write("Desktop/Another.mp4");

        var result = await AddAsync([file, file], folder, favorite: true);

        result.Added.Should().ContainSingle();
        var video = (await VideosAsync()).Should().ContainSingle("only the chosen file is added, not {0}", neighbour).Subject;
        video.Title.Should().Be("My talk");
        video.FilePath.Should().Be(file);
        video.Url.Should().BeEmpty();
        video.ThumbnailFilePath.Should().Be(thumbnail);
        video.Duration.Should().Be(TimeSpan.FromMinutes(3));
        video.FileSizeBytes.Should().Be(5);
        video.FolderId.Should().Be(folder);
        video.IsFavorite.Should().BeTrue();
        video.Status.Should().Be(DownloadStatus.Complete);
        File.Exists(file).Should().BeTrue();
    }

    [Fact]
    public async Task AFileOfTheLibrary_IsNotAddedAgain()
    {
        var file = Write("Talk.mp4");
        await SaveAsync(new Video { Title = "Talk", Url = "", FilePath = file, Status = DownloadStatus.Complete }, v => v.Id);

        var result = await AddAsync([file]);

        (result.There, result.Added.Count).Should().Be((1, 0));
        (await VideosAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task AFileOfAVideoWithoutOne_IsLinkedToIt()
    {
        var id = await SaveAsync(new Video { Title = "Talk", Url = "https://www.youtube.com/watch?v=aaaaaaaaaa0", Status = DownloadStatus.Queued }, v => v.Id);
        var file = Write("Renamed [aaaaaaaaaa0].mp4");

        var result = await AddAsync([file]);

        result.Linked.Should().ContainSingle().Which.Id.Should().Be(id);
        var video = (await VideosAsync()).Should().ContainSingle().Subject;
        video.FilePath.Should().Be(file);
        video.Status.Should().Be(DownloadStatus.Complete);
        video.Title.Should().Be("Talk");
    }

    [Fact]
    public async Task ACopyOfAVideoWithItsFile_IsNotAdded_AndDoesNotReplaceIt()
    {
        var own = Write("Library/Talk [aaaaaaaaaa0].mp4");
        await SaveAsync(new Video { Title = "Talk", Url = "https://www.youtube.com/watch?v=aaaaaaaaaa0", FilePath = own, Status = DownloadStatus.Complete }, v => v.Id);

        var result = await AddAsync([Write("Copy [aaaaaaaaaa0].mp4")]);

        result.There.Should().Be(1);
        (await VideosAsync()).Single().FilePath.Should().Be(own);
    }

    [Fact]
    public async Task ARunningDownload_KeepsItsOwnFile()
    {
        await SaveAsync(new Video { Title = "Talk", Url = "https://www.youtube.com/watch?v=aaaaaaaaaa0", Status = DownloadStatus.Downloading }, v => v.Id);

        var result = await AddAsync([Write("Talk [aaaaaaaaaa0].mp4")]);

        result.There.Should().Be(1);
        (await VideosAsync()).Single().FilePath.Should().BeNull();
    }

    [Fact]
    public async Task AFileOfTheSameNameAsAnotherVideo_IsStillAdded()
    {
        await SaveAsync(new Video { Title = "Talk", Url = "https://www.youtube.com/watch?v=aaaaaaaaaa0", Status = DownloadStatus.Queued }, v => v.Id);

        (await AddAsync([Write("Talk.mp4")])).Added.Should().ContainSingle();

        (await VideosAsync()).Should().HaveCount(2);
    }

    [Fact]
    public async Task AFileInAChannelsFolder_GoesToThatChannel()
    {
        var folder = Path.Combine(_root, "Chan");
        var channel = await SaveAsync(new Channel { Name = "Chan", Url = "https://www.youtube.com/@chan", DownloadFolder = folder }, c => c.Id);

        await AddAsync([Write("Chan/Talk.mp4")]);

        (await VideosAsync()).Single().ChannelId.Should().Be(channel);
    }

    [Fact]
    public async Task GoneUnfinishedAndOtherFiles_AreCounted_AndTheRestIsAdded()
    {
        var result = await AddAsync([Path.Combine(_root, "Gone.mp4"), Write("Talk.f137.mp4"), Write("Notes.txt"), Write("Song.mp3")]);

        (result.Failed, result.Added.Count).Should().Be((3, 1));
        (await VideosAsync()).Single().Title.Should().Be("Song");
    }

    [Fact]
    public void DroppedFiles_AreOnlyVideoAndAudioFiles() =>
        UrlDropParser.MediaFiles([@"C:\a\Talk.MP4", @"C:\a\Talk.MP4", @"C:\a\links.txt", @"C:\a\Song.opus"])
            .Should().Equal(@"C:\a\Talk.MP4", @"C:\a\Song.opus");

    [Fact]
    public async Task TheLibrary_ShowsTheNewVideoByItsTitle_AndSaysWhatHappened()
    {
        await SaveAsync(new Video { Title = "Older", Url = "https://www.youtube.com/watch?v=aaaaaaaaaa1" }, v => v.Id);
        var library = new LibraryViewModel(new VideoRepository(_factory), _factory) { LengthReader = _ => null };
        await TestWait.ForIdleAsync(library);

        await library.AddChosenFilesAsync([Write("Talk.mp4"), Path.Combine(_root, "Gone.mp4")], toOpenFolder: true);
        await TestWait.ForIdleAsync(library);

        library.SearchQuery.Should().Be("Talk");
        library.ActionResult.Should().Be("Files added to the library: 1. Files that could not be added: 1. The log has the reason.");
        library.IsActionError.Should().BeFalse();
    }

    [Fact]
    public async Task TheLibrary_PutsThemInTheOpenFolder()
    {
        var id = await SaveAsync(new Folder { Name = "Talks" }, f => f.Id);
        var library = new LibraryViewModel(new VideoRepository(_factory), _factory) { LengthReader = _ => null };
        await library.FolderTreeViewModel!.LoadFoldersCommand.ExecuteAsync(null);
        library.FolderTreeViewModel.SelectedFolder = library.FolderTreeViewModel.RootFolders.Single(f => f.Id == id);
        await TestWait.ForIdleAsync(library);

        await library.AddChosenFilesAsync([Write("Talk.mp4")], toOpenFolder: true);
        await library.AddChosenFilesAsync([Write("Song.mp3")], toOpenFolder: false);
        await TestWait.ForIdleAsync(library);

        (await VideosAsync()).Select(v => (v.Title, v.FolderId)).Should().Equal(("Talk", id), ("Song", null));
    }
}
