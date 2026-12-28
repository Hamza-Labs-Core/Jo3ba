using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.Data;

/// <summary>A start works out the numbers SQLite plans its queries with only when they are missing or out of date.</summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class AnalyzeOnStartTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"analyze-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    private MakeItOfflineDbContext Open() => new(new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite($"Data Source={_path}").Options);

    private async Task AddVideosAsync(int from, int count)
    {
        await using var context = Open();
        context.Videos.AddRange(Enumerable.Range(from, count).Select(i => new Video { Url = $"https://example.com/{i}", Title = $"Video {i}" }));
        await context.SaveChangesAsync();
    }

    /// <summary>Starts again and tells whether ANALYZE ran: it replaces the row this puts there.</summary>
    private async Task<bool> StartAnalyzesAsync()
    {
        await using (var context = Open())
            await context.Database.ExecuteSqlRawAsync("DELETE FROM sqlite_stat1 WHERE tbl = 'Tags'; INSERT INTO sqlite_stat1(tbl, idx, stat) VALUES('Tags', 'marker', '1')");
        using (var service = new DatabaseService(_path))
            await service.InitializeAsync();
        await using var after = Open();
        return await after.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sqlite_stat1 WHERE idx = 'marker'").SingleAsync() == 0;
    }

    [Fact]
    public async Task Start_ShouldAnalyzeOnlyANewIndexOrALibraryThatChangedMuch()
    {
        using (var service = new DatabaseService(_path))
            await service.InitializeAsync();
        await AddVideosAsync(0, 100);
        (await StartAnalyzesAsync()).Should().BeTrue("the library was empty at the last start");

        await AddVideosAsync(100, 5);
        (await StartAnalyzesAsync()).Should().BeFalse("a few more videos change no plan");

        await AddVideosAsync(200, 20);
        (await StartAnalyzesAsync()).Should().BeTrue("the library grew by a fifth");

        await using (var context = Open())
            await context.Database.ExecuteSqlRawAsync("DROP INDEX IX_Videos_Pending");
        (await StartAnalyzesAsync()).Should().BeTrue("an index was added");
        (await StartAnalyzesAsync()).Should().BeFalse();
    }
}
