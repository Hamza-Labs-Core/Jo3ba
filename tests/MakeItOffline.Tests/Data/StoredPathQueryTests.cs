using System;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.Data;

/// <summary>
/// Queries that look a row up by a path: a library can store a path in other casing or with other slashes than the
/// path asked for (on Windows the same file), so the paths are compared in memory, not in SQL. The Windows rules are
/// passed in, so these run the same on every system.
/// </summary>
public sealed class StoredPathQueryTests : IDisposable
{
    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly DbContextOptions<MakeItOfflineDbContext> _options;

    public StoredPathQueryTests()
    {
        _connection.Open();
        _options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        using var context = new MakeItOfflineDbContext(_options);
        context.Database.EnsureCreated();
    }

    public void Dispose() => _connection.Dispose();

    private MakeItOfflineDbContext Context() => new(_options);

    private async Task<Video> AddAsync(Video video)
    {
        await using var context = Context();
        context.Videos.Add(video);
        await context.SaveChangesAsync();
        return video;
    }

    private static Video Downloaded(string storedPath) => new()
    {
        Url = "https://example.com/watch?v=abc",
        Title = "A video",
        Status = DownloadStatus.Complete,
        FilePath = storedPath,
        DownloadedAt = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
        FileSizeBytes = 1234,
        CreatedAt = DateTime.UtcNow
    };

    [Theory]
    [InlineData(@"C:/Users/U/Videos/Channel/A Video.mp4")]
    [InlineData(@"c:\users\u\videos\channel\a video.MP4")]
    [InlineData(@"C:\Users\u\Videos\Channel\A Video.mp4")]
    public async Task FileLinkRepair_IsUnchanged_FindsARowStoredInAnotherFormOnWindows(string stored)
    {
        var row = await AddAsync(Downloaded(stored));
        var asked = new Video
        {
            Id = row.Id,
            Url = row.Url,
            Title = row.Title,
            DownloadedAt = row.DownloadedAt,
            FileSizeBytes = row.FileSizeBytes,
            FilePath = @"C:\Users\u\Videos\Channel\A Video.mp4"
        };

        await using var context = Context();
        (await FileLinkRepair.IsUnchangedAsync(context, asked, windows: true)).Should().BeTrue();
    }

    [Fact]
    public async Task FileLinkRepair_IsUnchanged_MissesAnotherFileAndOtherCasingOutsideWindows()
    {
        var row = await AddAsync(Downloaded("/home/u/Videos/A Video.mp4"));
        var asked = new Video
        {
            Id = row.Id,
            Url = row.Url,
            Title = row.Title,
            DownloadedAt = row.DownloadedAt,
            FileSizeBytes = row.FileSizeBytes,
            FilePath = "/home/u/Videos/a video.mp4"
        };

        await using var context = Context();
        (await FileLinkRepair.IsUnchangedAsync(context, asked, windows: false)).Should().BeFalse("Linux file names differ by case");
        asked.FilePath = "/home/u/Videos/A Video.mp4";
        (await FileLinkRepair.IsUnchangedAsync(context, asked, windows: false)).Should().BeTrue();
        asked.FilePath = @"C:\Other\A Video.mp4";
        (await FileLinkRepair.IsUnchangedAsync(context, asked, windows: true)).Should().BeFalse();
    }

    [Theory]
    [InlineData(@"D:/Downloads/Split/Kept Name.f137.mp4", false)]
    [InlineData(@"d:\downloads\split\KEPT NAME.F137.MP4", false)]
    [InlineData(@"D:\Downloads\Split\Kept Name.f140.m4a", true)]
    public async Task SplitRepair_FindRow_FindsARowStoredInAnotherFormOnWindows(string stored, bool asPartial)
    {
        var video = Downloaded(stored);
        if (asPartial)
        {
            video.FilePath = null;
            video.PartialFilePath = stored;
            video.Status = DownloadStatus.Failed;
        }

        var row = await AddAsync(video);
        await AddAsync(new Video { Url = "https://example.com/other", Title = "Other", FilePath = @"D:\Downloads\Split\Other.mp4", CreatedAt = DateTime.UtcNow });

        await using var context = Context();
        var found = await SplitDownloadRepairService.FindRowForFilesAsync(context,
            @"D:\Downloads\Split\Kept Name.f137.mp4", @"D:\Downloads\Split\Kept Name.f140.m4a", windows: true, CancellationToken.None);

        found.Should().NotBeNull();
        found!.Id.Should().Be(row.Id);
    }

    [Fact]
    public async Task SplitRepair_FindRow_TakesNoOtherFileWithTheSameNameOrAWildcardMatch()
    {
        await AddAsync(Downloaded(@"D:\Elsewhere\Kept Name.f137.mp4"));
        await AddAsync(Downloaded(@"D:\Downloads\Split\Kept_Name.f137.mp4"));

        await using var context = Context();
        (await SplitDownloadRepairService.FindRowForFilesAsync(context,
            @"D:\Downloads\Split\Kept Name.f137.mp4", @"D:\Downloads\Split\Kept Name.f140.m4a", windows: true, CancellationToken.None))
            .Should().BeNull();
        (await SplitDownloadRepairService.FindRowForFilesAsync(context,
            "/srv/split/Kept Name.f137.mp4", "/srv/split/Kept Name.f140.m4a", windows: false, CancellationToken.None))
            .Should().BeNull();
    }
}
