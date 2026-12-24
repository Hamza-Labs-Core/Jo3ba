using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>Deleting the original and renaming the thumbnail after a conversion (ST13).</summary>
public sealed class ConvertedOriginalsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("jo3ba-originals-").FullName;
    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly Factory _factory;
    private readonly FakeTrash _trash = new();
    private readonly FailingSaves _saving = new();
    private readonly Video _video;
    private readonly string _output;

    public ConvertedOriginalsTests()
    {
        _connection.Open();
        _factory = new Factory(new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).AddInterceptors(_saving).Options);
        using var db = _factory.CreateDbContext();
        db.Database.EnsureCreated();
        _video = new Video { Title = "Talk", Url = "https://example.com/talk", FilePath = Make("talk.webm"), ThumbnailFilePath = Make("talk.jpg") };
        db.Videos.Add(_video);
        db.SaveChanges();
        _output = Make("talk small.mp4");
    }

    public void Dispose()
    {
        _connection.Dispose();
        Directory.Delete(_folder, true);
    }

    private string Make(string name)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, name);
        return path;
    }

    private Task<System.Collections.Generic.IReadOnlyList<string>> FinishAsync(FFmpegOptionSet set, string? input = null) =>
        new ConvertedOriginals(_factory, _trash, Mock.Of<ILoggerService>()).FinishAsync(_video, input ?? _video.FilePath!, _output, set);

    private Video Saved()
    {
        using var db = _factory.CreateDbContext();
        return db.Videos.Include(v => v.SubtitleFiles).OrderBy(v => v.Id).First();
    }

    [Fact]
    public async Task WithoutTheOptions_NothingChanges()
    {
        (await FinishAsync(new FFmpegOptionSet())).Should().BeEmpty();

        _trash.Trashed.Should().BeEmpty();
        Saved().FilePath.Should().EndWith("talk.webm");
    }

    [Fact]
    public async Task DeleteOriginal_PointsTheLibraryToTheNewFileFirst()
    {
        var original = _video.FilePath!;

        (await FinishAsync(new FFmpegOptionSet { DeleteOriginal = true, RenameThumbnail = true }, original)).Should().BeEmpty();

        _trash.Trashed.Should().Equal(original);
        Saved().FilePath.Should().Be(_output);
        Saved().ThumbnailFilePath.Should().EndWith("talk small.jpg");
        File.Exists(Saved().ThumbnailFilePath).Should().BeTrue();
        _video.FilePath.Should().Be(_output);
    }

    [Fact]
    public async Task DeleteOriginal_KeepsItWhenThereIsNoNewFile()
    {
        File.WriteAllText(_output, "");

        (await FinishAsync(new FFmpegOptionSet { DeleteOriginal = true })).Should().ContainSingle();

        _trash.Trashed.Should().BeEmpty();
        Saved().FilePath.Should().EndWith("talk.webm");
    }

    [Fact]
    public async Task DeleteOriginal_NeverDeletesTheVideoForAPictureOfIt()
    {
        await FinishAsync(new FFmpegOptionSet { DeleteOriginal = true, Output = FFmpegOutput.Thumbnail });

        _trash.Trashed.Should().BeEmpty();
    }

    [Fact]
    public async Task DeleteOriginal_OfAThumbnail_ChangesOnlyTheThumbnail()
    {
        var thumbnail = _video.ThumbnailFilePath!;

        await FinishAsync(new FFmpegOptionSet { DeleteOriginal = true, Source = FFmpegSource.Thumbnail, Output = FFmpegOutput.Thumbnail }, thumbnail);

        _trash.Trashed.Should().Equal(thumbnail);
        Saved().ThumbnailFilePath.Should().Be(_output);
        Saved().FilePath.Should().EndWith("talk.webm");
    }

    [Fact]
    public async Task RenameThumbnail_NeverReplacesAnotherFile()
    {
        Make("talk small.jpg");

        (await FinishAsync(new FFmpegOptionSet { RenameThumbnail = true })).Should().ContainSingle().Which.Should().Contain("talk.jpg");

        Saved().ThumbnailFilePath.Should().EndWith("talk.jpg");
        File.Exists(_video.ThumbnailFilePath).Should().BeTrue();
    }

    private void Change(Action<MakeItOfflineDbContext> change)
    {
        using var db = _factory.CreateDbContext();
        change(db);
        db.SaveChanges();
    }

    [Fact]
    public async Task DeleteOriginal_KeepsAFileThatAnotherVideoUses()
    {
        var original = _video.FilePath!;
        // Stored in another form of the same path
        var stored = OperatingSystem.IsWindows() ? original.ToUpperInvariant().Replace('\\', '/') : original;
        Change(db => db.Videos.Add(new Video { Title = "Twin", Url = "https://example.com/twin", FilePath = stored }));
        Make("talk.en.srt");

        (await FinishAsync(new FFmpegOptionSet { DeleteOriginal = true })).Should().ContainSingle()
            .Which.Should().EndWith(Loc.T("ConvertVideoDialog.UsedByAnotherVideo"));

        _trash.Trashed.Should().BeEmpty();
        Saved().FilePath.Should().Be(original);
        File.Exists(Path.Combine(_folder, "talk.en.srt")).Should().BeTrue("it belongs to both videos");
    }

    [Fact]
    public async Task AThumbnailThatAnotherVideoUses_IsNeitherDeletedNorRenamed()
    {
        var thumbnail = _video.ThumbnailFilePath!;
        Change(db => db.Videos.Add(new Video { Title = "Twin", Url = "https://example.com/twin", ThumbnailFilePath = thumbnail }));

        (await FinishAsync(new FFmpegOptionSet { DeleteOriginal = true, Source = FFmpegSource.Thumbnail }, thumbnail)).Should().ContainSingle();
        (await FinishAsync(new FFmpegOptionSet { RenameThumbnail = true })).Should().ContainSingle();

        _trash.Trashed.Should().BeEmpty();
        File.Exists(thumbnail).Should().BeTrue();
        Saved().ThumbnailFilePath.Should().Be(thumbnail);
    }

    [Fact]
    public async Task DeleteOriginal_GivesTheFilesOfTheVideoTheNewName()
    {
        var subtitle = Make("talk.en.srt");
        Make("talk.info.json");
        Make("talk 2.en.srt");
        Make("other.srt");
        Change(db => db.Videos.Include(v => v.SubtitleFiles).Single().SubtitleFiles.Add(
            new SubtitleFile { LanguageCode = "en", Format = "srt", FilePath = subtitle }));

        (await FinishAsync(new FFmpegOptionSet { DeleteOriginal = true })).Should().BeEmpty();

        Directory.GetFiles(_folder).Select(Path.GetFileName).Should().BeEquivalentTo(
            ["talk small.mp4", "talk small.en.srt", "talk small.info.json", "talk small.jpg", "talk 2.en.srt", "other.srt"]);
        MisplacedVideoMover.CompanionFiles(_output).Should().HaveCount(3);
        Saved().FilePath.Should().Be(_output);
        Saved().ThumbnailFilePath.Should().EndWith("talk small.jpg");
        Saved().SubtitleFiles.Single().FilePath.Should().EndWith("talk small.en.srt");
        _video.ThumbnailFilePath.Should().EndWith("talk small.jpg");
    }

    [Fact]
    public async Task DeleteOriginal_NeverRenamesOverAnotherFile_NorAFileOfAnotherVideo()
    {
        var shared = Make("talk.de.srt");
        Make("talk.en.srt");
        Make("talk small.en.srt");
        Change(db => db.Videos.Add(new Video
        {
            Title = "Twin",
            Url = "https://example.com/twin",
            SubtitleFiles = [new SubtitleFile { LanguageCode = "de", Format = "srt", FilePath = shared }]
        }));

        (await FinishAsync(new FFmpegOptionSet { DeleteOriginal = true })).Should().ContainSingle().Which.Should().Contain("talk.en.srt");

        File.ReadAllText(Path.Combine(_folder, "talk small.en.srt")).Should().Be("talk small.en.srt");
        File.Exists(Path.Combine(_folder, "talk.en.srt")).Should().BeTrue();
        File.Exists(shared).Should().BeTrue();
        Saved().ThumbnailFilePath.Should().EndWith("talk small.jpg", "the others are still renamed");
    }

    [Fact]
    public async Task DeleteOriginal_DoesNotTakeTheNewFileForOneOfTheOldOnes()
    {
        // "talk.small.gif" is named after "talk" like a picture of it
        var gif = Make("talk.small.gif");

        await new ConvertedOriginals(_factory, _trash, Mock.Of<ILoggerService>())
            .FinishAsync(_video, _video.FilePath!, gif, new FFmpegOptionSet { DeleteOriginal = true, Output = FFmpegOutput.Gif });

        File.Exists(gif).Should().BeTrue();
        Saved().FilePath.Should().Be(gif);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenTheLibraryCannotBeSaved_EveryFileStays(bool locked)
    {
        var (original, thumbnail) = (_video.FilePath!, _video.ThumbnailFilePath!);
        _saving.Error = locked ? new SqliteException("database is locked", 5) : new DbUpdateException("not saved");

        (await FinishAsync(new FFmpegOptionSet { DeleteOriginal = true, RenameThumbnail = true })).Should().HaveCount(2);

        _saving.Error = null;
        _trash.Trashed.Should().BeEmpty();
        File.Exists(original).Should().BeTrue();
        File.Exists(thumbnail).Should().BeTrue("the renamed thumbnail is put back");
        Saved().ThumbnailFilePath.Should().Be(thumbnail);
        Saved().FilePath.Should().Be(original);
    }

    private sealed class FailingSaves : SaveChangesInterceptor
    {
        public Exception? Error { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default) => Error != null ? throw Error : ValueTask.FromResult(result);
    }

    private sealed class Factory(DbContextOptions<MakeItOfflineDbContext> options) : IDbContextFactory<MakeItOfflineDbContext>
    {
        public MakeItOfflineDbContext CreateDbContext() => new(options);
    }
}
