using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

// SystemShell.LastOpened is shared: these classes take turns
[Collection("SystemShell")]
public sealed class LibraryDuplicateFinderTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly Mock<IHashService> _hashes = new();
    private readonly LibraryDuplicateFinder _finder;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", $"dupes-{Guid.NewGuid():N}");

    public LibraryDuplicateFinderTests()
    {
        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        Directory.CreateDirectory(_folder);
        _hashes.Setup(h => h.CalculateSha256Async(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns<string, CancellationToken>((path, _) => Task.FromResult<string?>("hash-of-" + System.IO.File.ReadAllText(path)));
        _finder = new LibraryDuplicateFinder(_factory, _hashes.Object, Mock.Of<ILoggerService>(), trash: new FakeTrash());
    }

    public void Dispose()
    {
        _connection.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private string MakeFile(string name, string content)
    {
        var path = Path.Combine(_folder, name);
        System.IO.File.WriteAllText(path, content);
        return path;
    }

    private async Task<Video> AddAsync(string url, string title, string? file = null, string? hash = null)
    {
        await using var context = _factory.CreateDbContext();
        var video = new Video { Url = url, Title = title, FilePath = file, FileHash = hash, Status = DownloadStatus.Complete, CreatedAt = DateTime.UtcNow };
        context.Videos.Add(video);
        await context.SaveChangesAsync();
        return video;
    }

    [Fact]
    public async Task SameVideoId_ShouldBeOneGroup()
    {
        await AddAsync("https://www.youtube.com/watch?v=aaaaaaaaaaa", "In channel A");
        await AddAsync("https://youtu.be/aaaaaaaaaaa", "In channel B");
        await AddAsync("https://www.youtube.com/watch?v=bbbbbbbbbbb", "Other");

        var groups = await _finder.FindAsync(compareFiles: false);

        groups.Should().ContainSingle().Which.Videos.Select(v => v.Title).Should().BeEquivalentTo("In channel A", "In channel B");
        _hashes.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task CopiesNotDownloaded_ShouldBeRemovedTogether_AfterTheQuestion_WhenAnotherCopyIsOnTheDisk()
    {
        var file = MakeFile("Kept.mp4", "v");
        var kept = await AddAsync("https://www.youtube.com/watch?v=aaaaaaaaaaa", "Kept", file);
        var copy = await AddAsync("https://youtu.be/aaaaaaaaaaa", "Copy");
        var marked = await AddAsync("https://www.youtube.com/watch?v=aaaaaaaaaaa&t=1", "Marked");
        await AddAsync("https://www.youtube.com/watch?v=bbbbbbbbbbb", "Neither one");
        await AddAsync("https://youtu.be/bbbbbbbbbbb", "Neither two");
        await AddAsync("https://www.youtube.com/watch?v=ccccccccccc", "File gone", Path.Combine(_folder, "gone.mp4"));
        await AddAsync("https://youtu.be/ccccccccccc", "Copy of a missing one");
        await using (var context = _factory.CreateDbContext())
        {
            await context.Videos.Where(v => v.Id == marked.Id).ExecuteUpdateAsync(s => s.SetProperty(v => v.IsFavorite, true));
            var playlist = new Playlist { Url = "https://example.com/list", Name = "List", CreatedAt = DateTime.UtcNow };
            context.Playlists.Add(playlist);
            await context.SaveChangesAsync();
            context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = await context.Videos.SingleAsync(v => v.Id == copy.Id), Position = 7, AddedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();
        }

        var viewModel = new DuplicatesViewModel(_finder);
        viewModel.HasNotDownloadedCopies.Should().BeFalse();
        await viewModel.FindCommand.ExecuteAsync(null);
        viewModel.HasNotDownloadedCopies.Should().BeTrue();
        viewModel.RemoveNotDownloadedLabel.Should().Be(Loc.F("Duplicates.RemoveNotDownloaded", 1));

        viewModel.RemoveNotDownloadedCommand.Execute(null);
        viewModel.IsConfirmingNotDownloaded.Should().BeTrue();
        await using (var context = _factory.CreateDbContext())
            (await context.Videos.CountAsync()).Should().Be(7, "nothing goes before the answer");

        await viewModel.ConfirmRemoveNotDownloadedCommand.ExecuteAsync(null);

        viewModel.IsConfirmingNotDownloaded.Should().BeFalse();
        viewModel.HasNotDownloadedCopies.Should().BeFalse();
        viewModel.StatusText.Should().Be(Loc.F("Duplicates.RemovedNotDownloaded", 1));
        System.IO.File.Exists(file).Should().BeTrue();
        await using var after = _factory.CreateDbContext();
        (await after.Videos.Select(v => v.Title).ToListAsync()).Should().BeEquivalentTo(
            "Kept", "Marked", "Neither one", "Neither two", "File gone", "Copy of a missing one");
        var place = await after.PlaylistVideos.SingleAsync();
        (place.VideoId, place.Position).Should().Be((kept.Id, 7));
    }

    [Fact]
    public async Task CopiesNotDownloaded_ShouldStay_WhenTheOtherFileWentMeanwhile()
    {
        var kept = await AddAsync("https://www.youtube.com/watch?v=aaaaaaaaaaa", "Kept", Path.Combine(_folder, "gone.mp4"));
        var copy = await AddAsync("https://youtu.be/aaaaaaaaaaa", "Copy");

        (await _finder.RemoveNotDownloadedAsync([(copy.Id, kept.Id)])).RemovedIds.Should().BeEmpty();
    }

    [Fact]
    public async Task SameFileContents_ShouldBeAGroup_AndOnlyFilesWithoutAHashOfASharedSizeAreHashed()
    {
        await AddAsync("https://example.com/1", "Copy one", MakeFile("one.mp4", "same"));
        await AddAsync("https://example.com/2", "Copy two", MakeFile("two.mp4", "same"));
        await AddAsync("https://example.com/3", "Different size", MakeFile("three.mp4", "a longer file"));
        await AddAsync("https://example.com/4", "Already hashed", MakeFile("four.mp4", "diff"), hash: "stored");

        var groups = await _finder.FindAsync(compareFiles: true);

        groups.Should().ContainSingle(g => g.Reason == "Same file contents")
            .Which.Videos.Select(v => v.Title).Should().BeEquivalentTo("Copy one", "Copy two");
        _hashes.Verify(h => h.CalculateSha256Async(It.Is<string>(p => p.EndsWith("three.mp4")), It.IsAny<CancellationToken>()), Times.Never);
        _hashes.Verify(h => h.CalculateSha256Async(It.Is<string>(p => p.EndsWith("four.mp4")), It.IsAny<CancellationToken>()), Times.Never);
        await using var context = _factory.CreateDbContext();
        (await context.Videos.CountAsync(v => v.FileHash == "hash-of-same")).Should().Be(2, "the hashes are kept for next time");
    }

    [Fact]
    public async Task Remove_WithFiles_ShouldDeleteTheVideoAndItsSideFilesAndNothingElse()
    {
        var video = MakeFile("Talk.mp4", "v");
        var thumbnail = MakeFile("Talk.jpg", "t");
        var info = MakeFile("Talk.info.json", "{}");
        var subtitle = MakeFile("Talk.en.vtt", "s");
        var other = MakeFile("Other talk.mp4", "o");
        var otherThumbnail = MakeFile("Other talk.jpg", "ot");
        var added = await AddAsync("https://example.com/talk", "Talk", video);

        var result = await _finder.RemoveAsync(added.Id, deleteFiles: true);

        result.FilesTrashed.Should().Be(4);
        new[] { video, thumbnail, info, subtitle }.Should().OnlyContain(f => !System.IO.File.Exists(f));
        System.IO.File.Exists(other).Should().BeTrue();
        System.IO.File.Exists(otherThumbnail).Should().BeTrue();
        await using var context = _factory.CreateDbContext();
        (await context.Videos.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task RemoveWithFiles_ShouldKeepAFileThatTheOtherEntryUses()
    {
        var file = MakeFile("Shared.mp4", "v");
        var thumbnail = MakeFile("Shared.jpg", "t");
        await AddAsync("https://www.youtube.com/watch?v=ddddddddddd", "First", file);
        await AddAsync("https://youtu.be/ddddddddddd", "Second", file);
        var viewModel = new DuplicatesViewModel(_finder);
        await viewModel.FindCommand.ExecuteAsync(null);
        viewModel.AlsoDeleteFiles = true;

        await viewModel.RemoveCommand.ExecuteAsync(viewModel.Groups.Single().Videos.Single(v => v.Title == "Second"));
        await viewModel.ConfirmDeleteCommand.ExecuteAsync(null);

        System.IO.File.Exists(file).Should().BeTrue("the first entry still plays it");
        System.IO.File.Exists(thumbnail).Should().BeTrue();
        viewModel.StatusText.Should().Contain("because another video uses");
        await using var context = _factory.CreateDbContext();
        (await context.Videos.Select(v => v.Title).ToListAsync()).Should().Equal("First");
    }

    [Fact]
    public async Task Remove_WithoutFiles_ShouldOnlyRemoveTheRow()
    {
        var video = MakeFile("Keep.mp4", "v");
        var added = await AddAsync("https://example.com/keep", "Keep", video);

        (await _finder.RemoveAsync(added.Id, deleteFiles: false)).RemovedIds.Should().Equal(added.Id);

        System.IO.File.Exists(video).Should().BeTrue();
    }

    [Fact]
    public async Task ViewModel_ShouldAskBeforeDeletingFiles_AndDropAGroupOfOne()
    {
        await AddAsync("https://www.youtube.com/watch?v=ccccccccccc", "First", MakeFile("First.mp4", "1"));
        await AddAsync("https://youtu.be/ccccccccccc", "Second", MakeFile("Second.mp4", "2"));
        var viewModel = new DuplicatesViewModel(_finder);
        await viewModel.FindCommand.ExecuteAsync(null);
        viewModel.Groups.Should().ContainSingle();
        viewModel.StatusText.Should().Contain("Found 1 group");

        viewModel.AlsoDeleteFiles = true;
        var second = viewModel.Groups[0].Videos.Single(v => v.Title == "Second");
        await viewModel.RemoveCommand.ExecuteAsync(second);
        viewModel.IsConfirmingDelete.Should().BeTrue();
        System.IO.File.Exists(Path.Combine(_folder, "Second.mp4")).Should().BeTrue("nothing is deleted before the confirmation");

        await viewModel.ConfirmDeleteCommand.ExecuteAsync(null);

        System.IO.File.Exists(Path.Combine(_folder, "Second.mp4")).Should().BeFalse();
        viewModel.Groups.Should().BeEmpty("one video left is no longer a duplicate");
        viewModel.DisplayItems.Should().BeEmpty("flattened virtualized list drops groups with fewer than two videos");
        viewModel.StatusText.Should().Contain("deleted 1 file");
    }

    [Fact]
    public async Task ViewModel_ShouldReportDiskStatus_AndClarifyRemoveMode_AndLoadVideoForPlayback()
    {
        var existingPath = MakeFile("Exists.mp4", "video-bytes");
        var missingPath = Path.Combine(_folder, "DeletedFromDisk.mp4");
        var existing = await AddAsync("https://www.youtube.com/watch?v=ddddddddddd", "On disk copy", existingPath);
        await AddAsync("https://youtu.be/ddddddddddd", "Missing copy", missingPath);
        await AddAsync("https://www.youtube.com/watch?v=ddddddddddd", "DB only copy", null);

        var viewModel = new DuplicatesViewModel(_finder);
        viewModel.CheckFilesExist.Should().BeTrue();
        viewModel.RemoveActionLabel.Should().Be("Remove (DB only)");

        viewModel.AlsoDeleteFiles = true;
        viewModel.RemoveActionLabel.Should().Be("Delete DB + file");
        viewModel.AlsoDeleteFiles = false;

        await viewModel.FindCommand.ExecuteAsync(null);

        viewModel.Groups.Should().ContainSingle();
        viewModel.DisplayItems.Should().HaveCount(4, "1 group header + 3 duplicate video rows");

        var onDiskRow = viewModel.Groups[0].Videos.Single(v => v.Title == "On disk copy");
        var missingRow = viewModel.Groups[0].Videos.Single(v => v.Title == "Missing copy");
        var dbOnlyRow = viewModel.Groups[0].Videos.Single(v => v.Title == "DB only copy");

        onDiskRow.IsOnDisk.Should().BeTrue();
        onDiskRow.DiskStatusLabel.Should().Be("On disk");
        onDiskRow.CanPlay.Should().BeTrue();

        missingRow.IsMissingOnDisk.Should().BeTrue();
        missingRow.DiskStatusLabel.Should().Be("Missing on disk");
        missingRow.CanPlay.Should().BeFalse();

        dbOnlyRow.IsNotDownloaded.Should().BeTrue();
        dbOnlyRow.DiskStatusLabel.Should().Be("DB only");
        dbOnlyRow.CanPlay.Should().BeFalse();

        var playable = await viewModel.LoadVideoForPlaybackAsync(onDiskRow);
        playable.Should().NotBeNull();
        playable!.Id.Should().Be(existing.Id);

        // Turning CheckFilesExist off clears disk checks to "Not checked"
        viewModel.CheckFilesExist = false;
        onDiskRow.DiskStatusLabel.Should().Be("Not checked");

        // SystemShell.RevealFile selects the exact file on Windows when suppressed
        var prevSuppressed = SystemShell.IsSuppressed;
        try
        {
            SystemShell.IsSuppressed = true;
            SystemShell.RevealFile(existingPath, _folder);
            if (OperatingSystem.IsWindows())
                SystemShell.LastOpened.Should().Contain("/select,").And.Contain(existingPath);
            else
                SystemShell.LastOpened.Should().Contain(_folder);
        }
        finally
        {
            SystemShell.IsSuppressed = prevSuppressed;
        }
    }
}
