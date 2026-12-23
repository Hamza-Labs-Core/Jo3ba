using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>The library's Temporary folder (LI25): moving videos in and out, and emptying it when the app closes.</summary>
public sealed class TemporaryVideosTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly Mock<ILoggerService> _logger = new();
    private readonly string _downloads = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", $"temporary-{Guid.NewGuid():N}");
    private readonly TemporaryVideos _temporary;

    public TemporaryVideosTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        Directory.CreateDirectory(_downloads);
        _temporary = new TemporaryVideos(_factory, _logger.Object, () => _downloads);
    }

    public void Dispose()
    {
        _connection.Dispose();
        if (Directory.Exists(_downloads))
            Directory.Delete(_downloads, recursive: true);
    }

    private string TemporaryFolder => Path.Combine(_downloads, TemporaryVideos.FolderName);

    private static string MakeFile(string path, int size = 10)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[size]);
        return path;
    }

    private async Task<Video> AddAsync(string title, string? file, bool temporary = false, Action<Video>? change = null)
    {
        await using var context = _factory.CreateDbContext();
        var video = new Video
        {
            Url = $"https://www.youtube.com/watch?v={Guid.NewGuid():N}",
            Title = title,
            FilePath = file,
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            IsTemporary = temporary
        };
        change?.Invoke(video);
        context.Videos.Add(video);
        await context.SaveChangesAsync();
        return video;
    }

    private async Task<Video?> FindAsync(int id)
    {
        await using var context = _factory.CreateDbContext();
        return await context.Videos.Include(v => v.SubtitleFiles).AsNoTracking().FirstOrDefaultAsync(v => v.Id == id);
    }

    [Fact]
    public void Folder_ShouldBeInsideTheDownloadFolder()
    {
        _temporary.Folder.Should().Be(Path.Combine(_downloads, "Temporary Videos"));
    }

    [Theory]
    [InlineData("Temporary Videos/a.mp4", true)]
    [InlineData("Temporary Videos/sub/a.mp4", true)]
    [InlineData("Temporary Videos", false)]
    [InlineData("Temporary Videos Old/a.mp4", false)]
    [InlineData("a.mp4", false)]
    public void IsInside_ShouldOnlyMatchPathsUnderTheFolder(string relative, bool inside)
    {
        TemporaryVideos.IsInside(Path.Combine(_downloads, relative), TemporaryFolder).Should().Be(inside);
    }

    [Fact]
    public void IsInside_ShouldIgnoreEmptyPaths()
    {
        TemporaryVideos.IsInside(null, TemporaryFolder).Should().BeFalse();
        TemporaryVideos.IsInside("", TemporaryFolder).Should().BeFalse();
    }

    [Fact]
    public async Task EmptyAsync_ShouldRemoveTemporaryVideosAndDeleteTheirFilesInTheFolder()
    {
        var file = MakeFile(Path.Combine(TemporaryFolder, "Talk.mp4"));
        var thumb = MakeFile(Path.Combine(TemporaryFolder, "Talk.webp"));
        var video = await AddAsync("Talk", file, temporary: true, v => v.ThumbnailFilePath = thumb);
        var noFile = await AddAsync("Never downloaded", null, temporary: true);

        var result = await _temporary.EmptyAsync();

        result.Removed.Should().Be(2);
        result.FilesDeleted.Should().Be(2);
        result.Problems.Should().BeEmpty();
        File.Exists(file).Should().BeFalse();
        File.Exists(thumb).Should().BeFalse();
        (await FindAsync(video.Id)).Should().BeNull();
        (await FindAsync(noFile.Id)).Should().BeNull();
    }

    [Theory]
    [InlineData(TemporaryEntry.NotDownloaded)]
    [InlineData(TemporaryEntry.FileRemoved)]
    public async Task EmptyAsync_ShouldKeepTheEntryOfAVideoThatWasListedBefore(TemporaryEntry entry)
    {
        var file = MakeFile(Path.Combine(TemporaryFolder, "Talk.mp4"));
        var subtitle = MakeFile(Path.Combine(TemporaryFolder, "Talk.en.srt"));
        var thumbnail = MakeFile(Path.Combine(TemporaryFolder, "Talk.jpg"));
        var info = MakeFile(Path.Combine(_downloads, "Talk.info.json"));
        var video = await AddAsync("Talk", file, temporary: true, v =>
        {
            v.TemporaryEntry = entry;
            v.ThumbnailFilePath = thumbnail;
            v.InfoJsonPath = info;
            v.IsNew = true;
            v.IsBookmarked = true;
            v.DownloadedAt = DateTime.UtcNow;
            v.SubtitleFiles.Add(new SubtitleFile { FilePath = subtitle, LanguageCode = "en", Format = "srt", Video = v });
        });

        await _temporary.EmptyAsync();

        File.Exists(file).Should().BeFalse();
        File.Exists(subtitle).Should().BeFalse();
        File.Exists(info).Should().BeTrue("it is outside the Temporary folder");
        var saved = (await FindAsync(video.Id))!;
        saved.Should().BeEquivalentTo(new
        {
            IsTemporary = false,
            TemporaryEntry = TemporaryEntry.None,
            FilePath = (string?)null,
            ThumbnailFilePath = (string?)null,
            InfoJsonPath = info,
            IsNew = false,
            IsBookmarked = true
        });
        saved.SubtitleFiles.Should().BeEmpty();
        saved.Status.Should().Be(entry == TemporaryEntry.FileRemoved ? DownloadStatus.Complete : DownloadStatus.Queued);
        saved.IsFileRemoved.Should().Be(entry == TemporaryEntry.FileRemoved, "a removed file is not downloaded again by itself");
    }

    [Fact]
    public async Task KeptThenMovedInAgain_ShouldLeaveTheLibrary()
    {
        var file = MakeFile(Path.Combine(TemporaryFolder, "Talk.mp4"));
        var video = await AddAsync("Talk", file, temporary: true, v => v.TemporaryEntry = TemporaryEntry.NotDownloaded);

        await _temporary.KeepAsync([video.Id]);
        (await FindAsync(video.Id))!.TemporaryEntry.Should().Be(TemporaryEntry.None);
        await _temporary.MoveInAsync([video.Id]);
        await _temporary.EmptyAsync();

        (await FindAsync(video.Id)).Should().BeNull();
    }

    [Fact]
    public async Task EmptyAsync_ShouldNeverTouchOtherVideosOrFiles()
    {
        var kept = MakeFile(Path.Combine(_downloads, "Kept.mp4"));
        var keptVideo = await AddAsync("Kept", kept);
        var unrelated = MakeFile(Path.Combine(TemporaryFolder, "notes.txt"));

        var result = await _temporary.EmptyAsync();

        result.Should().Be(TemporaryEmptyResult.Nothing);
        File.Exists(kept).Should().BeTrue();
        File.Exists(unrelated).Should().BeTrue("only the files of temporary videos are deleted");
        (await FindAsync(keptVideo.Id)).Should().NotBeNull();
    }

    [Fact]
    public async Task EmptyAsync_ShouldKeepATemporaryVideoWhoseFileIsOutsideTheFolder()
    {
        var outside = MakeFile(Path.Combine(_downloads, "Elsewhere.mp4"));
        var video = await AddAsync("Elsewhere", outside, temporary: true);

        var result = await _temporary.EmptyAsync();

        result.Kept.Should().Be(1);
        result.Removed.Should().Be(0);
        File.Exists(outside).Should().BeTrue();
        var stored = await FindAsync(video.Id);
        stored.Should().NotBeNull();
        stored!.IsTemporary.Should().BeFalse("it is no longer temporary, so it is not asked about again");
    }

    [Fact]
    public async Task EmptyAsync_ShouldNotDeleteASideFileOutsideTheFolder()
    {
        var file = MakeFile(Path.Combine(TemporaryFolder, "Talk.mp4"));
        var thumbOutside = MakeFile(Path.Combine(_downloads, "thumbs", "Talk.jpg"));
        var video = await AddAsync("Talk", file, temporary: true, v => v.ThumbnailFilePath = thumbOutside);

        var result = await _temporary.EmptyAsync();

        result.Removed.Should().Be(1);
        File.Exists(file).Should().BeFalse();
        File.Exists(thumbOutside).Should().BeTrue("files outside the Temporary folder are never deleted");
        (await FindAsync(video.Id)).Should().BeNull();
    }

    [Fact]
    public async Task EmptyAsync_ShouldRemoveEntriesWhenTheFolderWasDeletedByHand()
    {
        var video = await AddAsync("Gone", Path.Combine(TemporaryFolder, "Gone.mp4"), temporary: true);

        var result = await _temporary.EmptyAsync();

        result.Removed.Should().Be(1);
        (await FindAsync(video.Id)).Should().BeNull();
    }

    [Fact]
    public async Task MoveInAsync_ShouldMoveTheFilesAndMarkTheVideo()
    {
        var file = MakeFile(Path.Combine(_downloads, "Channel", "Talk.mp4"));
        var info = MakeFile(Path.Combine(_downloads, "Channel", "Talk.info.json"));
        var subtitle = MakeFile(Path.Combine(_downloads, "Channel", "Talk.en.vtt"));
        var video = await AddAsync("Talk", file, change: v =>
        {
            v.InfoJsonPath = info;
            v.SubtitleFiles.Add(new SubtitleFile { LanguageCode = "en", Format = "vtt", FilePath = subtitle, Source = "Downloaded" });
        });

        var result = await _temporary.MoveInAsync([video.Id]);

        result.Moved.Should().Be(1);
        result.Skipped.Should().BeEmpty();
        var stored = await FindAsync(video.Id);
        stored!.IsTemporary.Should().BeTrue();
        stored.FilePath.Should().Be(Path.Combine(TemporaryFolder, "Talk.mp4"));
        stored.InfoJsonPath.Should().Be(Path.Combine(TemporaryFolder, "Talk.info.json"));
        stored.SubtitleFiles.Single().FilePath.Should().Be(Path.Combine(TemporaryFolder, "Talk.en.vtt"));
        File.Exists(file).Should().BeFalse();
        File.Exists(stored.FilePath).Should().BeTrue();
    }

    [Fact]
    public async Task MoveInAsync_ShouldSkipAVideoWhoseNameIsTaken()
    {
        var file = MakeFile(Path.Combine(_downloads, "Talk.mp4"));
        MakeFile(Path.Combine(TemporaryFolder, "Talk.mp4"));
        var video = await AddAsync("Talk", file);

        var result = await _temporary.MoveInAsync([video.Id]);

        result.Moved.Should().Be(0);
        result.Skipped.Should().ContainSingle();
        File.Exists(file).Should().BeTrue();
        (await FindAsync(video.Id))!.IsTemporary.Should().BeFalse();
    }

    [Fact]
    public async Task MoveInAsync_ShouldPutTheFileBackWhenTheLibraryCannotBeSaved()
    {
        var file = MakeFile(Path.Combine(_downloads, "Channel", "clip.mp4"));
        var video = await AddAsync("Clip", file);
        await using (var context = _factory.CreateDbContext())
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER refuse BEFORE UPDATE ON Videos BEGIN SELECT RAISE(ABORT, 'refused'); END");

        var result = await _temporary.MoveInAsync([video.Id]);

        result.Moved.Should().Be(0);
        result.Skipped.Should().ContainSingle();
        File.Exists(file).Should().BeTrue("the library still has this path");
        (await FindAsync(video.Id))!.FilePath.Should().Be(file);
    }

    [Fact]
    public async Task MoveInAsync_ShouldOnlyMarkAVideoWithoutAFile()
    {
        var video = await AddAsync("Not downloaded", null);

        var result = await _temporary.MoveInAsync([video.Id]);

        result.Moved.Should().Be(1);
        (await FindAsync(video.Id))!.IsTemporary.Should().BeTrue();
    }

    [Fact]
    public async Task KeepAsync_ShouldMoveTheFileBackAndClearTheMark()
    {
        var file = MakeFile(Path.Combine(TemporaryFolder, "Talk.mp4"));
        var video = await AddAsync("Talk", file, temporary: true);

        var result = await _temporary.KeepAsync([video.Id]);

        result.Moved.Should().Be(1);
        var stored = await FindAsync(video.Id);
        stored!.IsTemporary.Should().BeFalse();
        stored.FilePath.Should().Be(Path.Combine(_downloads, "Talk.mp4"));
        File.Exists(stored.FilePath).Should().BeTrue();

        // Kept videos stay when the folder is emptied
        (await _temporary.EmptyAsync()).Should().Be(TemporaryEmptyResult.Nothing);
        File.Exists(stored.FilePath).Should().BeTrue();
    }

    [Fact]
    public void ShowTemporary_ShouldFilterOnlyTemporaryVideos()
    {
        var filter = LibraryShowFilter.Apply(new LibraryFilter(), LibraryShow.Temporary, DateTime.UtcNow);

        filter.TemporaryOnly.Should().BeTrue();
        filter.IsEmpty.Should().BeFalse();
        LibraryShowFilter.Apply(filter, LibraryShow.All, DateTime.UtcNow).TemporaryOnly.Should().BeFalse();
        new SystemViewCounts(0, 0, 0, 0, 0, 0, 0, 0, 0, Temporary: 3).For(LibraryShow.Temporary).Should().Be(3);
    }

    [Fact]
    public void ClosingShouldOpenTheFolder_OnlyWhenAskedFor_NotEmptied_AndWithAFileInIt()
    {
        var settings = new AppSettings { OpenTemporaryOnExit = true, EmptyTemporaryOnExit = false };
        _temporary.ShouldOpenOnExit(settings).Should().BeFalse("there is no folder yet");
        MakeFile(Path.Combine(TemporaryFolder, "Channel", "Talk.mp4"));

        _temporary.ShouldOpenOnExit(settings).Should().BeTrue();
        _temporary.ShouldOpenOnExit(new AppSettings { OpenTemporaryOnExit = true }).Should().BeFalse("the folder is emptied instead");
        _temporary.ShouldOpenOnExit(new AppSettings { EmptyTemporaryOnExit = false }).Should().BeFalse();
    }

    [Fact]
    public void Settings_ShouldEmptyTheTemporaryFolderByDefault()
    {
        new AppSettings().EmptyTemporaryOnExit.Should().BeTrue();
        new AppSettings().OpenTemporaryOnExit.Should().BeFalse();
    }

    [Theory]
    [InlineData(DownloadStatus.Failed, null, false, true)]
    [InlineData(DownloadStatus.Queued, null, false, true)]
    [InlineData(DownloadStatus.Failed, "kept.mp4", false, false)]
    [InlineData(DownloadStatus.Queued, "kept.mp4", false, false)]
    [InlineData(DownloadStatus.Complete, "kept.mp4", false, false)]
    [InlineData(DownloadStatus.Complete, null, false, false)]
    [InlineData(DownloadStatus.Complete, "gone.mp4", true, true)]
    public void DownloadTemporarily_ShouldOnlyBeOffered_WithoutAFileOfItsOwn(DownloadStatus status, string? file, bool removed, bool offered)
    {
        new Video { Url = "https://example.org/v", Title = "v", Status = status, FilePath = file, FileRemovedAt = removed ? DateTime.UtcNow : null }
            .CanDownloadTemporarily.Should().Be(offered);
    }

    [Fact]
    public async Task EmptyAsync_ShouldForgetTheSeparateFilesThatWereInTheFolder()
    {
        var file = MakeFile(Path.Combine(TemporaryFolder, "Talk.mp4"));
        var inside = MakeFile(Path.Combine(TemporaryFolder, "Covers", "one.jpg"));
        var outside = MakeFile(Path.Combine(_downloads, "Covers", "one.jpg"));
        var video = await AddAsync("Talk", file, temporary: true, v =>
            (v.TemporaryEntry, v.SeparateFiles) = (TemporaryEntry.NotDownloaded, inside + "\n" + outside));

        await _temporary.EmptyAsync();

        (await FindAsync(video.Id))!.SeparateFiles.Should().Be(outside);
        File.Exists(outside).Should().BeTrue();
        File.Exists(inside).Should().BeFalse();
    }

    [Fact]
    public async Task ATemporaryDownloadOfAMarkedVideo_ShouldLeaveTheFileItHadKnown()
    {
        var own = MakeFile(Path.Combine(_downloads, "Own.mp4"));
        var file = MakeFile(Path.Combine(TemporaryFolder, "Talk.mp4"));
        var video = await AddAsync("Talk", null, change: v => (v.UnlinkedFilePath, v.Status) = (own, DownloadStatus.Queued));
        await using (var context = _factory.CreateDbContext())
        {
            // As the download service saves a finished temporary download
            var saved = await context.Videos.SingleAsync(v => v.Id == video.Id);
            (saved.TemporaryEntry, saved.IsTemporary) = (TemporaryVideos.EntryOf(saved), true);
            (saved.FilePath, saved.Status) = (file, DownloadStatus.Complete);
            await context.SaveChangesAsync();
        }

        await _temporary.EmptyAsync();

        (await FindAsync(video.Id))!.Should().BeEquivalentTo(new { FilePath = (string?)null, UnlinkedFilePath = own, Status = DownloadStatus.Queued });
        File.Exists(own).Should().BeTrue();
    }
}
