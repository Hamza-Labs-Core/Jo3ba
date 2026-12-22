using System;
using System.Collections.Generic;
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

/// <summary>A Recycle Bin for tests: deletes the file and remembers it; a path in <see cref="Refuse"/> fails.</summary>
internal sealed class FakeTrash : IFileTrash
{
    public List<string> Trashed { get; } = new();
    public HashSet<string> Refuse { get; } = new(StringComparer.OrdinalIgnoreCase);
    public TrashOutcome Outcome { get; set; } = TrashOutcome.Trashed;

    public TrashOutcome Delete(string path)
    {
        if (Refuse.Contains(path))
            throw new IOException("The file is in use.");
        File.Delete(path);
        Trashed.Add(path);
        return Outcome;
    }
}

public sealed class LibraryVideoRemoverTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly FakeTrash _trash = new();
    private readonly Mock<ILoggerService> _logger = new();
    private readonly LibraryVideoRemover _remover;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", $"remove-{Guid.NewGuid():N}");

    public LibraryVideoRemoverTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        Directory.CreateDirectory(_folder);
        _remover = new LibraryVideoRemover(_factory, _trash, _logger.Object, () => _folder);
    }

    public void Dispose()
    {
        _connection.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task Remove_ShouldTakeTheDownloadsOffTheQueueFirst_ExceptOfAnAddressAnotherVideoKeeps()
    {
        var alone = await AddAsync("Alone", null, v => v.Url = "https://example.org/alone");
        var twice = await AddAsync("Twice", null, v => v.Url = "https://example.org/twice");
        await AddAsync("Twice again", null, v => v.Url = "https://example.org/twice");
        var left = new List<string>();
        var remover = new LibraryVideoRemover(_factory, _trash, _logger.Object, () => _folder, leaveQueue: async urls =>
        {
            await using var context = _factory.CreateDbContext();
            context.Videos.Count().Should().Be(3, "a download that still runs must find its video");
            left.AddRange(urls);
        });

        var result = await remover.RemoveAsync([alone.Id, twice.Id], deleteFiles: false);

        left.Should().Equal("https://example.org/alone");
        result.RemovedIds.Should().Equal(alone.Id, twice.Id);
    }

    private string MakeFile(string name, int size = 100)
    {
        var path = Path.Combine(_folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[size]);
        return path;
    }

    private async Task<Video> AddAsync(string title, string? file, Action<Video>? change = null)
    {
        await using var context = _factory.CreateDbContext();
        var video = new Video
        {
            Url = $"https://www.youtube.com/watch?v={Guid.NewGuid():N}",
            Title = title,
            FilePath = file,
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        change?.Invoke(video);
        context.Videos.Add(video);
        await context.SaveChangesAsync();
        return video;
    }

    private async Task<bool> ExistsAsync(int id)
    {
        await using var context = _factory.CreateDbContext();
        return await context.Videos.AnyAsync(v => v.Id == id);
    }

    [Fact]
    public async Task RemoveWithoutFiles_ShouldKeepEveryFile()
    {
        var file = MakeFile("Talk.mp4");
        var thumb = MakeFile("Talk.jpg");
        var video = await AddAsync("Talk", file);

        var result = await _remover.RemoveAsync([video.Id], deleteFiles: false);

        result.RemovedIds.Should().Equal(video.Id);
        (await ExistsAsync(video.Id)).Should().BeFalse();
        File.Exists(file).Should().BeTrue();
        File.Exists(thumb).Should().BeTrue();
        _trash.Trashed.Should().BeEmpty();
    }

    [Fact]
    public async Task RemoveWithFiles_ShouldDeleteTheVideoAndItsSideFilesOnly()
    {
        var file = MakeFile("Talk.mp4", 1000);
        var own = new[]
        {
            file, MakeFile("Talk.info.json", 10), MakeFile("Talk.en.vtt", 10), MakeFile("Talk.description", 10),
            MakeFile(Path.Combine(".thumbs", "Talk.webp"), 10)
        };
        var subtitle = MakeFile(Path.Combine("subs", "Talk.fr.srt"), 10);
        var others = new[]
        {
            MakeFile("Talk Part 2.mp4"), MakeFile("Talk Part 2.jpg"), MakeFile("notes.txt"), MakeFile("Talk.backup.mp4"),
            MakeFile(Path.Combine("other", "Talk.info.json"))
        };
        var video = await AddAsync("Talk", file, v =>
        {
            v.SubtitleFiles.Add(new SubtitleFile { LanguageCode = "fr", Format = "srt", FilePath = subtitle });
            // A recorded path that is not a side file is never deleted
            v.InfoJsonPath = others[2];
        });

        var plan = await _remover.PlanAsync([video.Id]);
        plan.FileCount.Should().Be(6);
        plan.TotalBytes.Should().Be(1050);

        var result = await _remover.RemoveAsync([video.Id], deleteFiles: true);

        result.RemovedIds.Should().Equal(video.Id);
        result.FilesTrashed.Should().Be(6);
        result.BytesFreed.Should().Be(1050);
        result.Problems.Should().BeEmpty();
        own.Append(subtitle).Should().OnlyContain(f => !File.Exists(f));
        others.Should().OnlyContain(f => File.Exists(f));
        (await ExistsAsync(video.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task RemoveWithFiles_ShouldAlsoDeleteItsDubbedAudioAndSubtitlesInEveryLanguage()
    {
        var file = MakeFile("Talk.mp4", 1000);
        var own = new[]
        {
            file, MakeFile("Talk.es.m4a", 10), MakeFile("Talk.en-US.webm", 10), MakeFile("Talk.ar.vtt", 10),
            MakeFile(Path.Combine(".subs", "Talk.de.srt"), 10)
        };
        var others = new[] { MakeFile("Talk Part 2.mp4"), MakeFile("Talk Part 2.es.m4a") };
        var video = await AddAsync("Talk", file);

        var plan = await _remover.PlanAsync([video.Id]);
        plan.FileCount.Should().Be(5);
        plan.TotalBytes.Should().Be(1040);

        var result = await _remover.RemoveAsync([video.Id], deleteFiles: true);

        result.FilesTrashed.Should().Be(5);
        own.Should().OnlyContain(f => !File.Exists(f));
        others.Should().OnlyContain(f => File.Exists(f));
    }

    [Fact]
    public async Task FileOfAnotherLibraryVideo_ShouldBeKept()
    {
        var file = MakeFile("Shared.mp4");
        var thumb = MakeFile("Shared.jpg");
        var first = await AddAsync("Listed twice", file);
        var second = await AddAsync("Listed twice again", file, v => v.ThumbnailFilePath = thumb);

        var plan = await _remover.PlanAsync([first.Id]);
        plan.SharedFiles.Should().Be(2);
        plan.FileCount.Should().Be(0);

        var result = await _remover.RemoveAsync([first.Id], deleteFiles: true);

        result.RemovedIds.Should().Equal(first.Id);
        File.Exists(file).Should().BeTrue();
        File.Exists(thumb).Should().BeTrue();
        (await ExistsAsync(second.Id)).Should().BeTrue();
    }

    [Fact]
    public async Task BothCopiesRemovedTogether_ShouldDeleteTheSharedFile()
    {
        var file = MakeFile("Shared.mp4");
        var first = await AddAsync("One", file);
        var second = await AddAsync("Two", file);

        var plan = await _remover.PlanAsync([first.Id, second.Id]);
        plan.FileCount.Should().Be(1, "a file is counted once");

        var result = await _remover.RemoveAsync([first.Id, second.Id], deleteFiles: true);

        result.RemovedIds.Should().BeEquivalentTo([first.Id, second.Id]);
        File.Exists(file).Should().BeFalse();
    }

    [Fact]
    public async Task VideoFileThatCannotBeDeleted_ShouldKeepTheVideoInTheLibrary()
    {
        var file = MakeFile("Locked.mp4");
        var video = await AddAsync("Locked", file);
        var other = await AddAsync("Free", MakeFile("Free.mp4"));
        _trash.Refuse.Add(file);

        var result = await _remover.RemoveAsync([video.Id, other.Id], deleteFiles: true);

        result.RemovedIds.Should().Equal(other.Id);
        result.Problems.Should().ContainSingle().Which.Should().Contain("Locked").And.Contain("could not delete");
        (await ExistsAsync(video.Id)).Should().BeTrue();
        File.Exists(file).Should().BeTrue();
    }

    [Fact]
    public async Task FolderThatIsNotThere_ShouldKeepTheVideo()
    {
        var gone = Path.Combine(_folder, "unplugged", "Talk.mp4");
        var video = await AddAsync("On an unplugged drive", gone);

        var result = await _remover.RemoveAsync([video.Id], deleteFiles: true);

        result.RemovedIds.Should().BeEmpty();
        result.Problems.Should().ContainSingle().Which.Should().Contain("not available");
        (await ExistsAsync(video.Id)).Should().BeTrue();
    }

    [Fact]
    public async Task MissingFileInAnExistingFolder_ShouldStillRemoveTheVideo()
    {
        var video = await AddAsync("File already gone", Path.Combine(_folder, "Gone.mp4"));

        (await _remover.PlanAsync([video.Id])).FileCount.Should().Be(0);
        var result = await _remover.RemoveAsync([video.Id], deleteFiles: true);

        result.RemovedIds.Should().Equal(video.Id);
    }

    [Fact]
    public async Task RelativePath_ShouldBeFoundInTheDownloadFolder()
    {
        var file = MakeFile("Relative.mp4");
        var video = await AddAsync("Relative", "Relative.mp4");

        await _remover.RemoveAsync([video.Id], deleteFiles: true);

        File.Exists(file).Should().BeFalse();
        _trash.Trashed.Should().Contain(Path.GetFullPath(file));
    }

    [Fact]
    public async Task PermanentDelete_ShouldBeCountedAndEveryFileLogged()
    {
        _trash.Outcome = TrashOutcome.Deleted;
        var video = await AddAsync("No bin", MakeFile("No bin.mp4"));
        MakeFile("No bin.jpg");

        var result = await _remover.RemoveAsync([video.Id], deleteFiles: true);

        result.FilesDeleted.Should().Be(2);
        result.FilesTrashed.Should().Be(0);
        _logger.Verify(l => l.LogInformation(It.Is<string>(m => m.Contains("{File}")), It.IsAny<object[]>()), Times.Exactly(2));
    }

    [Fact]
    public async Task UnknownIds_ShouldBeIgnored()
    {
        var plan = await _remover.PlanAsync([12345]);
        var result = await _remover.RemoveAsync([12345], deleteFiles: true);

        plan.VideoCount.Should().Be(0);
        result.RemovedIds.Should().BeEmpty();
        result.Problems.Should().BeEmpty();
    }

    [Fact]
    public async Task RemoveRow_ShouldUseTheGivenRemover()
    {
        var removed = new List<int>();
        var remover = new LibraryVideoRemover(_factory, _trash, _logger.Object, () => _folder, id =>
        {
            removed.Add(id);
            return Task.CompletedTask;
        });
        var video = await AddAsync("Through the repository", null);

        await remover.RemoveAsync([video.Id], deleteFiles: false);

        removed.Should().Equal(video.Id);
    }
}

public sealed class FileTrashTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", $"trash-{Guid.NewGuid():N}");

    public FileTrashTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void MissingFile_ShouldThrow()
    {
        var trash = new FileTrash(Mock.Of<ILoggerService>(), home: _folder);

        var act = () => trash.Delete(Path.Combine(_folder, "nothing.mp4"));

        act.Should().Throw<FileNotFoundException>();
    }

    [Fact]
    public void AFileTheRecycleBinRefuses_ShouldStay()
    {
        if (!OperatingSystem.IsWindows())
            return;

        // The shell cannot take a file that is open without FileShare.Delete
        var file = Path.Combine(_folder, "open.mp4");
        File.WriteAllText(file, "video");
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var act = () => new FileTrash(Mock.Of<ILoggerService>(), _folder).Delete(file);
            act.Should().Throw<IOException>();
        }

        File.Exists(file).Should().BeTrue();
    }

    [Fact]
    public void LinuxTrash_ShouldHoldTheFileAndWhereItCameFrom()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var home = Path.Combine(_folder, "home");
        var file = Path.Combine(_folder, "My talk.mp4");
        File.WriteAllText(file, "video");
        var previous = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", Path.Combine(home, ".local", "share"));
        try
        {
            var outcome = new FileTrash(Mock.Of<ILoggerService>(), home).Delete(file);

            File.Exists(file).Should().BeFalse();
            if (outcome == TrashOutcome.Trashed)
            {
                var trash = Path.Combine(home, ".local", "share", "Trash");
                File.Exists(Path.Combine(trash, "files", "My talk.mp4")).Should().BeTrue();
                File.ReadAllText(Path.Combine(trash, "info", "My talk.mp4.trashinfo")).Should().Contain("Path=").And.Contain("My%20talk.mp4");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", previous);
        }
    }
}
