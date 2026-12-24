using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;
using LibraryFilter = MakeItOffline.Avalonia.Models.LibraryFilter;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Data;

/// <summary>
/// The Library search uses the full-text index instead of reading every video. Checked by the query plan, not by
/// timing, so that it can run in CI.
/// </summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class SearchQueryPlanTests : IClassFixture<SearchQueryPlanTests.Library>, IClassFixture<SearchQueryPlanTests.UsedLibrary>
{
    private readonly UsedLibrary _usedLibrary;
    private readonly CommandCapture _capture = new();
    private string _path = null!;
    private VideoRepository _repository = null!;
    private DbContextOptions<MakeItOfflineDbContext> _options = null!;

    public SearchQueryPlanTests(Library library, UsedLibrary usedLibrary)
    {
        _usedLibrary = usedLibrary;
        Open(library);
    }

    private void Open(Library library)
    {
        _path = library.Path;
        _options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite($"Data Source={_path}")
            .AddInterceptors(_capture)
            .Options;
        _repository = new VideoRepository(new TestDbContextFactory(_options));
    }

    /// <summary>One library of 20,000 videos for all the tests.</summary>
    public class Library : IAsyncLifetime
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"plan-{Guid.NewGuid():N}.db");

        public virtual async Task InitializeAsync()
        {
            await new DatabaseService(Path).InitializeAsync();
            await LargeLibrary.FillAsync(Path, 20_000);
        }

        public Task DisposeAsync()
        {
            SqliteConnection.ClearAllPools();
            foreach (var file in new[] { Path, Path + "-wal", Path + "-shm" })
                File.Delete(file);
            return Task.CompletedTask;
        }
    }

    /// <summary>The same library after the next start of the app: SQLite then knows the sizes of the tables, which changes its plans.</summary>
    public sealed class UsedLibrary : Library
    {
        public override async Task InitializeAsync()
        {
            await base.InitializeAsync();
            await new DatabaseService(Path).InitializeAsync();
        }
    }

    /// <param name="with">Of the last query with this text, instead of the very last one.</param>
    private async Task<string> PlanOfLastQueryAsync(string? with = null)
    {
        var (sql, parameters) = (with == null ? _capture.Last : _capture.All.LastOrDefault(q => q.Sql.Contains(with, StringComparison.Ordinal))) ?? throw new InvalidOperationException("No query was run");
        await using var connection = new SqliteConnection($"Data Source={_path}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);

        await using var reader = await command.ExecuteReaderAsync();
        var lines = new List<string>();
        while (await reader.ReadAsync())
            lines.Add(reader.GetString(3));
        return string.Join("\n", lines);
    }

    [Fact]
    public async Task Search_ShouldUseTheIndex()
    {
        var page = await _repository.GetPageAsync(new LibraryFilter { SearchText = "guide python" }, VideoSortBy.DateDownloaded, true, 0, 25);
        page.Should().NotBeEmpty();

        var plan = await PlanOfLastQueryAsync();

        plan.Should().Contain("VIRTUAL TABLE INDEX");
        plan.Should().NotMatchRegex(@"SCAN (v|Videos)\b", $"the videos are looked up by id, not read one by one:\n{plan}");
    }

    [Fact]
    public async Task SearchCount_ShouldUseTheIndex()
    {
        (await _repository.CountAsync(new LibraryFilter { SearchText = "guide" })).Should().BeGreaterThan(0);

        var plan = await PlanOfLastQueryAsync();

        plan.Should().Contain("VIRTUAL TABLE INDEX");
        plan.Should().NotMatchRegex(@"SCAN (v|Videos)\b", plan);
    }

    [Fact]
    public async Task RelevanceOrder_ShouldUseTheIndex()
    {
        var page = await _repository.GetPageAsync(new LibraryFilter { SearchText = "tutorial" }, VideoSortBy.Relevance, true, 0, 25);
        page.Should().HaveCount(25);

        // The last query loads the page; the one before it ranks the ids
        var plan = await PlanOfLastQueryAsync();
        plan.Should().NotMatchRegex(@"SCAN (v|Videos)\b", plan);
    }

    /// <summary>
    /// A search box sorts by relevance. One letter is read in the text itself, beside the ids from the index; the ranks must
    /// not be read again for every video then (over a minute at 50,000 videos).
    /// </summary>
    [Theory]
    [InlineData("a")]
    [InlineData("py")]
    [InlineData("a guide")]
    [InlineData("a OR guide")]
    [InlineData("guide -z")]
    public async Task RelevanceOrder_OfShortWords_ShouldReadTheRanksOnce(string text)
    {
        Open(_usedLibrary);
        var page = await _repository.GetPageAsync(new LibraryFilter { SearchText = text }, VideoSortBy.Relevance, true, 0, 25);
        page.Should().HaveCount(25);

        var plan = await PlanOfLastQueryAsync("bm25");
        plan.Should().NotMatchRegex(@"SCAN \w+ LEFT-JOIN", $"the ranks are looked up by id:\n{plan}");
    }

    /// <summary>
    /// Sort by upload or download date reads the videos in order from an index, in both directions and in a channel's view, so a
    /// page of a large library stays fast: no sort of every video in a temporary B-tree.
    /// </summary>
    [Theory]
    [InlineData(VideoSortBy.UploadDate, true, false)]
    [InlineData(VideoSortBy.UploadDate, false, false)]
    [InlineData(VideoSortBy.UploadDate, true, true)]
    [InlineData(VideoSortBy.UploadDate, false, true)]
    [InlineData(VideoSortBy.DateDownloaded, true, false)]
    [InlineData(VideoSortBy.DateDownloaded, false, false)]
    [InlineData(VideoSortBy.DateDownloaded, true, true)]
    [InlineData(VideoSortBy.DateDownloaded, false, true)]
    public async Task DateOrder_ShouldUseAnIndex(VideoSortBy sort, bool descending, bool inChannel)
    {
        // The library's page query, as the repository orders it
        await using (var context = new MakeItOfflineDbContext(_options))
        {
            var videos = inChannel ? context.Videos.Where(v => v.ChannelId == 1) : context.Videos;
            await VideoRepository.ApplySorting(videos, sort, descending).Take(25).Select(v => v.Id).ToListAsync();
        }

        var plan = await PlanOfLastQueryAsync();

        plan.Should().MatchRegex(@"USING (COVERING )?INDEX IX_Videos_(ChannelId_)?" + (sort == VideoSortBy.UploadDate ? "DateOrder" : "DownloadedOrder"), plan);
        plan.Should().NotContain("TEMP B-TREE", $"the order comes from an index:\n{plan}");
    }

    /// <summary>
    /// Sort by database order reads the videos in the table's own order (its primary key), in both directions.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DatabaseOrder_ShouldNeedNoSort(bool descending)
    {
        await using var context = new MakeItOfflineDbContext(_options);
        await VideoRepository.ApplySorting(context.Videos, VideoSortBy.DatabaseOrder, descending).Take(25).Select(v => v.Id).ToListAsync();

        var plan = await PlanOfLastQueryAsync();

        plan.Should().NotContain("TEMP B-TREE", $"the table is read in its own order:\n{plan}");
        plan.Should().NotContain("IX_Videos_", $"no other sort's index is read:\n{plan}");
    }

    /// <summary>Keeps the text and parameters of the last command that read data.</summary>
    private sealed class CommandCapture : DbCommandInterceptor
    {
        public List<(string Sql, List<(string Name, object? Value)> Parameters)> All { get; } = [];

        public (string Sql, List<(string Name, object? Value)> Parameters)? Last => All.Count == 0 ? null : All[^1];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (!command.CommandText.Contains("sqlite_master", StringComparison.Ordinal))
            {
                All.Add((command.CommandText,
                    command.Parameters.Cast<DbParameter>().Select(p => (p.ParameterName, (object?)p.Value)).ToList()));
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}

/// <summary>A generated library of many videos, written with raw SQL in one transaction.</summary>
internal static class LargeLibrary
{
    private static readonly string[] Topics =
    [
        "Python", "C#", "JavaScript", "Rust", "Cooking", "Gardening", "Physics", "History", "Music", "Travel", "Chess", "Math"
    ];

    private static readonly string[] Kinds = ["Tutorial", "Guide", "Lecture", "Review", "Walkthrough", "Interview", "Live stream"];

    public static async Task FillAsync(string path, int count)
    {
        await using var connection = new SqliteConnection($"Data Source={path}");
        await connection.OpenAsync();
        await using (var cache = connection.CreateCommand())
        {
            // One large transaction must not spill into the write-ahead log, which gets slower the larger it is
            cache.CommandText = "PRAGMA cache_size = -262144";
            await cache.ExecuteNonQueryAsync();
        }

        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync();
        await using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText =
            "INSERT INTO Videos (Url, Title, Description, Uploader, Status, CreatedAt, DownloadedAt, DurationSeconds, Duration, IsFavorite, IsArchived) " +
            "VALUES ($url, $title, $description, $uploader, 2, $created, $downloaded, $seconds, $duration, 0, 0)";
        var url = insert.Parameters.Add("$url", SqliteType.Text);
        var title = insert.Parameters.Add("$title", SqliteType.Text);
        var description = insert.Parameters.Add("$description", SqliteType.Text);
        var uploader = insert.Parameters.Add("$uploader", SqliteType.Text);
        var created = insert.Parameters.Add("$created", SqliteType.Text);
        var downloaded = insert.Parameters.Add("$downloaded", SqliteType.Text);
        var seconds = insert.Parameters.Add("$seconds", SqliteType.Integer);
        var duration = insert.Parameters.Add("$duration", SqliteType.Text);
        var start = new DateTime(2024, 1, 1);

        for (var i = 0; i < count; i++)
        {
            var topic = Topics[i % Topics.Length];
            var kind = Kinds[i / Topics.Length % Kinds.Length];
            url.Value = $"https://example.com/watch?v={i:0000000}";
            title.Value = $"{topic} {kind} part {i}";
            description.Value = $"In this {kind.ToLowerInvariant()} we look at {topic} in depth. Episode {i} of a long series " +
                                "with notes, links and timestamps for every chapter of the video.";
            uploader.Value = $"{topic} channel {i % 50}";
            created.Value = start.AddMinutes(i).ToString("yyyy-MM-dd HH:mm:ss");
            downloaded.Value = start.AddMinutes(i * 2).ToString("yyyy-MM-dd HH:mm:ss");
            seconds.Value = 60 + i % 7200;
            duration.Value = TimeSpan.FromSeconds(60 + i % 7200).ToString("c");
            await insert.ExecuteNonQueryAsync();
        }

        await transaction.CommitAsync();
    }
}
