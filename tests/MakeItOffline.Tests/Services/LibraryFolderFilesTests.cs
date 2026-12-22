using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>Moving the files of videos along with their library folder (LI4).</summary>
public sealed class LibraryFolderFilesTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly string _downloads = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", $"folder-files-{Guid.NewGuid():N}");
    private readonly LibraryFolderFiles _files;

    public LibraryFolderFilesTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        Directory.CreateDirectory(_downloads);
        _files = new LibraryFolderFiles(_factory, () => _downloads, Mock.Of<ILoggerService>());
    }

    public void Dispose()
    {
        _connection.Dispose();
        if (Directory.Exists(_downloads))
            Directory.Delete(_downloads, recursive: true);
    }

    private string MakeFile(string relative, string text = "video")
    {
        var path = Path.Combine(_downloads, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private async Task<int> AddFolderAsync(string name, int? parent = null)
    {
        await using var context = _factory.CreateDbContext();
        var folder = new Folder { Name = name, ParentFolderId = parent };
        context.Folders.Add(folder);
        await context.SaveChangesAsync();
        return folder.Id;
    }

    private async Task<int> AddVideoAsync(string title, string? file, Action<Video>? change = null)
    {
        await using var context = _factory.CreateDbContext();
        var video = new Video { Url = $"https://example.com/{Guid.NewGuid():N}", Title = title, FilePath = file, Status = DownloadStatus.Complete, CreatedAt = DateTime.UtcNow };
        change?.Invoke(video);
        context.Videos.Add(video);
        await context.SaveChangesAsync();
        return video.Id;
    }

    private async Task<Video> FindAsync(int id)
    {
        await using var context = _factory.CreateDbContext();
        return await context.Videos.Include(v => v.SubtitleFiles).AsNoTracking().SingleAsync(v => v.Id == id);
    }

    [Fact]
    public async Task FolderFor_ShouldFollowTheParents_AndStayInTheDownloadFolder()
    {
        var music = await AddFolderAsync("Music");
        var live = await AddFolderAsync("Live", music);
        var odd = await AddFolderAsync("../../odd", music);

        (await _files.FolderForAsync(live)).Should().Be(Path.Combine(_downloads, "Music", "Live"));
        var oddPath = Path.GetFullPath((await _files.FolderForAsync(odd))!);
        Path.GetDirectoryName(oddPath).Should().Be(Path.Combine(_downloads, "Music"), "a name never leads out of its parent");
        (await _files.FolderForAsync(999)).Should().BeNull();
    }

    [Fact]
    public async Task Move_ShouldTakeTheVideoAndItsFiles()
    {
        var music = await AddFolderAsync("Music");
        var file = MakeFile("Channel/Song.mp4");
        var info = MakeFile("Channel/Song.info.json", "{}");
        var subtitle = MakeFile("Channel/Song.en.vtt", "WEBVTT");
        var other = MakeFile("Channel/Other.mp4");
        var id = await AddVideoAsync("Song", file, v =>
        {
            v.InfoJsonPath = info;
            v.IsTemporary = true;
            v.SubtitleFiles.Add(new SubtitleFile { LanguageCode = "en", Format = "vtt", FilePath = subtitle });
        });

        var result = await _files.MoveAsync([id], music);

        result.Problems.Should().BeEmpty();
        result.Moved.Should().Be(1);
        var video = await FindAsync(id);
        video.FilePath.Should().Be(Path.Combine(_downloads, "Music", "Song.mp4"));
        video.InfoJsonPath.Should().Be(Path.Combine(_downloads, "Music", "Song.info.json"));
        video.SubtitleFiles.Single().FilePath.Should().Be(Path.Combine(_downloads, "Music", "Song.en.vtt"));
        video.IsTemporary.Should().BeFalse("a video put in a library folder is kept");
        new[] { video.FilePath!, video.InfoJsonPath!, video.SubtitleFiles.Single().FilePath! }.Should().OnlyContain(p => File.Exists(p));
        new[] { file, info, subtitle }.Should().OnlyContain(p => !File.Exists(p));
        File.Exists(other).Should().BeTrue();
    }

    [Fact]
    public async Task Move_ShouldNeverOverwriteAFile()
    {
        var music = await AddFolderAsync("Music");
        var file = MakeFile("Channel/Song.mp4", "mine");
        var there = MakeFile("Music/Song.mp4", "theirs");
        var free = MakeFile("Channel/Free.mp4");
        var taken = await AddVideoAsync("Song", file);
        var moves = await AddVideoAsync("Free", free);

        var result = await _files.MoveAsync([taken, moves], music);

        result.Moved.Should().Be(1, "one problem does not stop the others");
        result.Problems.Should().ContainSingle().Which.Should().StartWith("Song: ");
        (await FindAsync(taken)).FilePath.Should().Be(file);
        File.ReadAllText(file).Should().Be("mine");
        File.ReadAllText(there).Should().Be("theirs");
    }

    [Fact]
    public async Task Move_ShouldLeaveVideosWithoutAFileOrAlreadyThere()
    {
        var music = await AddFolderAsync("Music");
        var there = MakeFile("Music/Song.mp4");
        var gone = Path.Combine(_downloads, "Channel", "Gone.mp4");
        int[] ids = [await AddVideoAsync("Song", there), await AddVideoAsync("Gone", gone), await AddVideoAsync("Never", null)];

        var result = await _files.MoveAsync(ids, music);

        result.Moved.Should().Be(0);
        result.Problems.Should().BeEmpty();
        File.Exists(there).Should().BeTrue();
        (await FindAsync(ids[1])).FilePath.Should().Be(gone);
    }

    [Fact]
    public async Task Move_ToAFolderThatIsGone_ShouldDoNothing()
    {
        var file = MakeFile("Song.mp4");
        var id = await AddVideoAsync("Song", file);

        (await _files.MoveAsync([id], 999)).Moved.Should().Be(0);
        File.Exists(file).Should().BeTrue();
    }
}
