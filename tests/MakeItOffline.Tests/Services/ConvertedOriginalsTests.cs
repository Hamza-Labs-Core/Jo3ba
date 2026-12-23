using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>Deleting the original and renaming the thumbnail after a conversion (ST13).</summary>
public sealed class ConvertedOriginalsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("jo3ba-originals-").FullName;
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly Factory _factory;
    private readonly FakeTrash _trash = new();
    private readonly Video _video;
    private readonly string _output;

    public ConvertedOriginalsTests()
    {
        _connection.Open();
        _factory = new Factory(new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options);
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
        return db.Videos.Single();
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

    private sealed class Factory(DbContextOptions<MakeItOfflineDbContext> options) : IDbContextFactory<MakeItOfflineDbContext>
    {
        public MakeItOfflineDbContext CreateDbContext() => new(options);
    }
}
