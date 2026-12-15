using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Import;
using MakeItOffline.Avalonia.Services.Import;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Services.Import;

/// <summary>
/// Importing Tartube's marks: new videos get them, importing again adds them, and nothing is ever turned off.
/// Uses a temporary database and an export built in memory.
/// </summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class TartubeImportServiceTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"tartube-import-{Guid.NewGuid():N}.db");
    private readonly TestDbContextFactory _factory;

    public TartubeImportServiceTests()
    {
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite($"Data Source={_path}").Options;
        using (var context = new MakeItOfflineDbContext(options))
        {
            context.Database.EnsureCreated();
        }

        _factory = new TestDbContextFactory(options);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    private static TartubeMediaObject Video(int dbId, string id, Action<TartubeMediaObject>? flags = null)
    {
        var video = new TartubeMediaObject
        {
            Type = "video",
            DbId = dbId,
            Name = $"Video {id}",
            Source = $"https://www.youtube.com/watch?v={id}",
            Vid = id
        };
        flags?.Invoke(video);
        return video;
    }

    /// <summary>A channel holding one video of each mark and one with none.</summary>
    private static TartubeExportData Export(params TartubeMediaObject[] videos)
    {
        var channel = new TartubeMediaObject
        {
            Type = "channel",
            DbId = 1,
            Name = "Marks channel",
            Source = "https://www.youtube.com/@markschannel",
            DbDict = videos.ToDictionary(v => v.DbId.ToString(), v => v)
        };
        return new TartubeExportData
        {
            Export = new TartubeExport
            {
                ScriptName = "tartube",
                ScriptVersion = "2.5.0",
                DbDict = new Dictionary<string, TartubeMediaObject> { ["1"] = channel }
            }
        };
    }

    private static TartubeExportData EveryMark() => Export(
        Video(2, "favourite01", v => v.FavFlag = true),
        Video(3, "bookmark001", v => v.BookmarkFlag = true),
        Video(4, "waiting0001", v => v.WaitingFlag = true),
        Video(5, "archived001", v => v.ArchiveFlag = true),
        Video(6, "newvideo001", v => v.NewFlag = true),
        Video(7, "unmarked001"));

    private async Task<ImportStatistics> ImportAsync(TartubeExportData data, ImportOptions? options = null)
    {
        await using var context = _factory.CreateDbContext();
        var service = new TartubeImportService(
            context,
            new ChannelRepository(_factory),
            new PlaylistRepository(_factory),
            new VideoRepository(_factory),
            new TartubeDataMapper());

        var result = await service.ImportAsync(data, options ?? new ImportOptions());
        result.Success.Should().BeTrue(result.ErrorMessage);
        return result.Data!;
    }

    private async Task<Video> VideoAsync(string id)
    {
        await using var context = _factory.CreateDbContext();
        return await context.Videos.AsNoTracking().SingleAsync(v => v.Url.EndsWith(id));
    }

    [Fact]
    public async Task NewVideos_ShouldGetTheirMarks()
    {
        var stats = await ImportAsync(EveryMark());

        (await VideoAsync("favourite01")).IsFavorite.Should().BeTrue();
        (await VideoAsync("bookmark001")).IsBookmarked.Should().BeTrue();
        var waiting = await VideoAsync("waiting0001");
        waiting.IsWatchLater.Should().BeTrue();
        waiting.Status.Should().Be((await VideoAsync("unmarked001")).Status, "waiting is watch later, not a download");
        (await VideoAsync("archived001")).IsArchived.Should().BeTrue();
        (await VideoAsync("newvideo001")).IsNew.Should().BeTrue();

        var unmarked = await VideoAsync("unmarked001");
        unmarked.IsFavorite.Should().BeFalse();
        unmarked.IsBookmarked.Should().BeFalse();
        unmarked.IsWatchLater.Should().BeFalse();
        unmarked.IsArchived.Should().BeFalse();
        unmarked.IsNew.Should().BeFalse();

        stats.ImportedVideos.Should().Be(6);
        stats.MarkedFavorites.Should().Be(1);
        stats.MarkedBookmarks.Should().Be(1);
        stats.MarkedWatchLater.Should().Be(1);
        stats.MarkedArchived.Should().Be(1);
        stats.MarkedNew.Should().Be(1);
    }

    [Fact]
    public async Task ImportingAgainWithSkipDuplicates_ShouldAddTheMarks()
    {
        // An import from before marks were kept
        await ImportAsync(EveryMark(), new ImportOptions { ImportUserMarks = false });
        (await VideoAsync("favourite01")).IsFavorite.Should().BeFalse();

        var stats = await ImportAsync(EveryMark(), new ImportOptions { SkipDuplicates = true });

        stats.SkippedVideos.Should().Be(6);
        (await VideoAsync("favourite01")).IsFavorite.Should().BeTrue();
        (await VideoAsync("bookmark001")).IsBookmarked.Should().BeTrue();
        (await VideoAsync("waiting0001")).IsWatchLater.Should().BeTrue();
        (await VideoAsync("archived001")).IsArchived.Should().BeTrue();
        (await VideoAsync("newvideo001")).IsNew.Should().BeFalse("only newly imported videos become new");
        stats.MarkedFavorites.Should().Be(1);
        stats.MarkedBookmarks.Should().Be(1);
        stats.MarkedWatchLater.Should().Be(1);
        stats.MarkedArchived.Should().Be(1);
        stats.MarkedNew.Should().Be(0);
    }

    [Fact]
    public async Task ImportingAgainWithUpdates_ShouldAddTheMarks()
    {
        await ImportAsync(EveryMark(), new ImportOptions { ImportUserMarks = false });

        var stats = await ImportAsync(EveryMark(), new ImportOptions { SkipDuplicates = false });

        stats.UpdatedVideos.Should().Be(6);
        (await VideoAsync("bookmark001")).IsBookmarked.Should().BeTrue();
        stats.MarkedBookmarks.Should().Be(1);
    }

    [Fact]
    public async Task AMarkTheUserTurnedOff_ShouldStayOffWhenTheExportHasNoFlag()
    {
        await ImportAsync(EveryMark());
        await using (var context = _factory.CreateDbContext())
        {
            var video = await context.Videos.SingleAsync(v => v.Url.EndsWith("bookmark001"));
            video.IsBookmarked = false;
            video.BookmarkedAt = null;
            await context.SaveChangesAsync();
        }

        // Tartube no longer has the bookmark either
        await ImportAsync(Export(Video(3, "bookmark001"), Video(2, "favourite01", v => v.FavFlag = true)));

        (await VideoAsync("bookmark001")).IsBookmarked.Should().BeFalse();
        (await VideoAsync("favourite01")).IsFavorite.Should().BeTrue();
    }

    [Fact]
    public async Task OptionTurnedOff_ShouldImportNoMarks()
    {
        var stats = await ImportAsync(EveryMark(), new ImportOptions { ImportUserMarks = false });

        await using var context = _factory.CreateDbContext();
        context.Videos.Count(v => v.IsFavorite || v.IsBookmarked || v.IsWatchLater || v.IsArchived || v.IsNew).Should().Be(0);
        stats.TotalMarked.Should().Be(0);
    }

    [Fact]
    public async Task Preview_ShouldCountTheMarks()
    {
        await using var context = _factory.CreateDbContext();
        var service = new TartubeImportService(context, new ChannelRepository(_factory), new PlaylistRepository(_factory),
            new VideoRepository(_factory), new TartubeDataMapper());

        var stats = await service.GetStatisticsAsync(EveryMark(), new ImportOptions());
        var without = await service.GetStatisticsAsync(EveryMark(), new ImportOptions { ImportUserMarks = false });

        stats.MarkedVideosSummary.Should().Be("1 favourite, 1 bookmark, 1 watch later, 1 archived, 1 new");
        without.TotalMarked.Should().Be(0);
    }
}
