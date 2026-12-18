using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Search;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using LibraryFilter = MakeItOffline.Avalonia.Models.LibraryFilter;

namespace MakeItOffline.Tests.Data;

/// <summary>
/// Searching the saved comments (SE4): their text is copied from each .info.json into the database, with its own
/// full-text index, and searched as a chosen part or with <c>comments:</c>; LIKE before the index is built.
/// </summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class CommentSearchTests : IAsyncLifetime
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"comment-search-{Guid.NewGuid():N}");
    private string _path = null!;
    private TestDbContextFactory _factory = null!;
    private VideoRepository _repository = null!;
    private CommentSearchIndex _index = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _path = Path.Combine(_folder, "library.db");
        await new DatabaseService(_path).InitializeAsync();
        _factory = new TestDbContextFactory(new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite($"Data Source={_path}").Options);
        _repository = new VideoRepository(_factory);
        _index = new CommentSearchIndex(_factory);
        await SeedAsync();
    }

    public Task DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
        return Task.CompletedTask;
    }

    private static string InfoJson(params (string Author, string Text)[] comments) =>
        "{\"id\": \"x\", \"title\": \"t\", \"comments\": [" +
        string.Join(",", comments.Select((c, i) => $"{{\"id\": \"c{i}\", \"author\": \"{c.Author}\", \"text\": \"{c.Text}\", \"parent\": \"root\"}}")) +
        "]}";

    private async Task SeedAsync()
    {
        await using var context = _factory.CreateDbContext();
        void Add(string title, string? infoJson, bool nextToFile = true)
        {
            var file = Path.Combine(_folder, title + ".mp4");
            File.WriteAllText(file, "video");
            if (infoJson != null)
                File.WriteAllText(Path.Combine(_folder, title + ".info.json"), infoJson);
            context.Videos.Add(new Video
            {
                Url = $"https://example.com/{Guid.NewGuid():N}",
                Title = title,
                Description = title == "Bread" ? "a sourdough recipe" : null,
                Status = DownloadStatus.Complete,
                FilePath = file,
                CreatedAt = DateTime.UtcNow
            });
        }

        Add("Bread", InfoJson(("Baker", "Lovely crust on this loaf")));
        Add("Garden", InfoJson(("Gardener", "Which sourdough starter did you use?"), ("Ann", "Great roses")));
        Add("Lecture", "{\"id\": \"y\", \"title\": \"no comments fetched\"}");
        Add("Concert", null);
        await context.SaveChangesAsync();
    }

    private async Task<string[]> FindAsync(string text, SearchFields searchIn = SearchFields.Default)
    {
        var filter = new LibraryFilter { SearchText = text, SearchIn = searchIn };
        var page = await _repository.GetPageAsync(filter, VideoSortBy.Title, false, 0, 100);
        (await _repository.CountAsync(filter)).Should().Be(page.Count, "the count matches the rows");
        return page.Select(v => v.Title).OrderBy(t => t).ToArray();
    }

    private async Task DropIndexesAsync()
    {
        await using var connection = new SqliteConnection($"Data Source={_path}");
        await connection.OpenAsync();
        foreach (var sql in new[]
                 {
                     "DROP TRIGGER videos_fts_ai", "DROP TRIGGER videos_fts_ad", "DROP TRIGGER videos_fts_au", "DROP TABLE videos_fts",
                     "DROP TRIGGER video_comments_fts_ai", "DROP TRIGGER video_comments_fts_ad", "DROP TRIGGER video_comments_fts_au",
                     "DROP TABLE video_comments_fts"
                 })
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task IndexMissing_ShouldReadEachInfoFileOnce_AndLeaveAnEmptyRowWithoutComments()
    {
        var first = await _index.IndexMissingAsync();
        var again = await _index.IndexMissingAsync();

        first.Videos.Should().Be(4);
        first.WithComments.Should().Be(2);
        first.Comments.Should().Be(3);
        again.Videos.Should().Be(0, "every video was read once");
        await using var context = _factory.CreateDbContext();
        var rows = await context.VideoCommentTexts.Include(c => c.Video).ToListAsync();
        rows.Single(r => r.Video!.Title == "Garden").Text.Should().Be("Gardener: Which sourdough starter did you use?\nAnn: Great roses");
        rows.Single(r => r.Video!.Title == "Concert").Text.Should().BeEmpty();
        rows.Single(r => r.Video!.Title == "Concert").InfoFileWrittenAt.Should().BeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CommentsChosen_ShouldFindVideosByTheirComments(bool withIndex)
    {
        await _index.IndexMissingAsync();
        if (!withIndex)
            await DropIndexesAsync();

        (await FindAsync("sourdough")).Should().Equal("Bread");
        (await FindAsync("sourdough", SearchFields.Default | SearchFields.Comments)).Should().Equal("Bread", "Garden");
        (await FindAsync("roses", SearchFields.Comments)).Should().Equal("Garden");
        (await FindAsync("comments:crust")).Should().Equal("Bread");
        (await FindAsync("comments:baker title:bread")).Should().Equal(new[] { "Bread" }, "a comment's author is searched too");
        (await FindAsync("sourdough -comments:roses", SearchFields.Default | SearchFields.Comments)).Should().Equal("Bread");
    }

    [Fact]
    public async Task CommentsChosen_ShouldFindTheSameWithAndWithoutTheIndex()
    {
        await _index.IndexMissingAsync();
        var queries = new[] { "great", "\"lovely crust\"", "lov", "great OR lecture", "comments:great -title:bread" };
        var indexed = new string[queries.Length][];
        for (var i = 0; i < queries.Length; i++)
            indexed[i] = await FindAsync(queries[i], SearchFields.Default | SearchFields.Comments);

        await DropIndexesAsync();

        for (var i = 0; i < queries.Length; i++)
            (await FindAsync(queries[i], SearchFields.Default | SearchFields.Comments)).Should().Equal(indexed[i], queries[i]);
    }

    [Fact]
    public async Task UpdateIfChanged_ShouldKeepTheNewComments_OnlyWhenTheFileChanged()
    {
        await _index.IndexMissingAsync();
        await using var context = _factory.CreateDbContext();
        var video = await context.Videos.AsNoTracking().SingleAsync(v => v.Title == "Concert");
        var file = Path.Combine(_folder, "Concert.info.json");
        await File.WriteAllTextAsync(file, InfoJson(("Fan", "Encore please")));
        var comments = VideoComments.Read(await File.ReadAllBytesAsync(file));

        await _index.UpdateIfChangedAsync(video, file, comments);

        (await FindAsync("encore", SearchFields.Comments)).Should().Equal("Concert");
        await _index.UpdateIfChangedAsync(video, file, []);
        (await FindAsync("encore", SearchFields.Comments)).Should().Equal(new[] { "Concert" }, "the file did not change, so it is not kept again");
    }

    [Fact]
    public async Task Video_Removed_ShouldTakeItsCommentsAlong()
    {
        await _index.IndexMissingAsync();
        await using (var context = _factory.CreateDbContext())
        {
            context.Videos.Remove(await context.Videos.SingleAsync(v => v.Title == "Garden"));
            await context.SaveChangesAsync();
        }

        (await FindAsync("roses", SearchFields.Comments)).Should().BeEmpty();
        await using var read = _factory.CreateDbContext();
        (await read.VideoCommentTexts.CountAsync()).Should().Be(3);
    }

    [Fact]
    public void Text_ShouldBeOneCommentPerLine_AndStopAtTheLimit()
    {
        var comment = new VideoComment("1", null, "Ann", "line one\nline two", null, null, false, false, false);
        var anonymous = comment with { Author = "" };

        CommentSearchIndex.ToText([comment, anonymous]).Should().Be("Ann: line one line two\nline one line two");
        var many = Enumerable.Range(0, 3000).Select(i => comment with { Text = new string('x', 1000) }).ToList();
        CommentSearchIndex.ToText(many).Length.Should().BeLessThanOrEqualTo(CommentSearchIndex.MaxTextLength);
    }

    [Fact]
    public async Task IndexSetup_ShouldRebuildTheCommentsIndex()
    {
        await _index.IndexMissingAsync();
        await using var context = _factory.CreateDbContext();

        (await LibraryIndexSetup.IsCommentsSearchIndexReadyAsync(context)).Should().BeTrue();
        await new LibraryIndexSetup(context).RebuildSearchIndexAsync();

        (await FindAsync("roses", SearchFields.Comments)).Should().Equal("Garden");
    }
}
