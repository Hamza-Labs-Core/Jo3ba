using System;
using System.IO;
using System.Linq;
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
using Moq;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// "Delete video file only" (Tartube #692): the video file goes, the library entry stays with its details, thumbnail,
/// info file and subtitles, and the video shows as not downloaded.
/// </summary>
public sealed class DeleteVideoFileOnlyTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly FakeTrash _trash = new();
    private readonly LibraryVideoRemover _remover;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", $"file-only-{Guid.NewGuid():N}");

    public DeleteVideoFileOnlyTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        Directory.CreateDirectory(_folder);
        _remover = new LibraryVideoRemover(_factory, _trash, new Mock<ILoggerService>().Object, () => _folder);
    }

    public void Dispose()
    {
        _connection.Dispose();
        Directory.Delete(_folder, recursive: true);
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
            DownloadedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        };
        change?.Invoke(video);
        context.Videos.Add(video);
        await context.SaveChangesAsync();
        return video;
    }

    private async Task<Video> ReadAsync(int id)
    {
        await using var context = _factory.CreateDbContext();
        return await context.Videos.Include(v => v.SubtitleFiles).SingleAsync(v => v.Id == id);
    }

    [Fact]
    public async Task DeleteVideoFiles_ShouldDeleteOnlyTheVideoFileAndKeepTheEntryAndItsDetails()
    {
        var file = MakeFile("Talk.mp4", 1000);
        var thumbnail = MakeFile("Talk.jpg", 10);
        var info = MakeFile("Talk.info.json", 10);
        var description = MakeFile("Talk.description", 10);
        var subtitle = MakeFile("Talk.en.vtt", 10);
        var video = await AddAsync("Talk", file, v =>
        {
            v.ThumbnailFilePath = thumbnail;
            v.InfoJsonPath = info;
            v.Description = "What it is about";
            v.SubtitleFiles.Add(new SubtitleFile { FilePath = subtitle, LanguageCode = "en", Format = "vtt" });
        });

        var result = await _remover.DeleteVideoFilesAsync([video.Id]);

        result.RemovedIds.Should().Equal(video.Id);
        result.BytesFreed.Should().Be(1000);
        result.Problems.Should().BeEmpty();
        _trash.Trashed.Should().Equal(file);
        File.Exists(file).Should().BeFalse();
        new[] { thumbnail, info, description, subtitle }.Should().OnlyContain(f => File.Exists(f));

        var saved = await ReadAsync(video.Id);
        saved.FilePath.Should().BeNull();
        saved.FileRemovedAt.Should().NotBeNull();
        saved.IsFileRemoved.Should().BeTrue();
        saved.ThumbnailFilePath.Should().Be(thumbnail);
        saved.InfoJsonPath.Should().Be(info);
        saved.Description.Should().Be("What it is about");
        saved.SubtitleFiles.Should().ContainSingle(s => s.FilePath == subtitle);
    }

    [Fact]
    public async Task DeleteVideoFiles_ShouldAlsoDeleteAnUnfinishedDownloadAndClearTheMissingMark()
    {
        var file = MakeFile("Clip.webm");
        var part = MakeFile("Clip.webm.part");
        var video = await AddAsync("Clip", file, v =>
        {
            v.PartialFilePath = part;
            v.IsMissing = true;
            v.MissingReason = MissingVideoDetector.MissingOnDiskReason;
        });

        await _remover.DeleteVideoFilesAsync([video.Id]);

        File.Exists(part).Should().BeFalse();
        var saved = await ReadAsync(video.Id);
        saved.PartialFilePath.Should().BeNull();
        saved.IsMissing.Should().BeFalse();
        saved.MissingReason.Should().BeNull();
    }

    [Fact]
    public async Task DeleteVideoFiles_ShouldKeepAFileAnotherVideoUses()
    {
        var file = MakeFile("Shared.mp4");
        var video = await AddAsync("Shared", file);
        await AddAsync("Shared copy", file);

        var result = await _remover.DeleteVideoFilesAsync([video.Id]);

        File.Exists(file).Should().BeTrue("another library video still uses it");
        result.RemovedIds.Should().Equal(video.Id);
        (await ReadAsync(video.Id)).FilePath.Should().BeNull();
    }

    [Fact]
    public async Task DeleteVideoFiles_WhenTheFileCannotBeDeleted_ShouldLeaveTheVideoAsItWas()
    {
        var file = MakeFile("Busy.mp4");
        _trash.Refuse.Add(Path.GetFullPath(file));
        var video = await AddAsync("Busy", file);

        var result = await _remover.DeleteVideoFilesAsync([video.Id]);

        result.RemovedIds.Should().BeEmpty();
        result.Problems.Should().ContainSingle().Which.Should().Contain("Busy");
        var saved = await ReadAsync(video.Id);
        saved.FilePath.Should().Be(file);
        saved.FileRemovedAt.Should().BeNull();
    }

    [Fact]
    public async Task DeleteVideoFiles_WhenTheFileIsAlreadyGone_ShouldStillShowItAsNotDownloaded()
    {
        var video = await AddAsync("Gone", Path.Combine(_folder, "Gone.mp4"));

        var result = await _remover.DeleteVideoFilesAsync([video.Id]);

        result.RemovedIds.Should().Equal(video.Id);
        (await ReadAsync(video.Id)).IsFileRemoved.Should().BeTrue();
    }

    [Fact]
    public async Task DeleteVideoFiles_ShouldSkipVideosWithoutAFile()
    {
        var video = await AddAsync("Never downloaded", null, v => v.Status = DownloadStatus.Queued);

        var result = await _remover.DeleteVideoFilesAsync([video.Id]);

        result.RemovedIds.Should().BeEmpty();
        (await ReadAsync(video.Id)).FileRemovedAt.Should().BeNull();
    }

    [Fact]
    public async Task NotDownloadedView_ShouldShowAndCountVideosWhoseFileWasDeleted()
    {
        var path = Path.Combine(Path.GetTempPath(), $"file-only-view-{Guid.NewGuid():N}.db");
        try
        {
            await new DatabaseService(path).InitializeAsync();
            var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite($"Data Source={path}").Options;
            var factory = new TestDbContextFactory(options);
            var repository = new VideoRepository(factory);
            await using (var context = factory.CreateDbContext())
            {
                context.Videos.AddRange(
                    new Video { Url = "https://example.com/a", Title = "Kept file", FilePath = "kept.mp4", Status = DownloadStatus.Complete, CreatedAt = DateTime.UtcNow },
                    new Video { Url = "https://example.com/b", Title = "File deleted", Status = DownloadStatus.Complete, FileRemovedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow },
                    new Video { Url = "https://example.com/c", Title = "Queued", Status = DownloadStatus.Queued, CreatedAt = DateTime.UtcNow });
                await context.SaveChangesAsync();
            }

            var filter = LibraryShowFilter.Apply(new LibraryFilter(), LibraryShow.NotDownloaded, DateTime.UtcNow);
            var shown = (await repository.GetPageAsync(filter, VideoSortBy.Title, false, 0, 100)).Select(v => v.Title);
            var counts = await repository.GetSystemViewCountsAsync();

            shown.Should().BeEquivalentTo("File deleted", "Queued");
            counts.NotDownloaded.Should().Be(2);
            counts.For(LibraryShow.NotDownloaded).Should().Be(await repository.CountAsync(filter));
            (await repository.GetSystemViewCountsAsync(new LibraryFilter { SearchText = "deleted" })).NotDownloaded
                .Should().Be(1, "the count within a search follows the same rule");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }
}
