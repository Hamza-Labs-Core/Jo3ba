using System;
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
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Data;

/// <summary>
/// The full-text search index: made on start (or in the background for a large library), kept in step by triggers,
/// and rebuilt on request.
/// </summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class SearchIndexSetupTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"fts-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
        File.Delete(_path + "-wal");
        File.Delete(_path + "-shm");
    }

    private MakeItOfflineDbContext Open() => new(new DbContextOptionsBuilder<MakeItOfflineDbContext>()
        .UseSqlite($"Data Source={_path}")
        .Options);

    private async Task<string[]> NamesAsync(string type)
    {
        await using var connection = new SqliteConnection($"Data Source={_path}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = $type";
        command.Parameters.AddWithValue("$type", type);
        await using var reader = await command.ExecuteReaderAsync();
        var names = new System.Collections.Generic.List<string>();
        while (await reader.ReadAsync())
            names.Add(reader.GetString(0));
        return names.ToArray();
    }

    /// <summary>The ids that the index finds for <paramref name="match"/>.</summary>
    private async Task<long[]> MatchAsync(string match, string table = LibraryIndexSetup.SearchTable)
    {
        await using var connection = new SqliteConnection($"Data Source={_path}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT rowid FROM {table} WHERE {table} MATCH $match ORDER BY rowid";
        command.Parameters.AddWithValue("$match", match);
        await using var reader = await command.ExecuteReaderAsync();
        var ids = new System.Collections.Generic.List<long>();
        while (await reader.ReadAsync())
            ids.Add(reader.GetInt64(0));
        return ids.ToArray();
    }

    private async Task<int> AddVideoAsync(string title, string? description = null, string? uploader = null)
    {
        await using var context = Open();
        var video = new Video
        {
            Url = $"https://example.com/{Guid.NewGuid():N}",
            Title = title,
            Description = description,
            Uploader = uploader,
            CreatedAt = DateTime.UtcNow
        };
        context.Videos.Add(video);
        await context.SaveChangesAsync();
        return video.Id;
    }

    /// <summary>An install from before the index: the database as it was, with videos added by raw SQL.</summary>
    private async Task MakeOldDatabaseAsync(int videos)
    {
        await new DatabaseService(_path).InitializeAsync();
        await using var connection = new SqliteConnection($"Data Source={_path}");
        await connection.OpenAsync();
        foreach (var statement in new[]
                 {
                     "DROP TRIGGER IF EXISTS videos_fts_ai", "DROP TRIGGER IF EXISTS videos_fts_ad",
                     "DROP TRIGGER IF EXISTS videos_fts_au", "DROP TABLE IF EXISTS videos_fts",
                     "DROP TRIGGER IF EXISTS videos_trigrams_ai", "DROP TRIGGER IF EXISTS videos_trigrams_ad",
                     "DROP TRIGGER IF EXISTS videos_trigrams_au", "DROP TABLE IF EXISTS videos_trigrams_vocab",
                     "DROP TABLE IF EXISTS videos_trigrams"
                 })
        {
            await using var drop = connection.CreateCommand();
            drop.CommandText = statement;
            await drop.ExecuteNonQueryAsync();
        }

        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync();
        await using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = "INSERT INTO Videos (Url, Title, Description, Uploader, Status, CreatedAt, IsFavorite, IsArchived) " +
                             "VALUES ($url, $title, 'An old description', 'Old uploader', 0, '2026-01-01 00:00:00', 0, 0)";
        var url = insert.Parameters.Add("$url", SqliteType.Text);
        var title = insert.Parameters.Add("$title", SqliteType.Text);
        for (var i = 0; i < videos; i++)
        {
            url.Value = $"https://example.com/old{i}";
            title.Value = $"Old video {i}";
            await insert.ExecuteNonQueryAsync();
        }

        await transaction.CommitAsync();
    }

    [Fact]
    public async Task NewDatabase_ShouldGetTheIndexAndItsThreeTriggers()
    {
        await new DatabaseService(_path).InitializeAsync();

        (await NamesAsync("table")).Should().Contain(LibraryIndexSetup.SearchTable);
        (await NamesAsync("trigger")).Should().Contain(["videos_fts_ai", "videos_fts_ad", "videos_fts_au"]);
        await using var context = Open();
        (await LibraryIndexSetup.IsSearchIndexReadyAsync(context)).Should().BeTrue();
    }

    [Fact]
    public async Task Start_ShouldBeIdempotent()
    {
        await new DatabaseService(_path).InitializeAsync();
        await AddVideoAsync("Kept title");

        await new DatabaseService(_path).InitializeAsync();
        await using var context = Open();
        var setup = new LibraryIndexSetup(context);
        var created = await setup.RunAsync();

        created.Should().BeEmpty();
        setup.SearchIndexPending.Should().BeFalse();
        (await MatchAsync("kept")).Should().HaveCount(1);
    }

    [Fact]
    public async Task InsertUpdateAndDelete_ShouldKeepTheIndexInStep()
    {
        await new DatabaseService(_path).InitializeAsync();
        var id = await AddVideoAsync("Seeded cooking show", "All about bread", "Chef uploader");

        (await MatchAsync("seed*")).Should().Equal(id);
        (await MatchAsync("Description : bread")).Should().Equal(id);
        (await MatchAsync("Uploader : chef")).Should().Equal(id);

        await using (var context = Open())
        {
            var video = await context.Videos.SingleAsync();
            video.Title = "Renamed gardening show";
            await context.SaveChangesAsync();
        }

        (await MatchAsync("seeded")).Should().BeEmpty();
        (await MatchAsync("gardening")).Should().Equal(id);

        await using (var context = Open())
        {
            context.Videos.Remove(await context.Videos.SingleAsync());
            await context.SaveChangesAsync();
        }

        (await MatchAsync("gardening")).Should().BeEmpty();
    }

    [Fact]
    public async Task Diacritics_ShouldNotMatter()
    {
        await new DatabaseService(_path).InitializeAsync();
        var id = await AddVideoAsync("Crème brûlée at the café");

        (await MatchAsync("creme brulee cafe")).Should().Equal(id);
    }

    [Fact]
    public async Task UpdatingThePath_ShouldNotTouchTheIndex()
    {
        await new DatabaseService(_path).InitializeAsync();
        await AddVideoAsync("A video");

        await using var connection = new SqliteConnection($"Data Source={_path}");
        await connection.OpenAsync();

        async Task<long> ChangesAfterAsync(string sql)
        {
            await using var before = connection.CreateCommand();
            before.CommandText = "SELECT total_changes()";
            var start = (long)(await before.ExecuteScalarAsync())!;
            await using var update = connection.CreateCommand();
            update.CommandText = sql;
            await update.ExecuteNonQueryAsync();
            await using var after = connection.CreateCommand();
            after.CommandText = "SELECT total_changes()";
            return (long)(await after.ExecuteScalarAsync())! - start;
        }

        // Changes made by triggers count too: one row means the index was not written
        (await ChangesAfterAsync("UPDATE Videos SET FilePath = '/videos/a.mp4', Status = 2")).Should().Be(1);
        (await ChangesAfterAsync("UPDATE Videos SET Title = Title")).Should().Be(1, "a title that did not change is not indexed again");
        (await ChangesAfterAsync("UPDATE Videos SET Title = 'Another video'")).Should().BeGreaterThan(1);
    }

    [Fact]
    public async Task ExistingDatabase_ShouldBeIndexedOnStartAndKeepItsData()
    {
        await MakeOldDatabaseAsync(1000);
        (await NamesAsync("table")).Should().NotContain(LibraryIndexSetup.SearchTable);

        await new DatabaseService(_path).InitializeAsync();
        await new DatabaseService(_path).InitializeAsync();

        (await MatchAsync("old")).Should().HaveCount(1000);
        (await MatchAsync("\"video 999\"")).Should().HaveCount(1);
        await using var context = Open();
        (await context.Videos.CountAsync()).Should().Be(1000);
    }

    [Fact]
    public async Task LargeLibrary_ShouldBeIndexedLaterNotOnStart()
    {
        await MakeOldDatabaseAsync(50);

        await using (var context = Open())
        {
            var setup = new LibraryIndexSetup(context) { InlineSearchIndexLimit = 10 };
            await setup.RunAsync();

            setup.SearchIndexPending.Should().BeTrue();
            (await LibraryIndexSetup.IsSearchIndexReadyAsync(context)).Should().BeFalse("searches use LIKE until it is built");
        }

        await using (var context = Open())
        {
            var result = await new LibraryIndexSetup(context).BuildSearchIndexAsync();

            result.Built.Should().BeTrue();
            result.Videos.Should().Be(50);
            (await LibraryIndexSetup.IsSearchIndexReadyAsync(context)).Should().BeTrue();
        }

        (await MatchAsync("old")).Should().HaveCount(50);
    }

    private Task<long[]> InsideAsync(string text) => MatchAsync($"\"{text}\"", LibraryIndexSetup.TrigramTable);

    [Fact]
    public async Task InsertUpdateAndDelete_ShouldKeepTheThreeLetterIndexInStep()
    {
        await new DatabaseService(_path).InitializeAsync();
        var id = await AddVideoAsync("YouTube", "videography", "Minitube");
        (await InsideAsync("outub")).Should().Equal(id);
        (await InsideAsync("eogra")).Should().Equal(id);

        await using (var context = Open())
        {
            (await context.Videos.SingleAsync()).Title = "Gardening";
            await context.SaveChangesAsync();
        }

        (await InsideAsync("outub")).Should().BeEmpty();
        (await InsideAsync("arden")).Should().Equal(id);
        (await InsideAsync("nitub")).Should().Equal(id);

        await using (var context = Open())
        {
            context.Videos.Remove(await context.Videos.SingleAsync());
            await context.SaveChangesAsync();
        }

        (await InsideAsync("arden")).Should().BeEmpty();
    }

    [Fact]
    public async Task ThreeLetterIndex_ShouldBeFilledLater_WhileVideosChange_AndGoOnAfterAnInterruption()
    {
        await MakeOldDatabaseAsync(1200);
        await using (var context = Open())
            await new LibraryIndexSetup(context) { InlineSearchIndexLimit = 10 }.RunAsync();

        // Interrupted after the first batch: the app was closed
        using (var closed = new System.Threading.CancellationTokenSource())
        await using (var context = Open())
        {
            var build = new LibraryIndexSetup(context).BuildSearchIndexAsync(closed.Token);
            while (!build.IsCompleted && !(await NamesAsync("table")).Contains(LibraryIndexSetup.TrigramTable))
                await Task.Delay(5);
            await Task.Delay(50);
            await closed.CancelAsync();
            await FluentActions.Awaiting(() => build).Should().ThrowAsync<OperationCanceledException>();
        }

        // Meanwhile a video is added, one is renamed and one is removed
        var added = await AddVideoAsync("Brandnew");
        await using (var context = Open())
        {
            (await LibraryIndexSetup.IsSearchIndexReadyAsync(context)).Should().BeFalse("not every video is in it");
            (await context.Videos.SingleAsync(v => v.Title == "Old video 1100")).Title = "Renamed";
            context.Videos.Remove(await context.Videos.SingleAsync(v => v.Title == "Old video 1150"));
            await context.SaveChangesAsync();
            var result = await new LibraryIndexSetup(context).BuildSearchIndexAsync();
            result.Built.Should().BeTrue();
            (await LibraryIndexSetup.IsSearchIndexReadyAsync(context)).Should().BeTrue();
        }

        (await InsideAsync("ld vide")).Should().HaveCount(1198);
        (await InsideAsync("randne")).Should().Equal(added);
        (await InsideAsync("ename")).Should().HaveCount(1);
        (await InsideAsync("deo 1150")).Should().BeEmpty();
    }

    [Fact]
    public async Task RebuildDuringTheBackgroundBuild_ShouldWaitForIt()
    {
        await MakeOldDatabaseAsync(3000);
        await using (var context = Open())
            await new LibraryIndexSetup(context) { InlineSearchIndexLimit = 10 }.RunAsync();
        await using var building = Open();
        await using var rebuilding = Open();

        var build = Task.Run(() => new LibraryIndexSetup(building).BuildSearchIndexAsync());
        while (!build.IsCompleted && !(await NamesAsync("table")).Contains(LibraryIndexSetup.TrigramTable))
            await Task.Delay(5);
        build.IsCompleted.Should().BeFalse();
        var rebuild = Task.Run(() => new LibraryIndexSetup(rebuilding).RebuildSearchIndexAsync());

        (await build).Videos.Should().Be(3000);
        (await rebuild).Videos.Should().Be(3000);
        (await InsideAsync("ld vide")).Should().HaveCount(3000);
    }

    [Fact]
    public async Task BackgroundBuild_ShouldStopWhenAsked_AndGoOnLater()
    {
        await MakeOldDatabaseAsync(3000);
        await using (var context = Open())
            await new LibraryIndexSetup(context) { InlineSearchIndexLimit = 10 }.RunAsync();
        var jobs = new BackgroundJobService();
        var factory = new TestDbContextFactory(new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite($"Data Source={_path}").Options);
        var build = new SearchIndexBuild(factory, jobs) { Delay = TimeSpan.Zero };
        (await build.StopAsync()).Should().BeFalse("nothing runs");

        build.Start();
        while (!(await NamesAsync("table")).Contains(LibraryIndexSetup.TrigramTable))
            await Task.Delay(5);
        (await build.StopAsync()).Should().BeTrue();

        build.Running.IsCompleted.Should().BeTrue();
        jobs.StatusBarViewModel.ActiveJobs.Concat(jobs.StatusBarViewModel.CompletedJobs).Single().Status.Should().Be(MakeItOffline.Avalonia.Models.BackgroundJobStatus.Cancelled);
        await using (var context = Open())
            (await LibraryIndexSetup.IsSearchIndexReadyAsync(context)).Should().BeFalse();

        build.Start();
        await build.Running;
        await using (var context = Open())
            (await LibraryIndexSetup.IsSearchIndexReadyAsync(context)).Should().BeTrue();
        (await InsideAsync("ld vide")).Should().HaveCount(3000);
    }

    [Fact]
    public async Task BuildingTwice_ShouldDoNothingTheSecondTime()
    {
        await new DatabaseService(_path).InitializeAsync();
        await using var context = Open();

        var result = await new LibraryIndexSetup(context).BuildSearchIndexAsync();

        result.Built.Should().BeFalse();
    }

    [Fact]
    public async Task Rebuild_ShouldRepairAnIndexThatIsOutOfStep()
    {
        await new DatabaseService(_path).InitializeAsync();
        var id = await AddVideoAsync("Original title");

        // A change made while the triggers were missing, as a raw import could
        await using (var connection = new SqliteConnection($"Data Source={_path}"))
        {
            await connection.OpenAsync();
            foreach (var sql in new[] { "DROP TRIGGER videos_fts_au", "UPDATE Videos SET Title = 'Changed title'" })
            {
                await using var command = connection.CreateCommand();
                command.CommandText = sql;
                await command.ExecuteNonQueryAsync();
            }
        }

        await using (var context = Open())
        {
            var result = await new LibraryIndexSetup(context).RebuildSearchIndexAsync();
            result.Videos.Should().Be(1);
        }

        (await MatchAsync("changed")).Should().Equal(id);
        (await MatchAsync("original")).Should().BeEmpty();
        (await MatchAsync("\"hanged\"", LibraryIndexSetup.TrigramTable)).Should().Equal(id);
        (await NamesAsync("trigger")).Should().Contain("videos_fts_au");
    }

    [Fact]
    public async Task AnIndexMadeDifferently_ShouldBeReplaced()
    {
        await new DatabaseService(_path).InitializeAsync();
        await using (var connection = new SqliteConnection($"Data Source={_path}"))
        {
            await connection.OpenAsync();
            foreach (var sql in new[]
                     {
                         "DROP TRIGGER videos_fts_ai", "DROP TRIGGER videos_fts_ad", "DROP TRIGGER videos_fts_au", "DROP TABLE videos_fts",
                         "CREATE VIRTUAL TABLE videos_fts USING fts5(video_id UNINDEXED, title, description, uploader, tags)"
                     })
            {
                await using var command = connection.CreateCommand();
                command.CommandText = sql;
                await command.ExecuteNonQueryAsync();
            }
        }

        var id = await AddVideoAsync("Added before the repair");
        await new DatabaseService(_path).InitializeAsync();

        (await MatchAsync("repair")).Should().Equal(id);
        (await NamesAsync("trigger")).Should().Contain(["videos_fts_ai", "videos_fts_ad", "videos_fts_au"]);
    }

    [Theory]
    [InlineData("00:05:30", 330)]
    [InlineData("01:02:03.5000000", 3723)]
    [InlineData("1.02:00:01", 93601)]
    [InlineData("25:00:00", 90000)]
    [InlineData(null, null)]
    public async Task DurationSeconds_ShouldBeFilledInForOldVideos(string? stored, int? expected)
    {
        await new DatabaseService(_path).InitializeAsync();
        var id = await AddVideoAsync("Timed");
        await using (var connection = new SqliteConnection($"Data Source={_path}"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE Videos SET Duration = $duration, DurationSeconds = NULL";
            command.Parameters.AddWithValue("$duration", (object?)stored ?? DBNull.Value);
            await command.ExecuteNonQueryAsync();
        }

        await new DatabaseService(_path).InitializeAsync();

        await using var context = Open();
        (await context.Videos.SingleAsync(v => v.Id == id)).DurationSeconds.Should().Be(expected);
    }

    [Fact]
    public async Task AdvancedFilterIndexes_ShouldExist()
    {
        await new DatabaseService(_path).InitializeAsync();

        (await NamesAsync("index")).Should().Contain(["IX_Videos_DurationSeconds", "IX_Videos_FileSizeBytes", "IX_Videos_UploadDate"]);
    }
}
