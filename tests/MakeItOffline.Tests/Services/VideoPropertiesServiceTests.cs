using System;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>Editable video properties (LI11) and kept errors and warnings (LI32) in a video's details.</summary>
public sealed class VideoPropertiesServiceTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly string _folder;

    public VideoPropertiesServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        _folder = Path.Combine(Path.GetTempPath(), "jo3ba-props-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        _connection.Dispose();
        try { Directory.Delete(_folder, true); } catch (IOException) { }
    }

    private VideoPropertiesService Service() => new(_factory, () => Now);

    private async Task<int> AddVideoAsync(string title, string? filePath = null, DownloadStatus status = DownloadStatus.Failed)
    {
        await using var context = _factory.CreateDbContext();
        var video = new Video { Title = title, Url = "https://example.com/" + title, Status = status, FilePath = filePath };
        context.Videos.Add(video);
        await context.SaveChangesAsync();
        return video.Id;
    }

    private string WriteFile(string name, int bytes)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    [Fact]
    public async Task SaveAsync_ShouldSaveTheDescriptionAndEveryMark()
    {
        var id = await AddVideoAsync("one");

        var saved = await Service().SaveAsync(id, new VideoPropertiesEdit("My notes", true, true, true, true, true));

        saved.Should().NotBeNull();
        await using var check = _factory.CreateDbContext();
        var video = await check.Videos.SingleAsync();
        video.Description.Should().Be("My notes");
        video.IsFavorite.Should().BeTrue();
        video.FavoriteChangedAt.Should().Be(Now);
        video.IsNew.Should().BeTrue();
        video.IsWatchLater.Should().BeTrue();
        video.IsBookmarked.Should().BeTrue();
        (await check.WatchHistories.SingleAsync()).IsWatched.Should().BeTrue("watched is kept in the watch history");

        await Service().SaveAsync(id, new VideoPropertiesEdit("  ", false, false, false, false, false));
        await using var after = _factory.CreateDbContext();
        var cleared = await after.Videos.SingleAsync();
        cleared.Description.Should().BeNull("a blank description is no description");
        cleared.IsFavorite.Should().BeFalse();
        cleared.IsNew.Should().BeFalse();
        cleared.IsWatchLater.Should().BeFalse();
        cleared.IsBookmarked.Should().BeFalse();
        (await after.WatchHistories.SingleAsync()).IsWatched.Should().BeFalse();
    }

    [Fact]
    public async Task SaveAsync_ShouldReturnNull_WhenTheVideoIsGone()
    {
        (await Service().SaveAsync(42, new VideoPropertiesEdit("x", false, false, false, false, false))).Should().BeNull();
    }

    [Fact]
    public async Task SetFileAsync_ShouldMakeTheFileTheVideosDownload()
    {
        var id = await AddVideoAsync("one");
        await using (var context = _factory.CreateDbContext())
        {
            var video = await context.Videos.SingleAsync();
            video.IsMissing = true;
            video.MissingReason = "gone";
            video.ErrorMessage = "HTTP 403";
            await context.SaveChangesAsync();
        }

        var path = WriteFile("one.mp4", 1234);
        var change = await Service().SetFileAsync(id, path);

        change.Problem.Should().BeNull();
        await using var check = _factory.CreateDbContext();
        var saved = await check.Videos.SingleAsync();
        saved.FilePath.Should().Be(Path.GetFullPath(path));
        saved.FileSizeBytes.Should().Be(1234);
        saved.Status.Should().Be(DownloadStatus.Complete);
        saved.DownloadedAt.Should().Be(Now);
        saved.IsMissing.Should().BeFalse();
        saved.MissingReason.Should().BeNull();
        saved.ErrorMessage.Should().BeNull();
        File.Exists(path).Should().BeTrue("nothing on disk is moved");
    }

    [Fact]
    public async Task SetFileAsync_ShouldRefuseAMissingFile_AndAFileAnotherVideoUses()
    {
        var path = WriteFile("taken.mp4", 10);
        await AddVideoAsync("owner", path, DownloadStatus.Complete);
        var id = await AddVideoAsync("other");

        var missing = await Service().SetFileAsync(id, Path.Combine(_folder, "nope.mp4"));
        missing.Video.Should().BeNull();
        missing.Problem.Should().NotBeNullOrEmpty();

        var taken = await Service().SetFileAsync(id, path);
        taken.Video.Should().BeNull();
        taken.Problem.Should().Contain("owner");

        await using var check = _factory.CreateDbContext();
        (await check.Videos.SingleAsync(v => v.Id == id)).FilePath.Should().BeNull();
    }

    [Fact]
    public async Task SetFileAsync_ShouldCompareWindowsPathsWithoutCase()
    {
        var path = WriteFile("Case.mp4", 10);
        await AddVideoAsync("owner", path.ToUpperInvariant(), DownloadStatus.Complete);
        var id = await AddVideoAsync("other");

        var change = await Service().SetFileAsync(id, path, windows: true);

        change.Video.Should().BeNull("on Windows the same file in other casing is the same file");
    }

    [Fact]
    public async Task ClearErrorsAndWarningsAsync_ShouldClearBoth()
    {
        var id = await AddVideoAsync("one");
        await using (var context = _factory.CreateDbContext())
        {
            var video = await context.Videos.SingleAsync();
            video.ErrorMessage = "HTTP 403";
            video.WarningMessage = "Subtitles not found";
            await context.SaveChangesAsync();
        }

        (await Service().ClearErrorsAndWarningsAsync(id)).Should().BeTrue();
        (await Service().ClearErrorsAndWarningsAsync(99)).Should().BeFalse();

        await using var check = _factory.CreateDbContext();
        var saved = await check.Videos.SingleAsync();
        saved.HasErrorsOrWarnings.Should().BeFalse();
    }

    [Fact]
    public async Task Dialog_ShouldEditTheVideo_AndSayItChanged()
    {
        var id = await AddVideoAsync("one");
        Video video;
        await using (var context = _factory.CreateDbContext())
        {
            video = await context.Videos.SingleAsync();
            video.ErrorMessage = "HTTP 403";
            video.WarningMessage = "Subtitles not found";
            await context.SaveChangesAsync();
        }

        var path = WriteFile("one.mp4", 50);
        var dialog = new VideoInfoDialogViewModel(video) { Properties = Service() };
        dialog.PickFile = () => Task.FromResult<string?>(path);

        dialog.CanEdit.Should().BeTrue();
        dialog.HasErrorsOrWarnings.Should().BeTrue();
        dialog.ErrorsAndWarnings.Should().Contain("HTTP 403").And.Contain("Subtitles not found");

        dialog.EditDescription = "Edited";
        dialog.EditBookmarked = true;
        await dialog.SavePropertiesCommand.ExecuteAsync(null);
        await dialog.ChangeFileCommand.ExecuteAsync(null);
        await dialog.ClearErrorsAndWarningsCommand.ExecuteAsync(null);

        dialog.Changed.Should().BeTrue();
        dialog.HasErrorsOrWarnings.Should().BeFalse();
        dialog.Video.Description.Should().Be("Edited");
        dialog.Video.IsBookmarked.Should().BeTrue();
        dialog.Video.FilePath.Should().Be(Path.GetFullPath(path));
        dialog.Video.Status.Should().Be(DownloadStatus.Complete);

        await using var check = _factory.CreateDbContext();
        var saved = await check.Videos.SingleAsync(v => v.Id == id);
        saved.Description.Should().Be("Edited");
        saved.IsBookmarked.Should().BeTrue();
        saved.WarningMessage.Should().BeNull();
    }

    [Fact]
    public void Dialog_ShouldNotEdit_WithoutAPropertiesService()
    {
        var dialog = new VideoInfoDialogViewModel(new Video { Title = "x", Url = "https://example.com/x" });
        dialog.CanEdit.Should().BeFalse();
    }
}
