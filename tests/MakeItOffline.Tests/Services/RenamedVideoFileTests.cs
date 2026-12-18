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
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// A downloaded video whose file was remuxed, re-encoded, converted or renamed after the download (Tartube #714, #774):
/// the library finds the file it went to instead of showing the video as missing or not downloaded.
/// </summary>
public sealed class RenamedVideoFileTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", $"renamed-{Guid.NewGuid():N}");

    public RenamedVideoFileTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        _connection.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private static readonly string Folder = Path.Combine("library", "Channel");

    private static string In(string name) => Path.Combine(Folder, name);

    private static Func<string, IReadOnlyList<string>?> Listing(params string[] names) =>
        folder => folder == Folder ? names.Select(In).ToList() : null;

    [Fact]
    public void FindRenamedFile_ShouldFindTheSameNameWithAnotherExtension()
    {
        var found = MissingVideoDetector.FindRenamedFile(In("Talk.webm"), "abcdefghijk",
            Listing("Talk.mp4", "Talk.jpg", "Talk.info.json", "Other.mkv"));

        found.Should().Be(In("Talk.mp4"));
    }

    [Fact]
    public void FindRenamedFile_ShouldFindTheOneFileWithTheVideosId()
    {
        var found = MissingVideoDetector.FindRenamedFile(In("Old title.mp4"), "abcdefghijk",
            Listing("New title [abcdefghijk].mkv", "New title [abcdefghijk].jpg", "Another [zzzzzzzzzzz].mp4"));

        found.Should().Be(In("New title [abcdefghijk].mkv"));
    }

    [Theory]
    [InlineData("Talk.f137.mp4", "Talk.f251.webm")]
    [InlineData("Talk.mp4", "Talk.mkv")]
    [InlineData("Talk.webm.part", "Talk.jpg")]
    public void FindRenamedFile_ShouldNotGuess(string first, string second)
    {
        MissingVideoDetector.FindRenamedFile(In("Talk.webm"), "abcdefghijk", Listing(first, second))
            .Should().BeNull("unfinished pieces, side files and a choice of two files are never taken");
    }

    [Fact]
    public void FindRenamedFile_ShouldNotTakeAFileAnotherVideoHas()
    {
        MissingVideoDetector.FindRenamedFile(In("Talk.webm"), null, Listing("Talk.mp4"), file => file == In("Talk.mp4"))
            .Should().BeNull();
    }

    [Fact]
    public void FindRenamedFile_WhenTheFolderIsGone_ShouldFindNothing()
    {
        MissingVideoDetector.FindRenamedFile(Path.Combine("elsewhere", "Talk.webm"), "abcdefghijk", Listing("Talk.mp4"))
            .Should().BeNull();
    }

    [Fact]
    public void Audit_ShouldRelinkInsteadOfMarkingMissing()
    {
        var moved = new Video { Id = 1, Title = "Moved", Url = "u1", FilePath = In("Moved.webm"), Status = DownloadStatus.Complete };
        var gone = new Video { Id = 2, Title = "Gone", Url = "u2", FilePath = In("Gone.webm"), Status = DownloadStatus.Complete };
        var wasMissing = new Video
        {
            Id = 3,
            Title = "Back",
            Url = "u3",
            FilePath = In("Back.webm"),
            Status = DownloadStatus.Complete,
            IsMissing = true,
            MissingReason = MissingVideoDetector.MissingOnDiskReason
        };

        var audit = MissingVideoDetector.Audit([moved, gone, wasMissing], _ => false,
            video => video.Id == 2 ? null : Path.ChangeExtension(video.FilePath!, ".mkv"));

        audit.MissingOnDiskIds.Should().Equal(2);
        audit.Relinked.Select(r => (r.VideoId, r.NewPath)).Should().Equal((1, In("Moved.mkv")), (3, In("Back.mkv")));
        audit.RestoredOnDiskIds.Should().BeEmpty();
    }

    [Fact]
    public async Task ScanMissingVideos_ShouldPointTheLibraryAtARemuxedFile()
    {
        var remuxed = Path.Combine(_folder, "Talk.mp4");
        await File.WriteAllBytesAsync(remuxed, new byte[321]);
        var other = Path.Combine(_folder, "Kept.mkv");
        await File.WriteAllBytesAsync(other, new byte[5]);
        await using (var context = _factory.CreateDbContext())
        {
            context.Videos.AddRange(
                new Video
                {
                    Title = "Talk",
                    Url = "https://www.youtube.com/watch?v=abcdefghijk",
                    FilePath = Path.Combine(_folder, "Talk.webm"),
                    Format = "webm",
                    FileSizeBytes = 1,
                    Status = DownloadStatus.Complete,
                    IsMissing = true,
                    MissingReason = MissingVideoDetector.MissingOnDiskReason,
                    CreatedAt = DateTime.UtcNow
                },
                new Video
                {
                    Title = "Kept",
                    Url = "https://www.youtube.com/watch?v=zzzzzzzzzzz",
                    FilePath = other,
                    Status = DownloadStatus.Complete,
                    CreatedAt = DateTime.UtcNow
                },
                new Video
                {
                    // Its file of the same name belongs to "Kept": never taken for this one
                    Title = "Kept twin",
                    Url = "https://www.youtube.com/watch?v=yyyyyyyyyyy",
                    FilePath = Path.Combine(_folder, "Kept.webm"),
                    Status = DownloadStatus.Complete,
                    CreatedAt = DateTime.UtcNow
                });
            await context.SaveChangesAsync();
        }

        var audit = await new VideoStateService(_factory).ScanMissingVideosAsync();

        audit.Relinked.Should().ContainSingle().Which.NewPath.Should().Be(remuxed);
        await using (var context = _factory.CreateDbContext())
        {
            var talk = await context.Videos.SingleAsync(v => v.Title == "Talk");
            talk.FilePath.Should().Be(remuxed);
            talk.Format.Should().Be("mp4");
            talk.FileSizeBytes.Should().Be(321);
            talk.IsMissing.Should().BeFalse();
            talk.MissingReason.Should().BeNull();
            var twin = await context.Videos.SingleAsync(v => v.Title == "Kept twin");
            twin.IsMissing.Should().BeTrue();
            twin.FilePath.Should().Be(Path.Combine(_folder, "Kept.webm"));
        }
    }

    [Theory]
    [InlineData("C:/v/Talk.MP4", "webm", "mp4")]
    [InlineData("/v/Talk.mkv", null, "mkv")]
    [InlineData(null, "webm", "webm")]
    [InlineData("/v/Talk", "webm", "webm")]
    public void FormatOfSavedFile_ShouldBeTheSavedFilesExtension(string? saved, string? reported, string expected)
    {
        DownloadService.FormatOfSavedFile(saved, reported).Should().Be(expected);
    }
}
