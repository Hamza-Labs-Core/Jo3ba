using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using LibraryFilter = MakeItOffline.Avalonia.Models.LibraryFilter;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Data;

/// <summary>
/// The Library search box (with the full-text index, and with LIKE before the index is built) and the advanced filters.
/// </summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class VideoRepositorySearchTests : IAsyncLifetime
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"search-{Guid.NewGuid():N}.db");
    private TestDbContextFactory _factory = null!;
    private VideoRepository _repository = null!;
    private int _channelId;

    public async Task InitializeAsync()
    {
        await new DatabaseService(_path).InitializeAsync();
        _factory = new TestDbContextFactory(new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite($"Data Source={_path}").Options);
        _repository = new VideoRepository(_factory);
        await SeedAsync();
    }

    public Task DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
            File.Delete(file);
        return Task.CompletedTask;
    }

    private async Task SeedAsync()
    {
        await using var context = _factory.CreateDbContext();
        var channel = new Channel { Url = "https://example.com/c", Name = "Channel", CreatedAt = DateTime.UtcNow };
        var lecture = new Tag { Name = "Lecture" };
        context.AddRange(channel, lecture);
        await context.SaveChangesAsync();
        _channelId = channel.Id;

        void Add(string title, string? description, string? uploader, DownloadStatus status = DownloadStatus.Complete,
            bool inChannel = false, TimeSpan? duration = null, long? size = null, DateTime? downloaded = null,
            DateTime? uploaded = null, string? quality = null, string? format = null, bool tagged = false)
        {
            var video = new Video
            {
                Url = $"https://example.com/{Guid.NewGuid():N}",
                Title = title,
                Description = description,
                Uploader = uploader,
                Status = status,
                ChannelId = inChannel ? channel.Id : null,
                Duration = duration,
                FileSizeBytes = size,
                DownloadedAt = downloaded,
                UploadDate = uploaded,
                Quality = quality,
                Format = format,
                CreatedAt = DateTime.UtcNow
            };
            if (tagged)
                video.Tags.Add(lecture);
            context.Videos.Add(video);
        }

        Add("Seeded cooking show", "Bread and butter", "Chef", inChannel: true, duration: TimeSpan.FromMinutes(5),
            size: 5_000_000, downloaded: new DateTime(2026, 1, 10), uploaded: new DateTime(2025, 6, 1), quality: "1080p", format: "mp4");
        Add("Garden tour", "A seeded lawn and some cooking at the end", "Green thumb", status: DownloadStatus.Failed,
            inChannel: true, duration: TimeSpan.FromHours(2), size: 900_000_000, downloaded: new DateTime(2026, 2, 20),
            uploaded: new DateTime(2025, 12, 24), quality: "720p", format: "webm");
        Add("Physics lecture one", "Motion and force", "University", duration: TimeSpan.FromHours(26), tagged: true, quality: "4K",
            format: "mkv");
        Add("Live concert", "Music played live", "Band", duration: TimeSpan.FromMinutes(90));
        Add("Concert rehearsal", "Music practice", "Seeded uploader", duration: TimeSpan.FromSeconds(59));
        Add("東京の夜景", "夜の東京タワー", "旅行者");
        await context.SaveChangesAsync();
    }

    private async Task DropIndexAsync()
    {
        await using var connection = new SqliteConnection($"Data Source={_path}");
        await connection.OpenAsync();
        foreach (var sql in new[]
                 {
                     "DROP TRIGGER videos_fts_ai", "DROP TRIGGER videos_fts_ad", "DROP TRIGGER videos_fts_au", "DROP TABLE videos_fts"
                 })
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }
    }

    private async Task<string[]> FindAsync(LibraryFilter filter, VideoSortBy sort = VideoSortBy.Title, bool descending = false)
    {
        var page = await _repository.GetPageAsync(filter, sort, descending, 0, 100);
        (await _repository.CountAsync(filter)).Should().Be(page.Count, "the count matches the rows");
        return page.Select(v => v.Title).ToArray();
    }

    private Task<string[]> SearchAsync(string text) => FindAsync(new LibraryFilter { SearchText = text });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Search_FindsAVideoByItsOtherTitle(bool withIndex)
    {
        if (!withIndex)
            await DropIndexAsync();
        await using var context = _factory.CreateDbContext();
        context.Videos.Add(new Video { Title = "صفة الصلاة", OtherTitle = "Clear demonstration of the prayer", Url = "https://www.youtube.com/watch?v=sU4JIFbPhDI" });
        await context.SaveChangesAsync();

        (await SearchAsync("Clear and demonstration")).Should().BeEmpty("every word must be found");
        (await SearchAsync("clear demonstration")).Should().Equal("صفة الصلاة");
        (await SearchAsync("title:monstra")).Should().Equal("صفة الصلاة");
        (await SearchAsync("الصلاة prayer")).Should().Equal("صفة الصلاة");
        (await SearchAsync("الصلاة -prayer")).Should().BeEmpty();
        (await SearchAsync("description:prayer")).Should().BeEmpty();
        (await FindAsync(new LibraryFilter { SearchText = "demonstration" }, VideoSortBy.Relevance)).Should().Equal("صفة الصلاة");
    }

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=sU4JIFbPhDI")]
    [InlineData(" https://youtu.be/sU4JIFbPhDI?si=abc ")]
    [InlineData("youtube.com/watch?v=sU4JIFbPhDI&t=10s")]
    [InlineData("sU4JIFbPhDI")]
    public async Task Search_FindsAVideoByItsLinkOrId(string text)
    {
        await using var context = _factory.CreateDbContext();
        context.Videos.AddRange(
            new Video { Title = "Prayer", Url = "https://www.youtube.com/watch?v=sU4JIFbPhDI" },
            new Video { Title = "Other casing", Url = "https://www.youtube.com/watch?v=su4jifbphdi" });
        await context.SaveChangesAsync();

        (await SearchAsync(text)).Should().Equal("Prayer");
        (await FindAsync(new LibraryFilter { SearchText = text, ChannelId = _channelId })).Should().BeEmpty("the chosen channel still counts");
    }

    [Fact]
    public async Task Search_ReadsElevenLettersAsAWordUnlessTheLibraryHasThatVideo()
    {
        await using var context = _factory.CreateDbContext();
        context.Videos.AddRange(new Video { Title = "Information desk", Url = "https://example.com/desk" },
            new Video { Title = "Short link", Url = "https://youtu.be/abcdefghijk" });
        await context.SaveChangesAsync();

        (await SearchAsync("information")).Should().Equal("Information desk");
        (await SearchAsync("https://example.com/desk")).Should().Equal("Information desk");
        (await SearchAsync("https://www.youtube.com/watch?v=abcdefghijk")).Should().Equal("Short link");
        (await SearchAsync("https://www.youtube.com/watch?v=notinlibrar")).Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ScopedSearch_ExcludesOldCrossChannelFileMatchesBeforeCountingAndPaging(bool withIndex)
    {
        if (!withIndex)
            await DropIndexAsync();

        await using var context = _factory.CreateDbContext();
        var playlist = new Playlist { Name = "Lessons", Url = "playlist" };
        var foreign = new Channel { Name = "Other teacher", Url = "other teacher", DownloadFolder = Path.Combine("Old root", "Other teacher") };
        var inside = new Video { Title = "Lesson 41", Url = "inside", ChannelId = _channelId, FilePath = Path.Combine("Backup", "Channel", "Lesson 41.mp4") };
        var other = new Video
        {
            Title = "Lesson 41 - A shared phrase",
            Url = "other",
            ChannelId = _channelId,
            FilePath = Path.Combine("Backup", "Other teacher", "A shared phrase.webm")
        };
        var outside = new Video { Title = "Outside lesson 41", Url = "outside", Channel = foreign };
        var verified = new Video
        {
            Title = "Recording",
            Description = "Lesson 41",
            ChannelId = _channelId,
            Url = "https://youtu.be/abcdefghijk",
            FilePath = Path.Combine("Backup", "Other teacher", "Recording [abcdefghijk].mp4")
        };
        context.AddRange(inside, other, outside, verified,
            new PlaylistVideo { Video = inside, Playlist = playlist, Position = 1 },
            new PlaylistVideo { Video = other, Playlist = playlist, Position = 2 },
            new PlaylistVideo { Video = verified, Playlist = playlist, Position = 3 });
        await context.SaveChangesAsync();

        foreach (var source in new[] { new LibraryFilter { ChannelId = _channelId }, new LibraryFilter { PlaylistId = playlist.Id } })
        {
            var search = source with { SearchText = "41" };
            (await FindAsync(search, VideoSortBy.Relevance)).Should().Equal(inside.Title, verified.Title);
            (await _repository.GetPageAsync(search, VideoSortBy.Relevance, false, 1, 1)).Single().Id.Should().Be(verified.Id);
        }
        (await SearchAsync("41")).Should().HaveCount(4);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Word_ShouldMatchAsAPrefixAnywhere(bool withIndex)
    {
        if (!withIndex)
            await DropIndexAsync();

        (await SearchAsync("seed")).Should().Equal("Concert rehearsal", "Garden tour", "Seeded cooking show");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AllWords_ShouldBeNeeded(bool withIndex)
    {
        if (!withIndex)
            await DropIndexAsync();

        (await SearchAsync("seeded cooking")).Should().Equal("Garden tour", "Seeded cooking show");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Phrase_ShouldKeepWordsTogether(bool withIndex)
    {
        if (!withIndex)
            await DropIndexAsync();

        (await SearchAsync("\"seeded cooking\"")).Should().Equal("Seeded cooking show");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Exclusion_ShouldLeaveVideosOut(bool withIndex)
    {
        if (!withIndex)
            await DropIndexAsync();

        (await SearchAsync("concert -live")).Should().Equal("Concert rehearsal");
        (await SearchAsync("-music")).Should().HaveCount(4);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Field_ShouldSearchOnlyThere(bool withIndex)
    {
        if (!withIndex)
            await DropIndexAsync();

        (await SearchAsync("title:seeded")).Should().Equal("Seeded cooking show");
        (await SearchAsync("uploader:seeded")).Should().Equal("Concert rehearsal");
        (await SearchAsync("description:seeded")).Should().Equal("Garden tour");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Or_ShouldNeedEither(bool withIndex)
    {
        if (!withIndex)
            await DropIndexAsync();

        (await SearchAsync("physics OR garden")).Should().Equal("Garden tour", "Physics lecture one");
    }

    [Fact]
    public async Task Tag_ShouldFilterThroughTheTags()
    {
        (await SearchAsync("tag:lecture")).Should().Equal("Physics lecture one");
        (await SearchAsync("tag:LECTURE motion")).Should().Equal("Physics lecture one");
        (await SearchAsync("concert -tag:lecture")).Should().Equal("Concert rehearsal", "Live concert");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Word_ShouldBeFoundInsideOtherWords_LikeInTartube(bool withIndex)
    {
        await using (var context = _factory.CreateDbContext())
        {
            context.Videos.AddRange(
                new Video { Url = "y", Title = "My YouTube tips", Description = "Learnt from a videographer", CreatedAt = DateTime.UtcNow },
                new Video { Url = "t", Title = "Tube amplifiers", Uploader = "Minitube", CreatedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();
        }

        if (!withIndex)
            await DropIndexAsync();

        (await SearchAsync("tube")).Should().Equal("My YouTube tips", "Tube amplifiers");
        (await SearchAsync("title:utub")).Should().Equal("My YouTube tips");
        (await SearchAsync("uploader:tube")).Should().Equal("Tube amplifiers");
        (await SearchAsync("graph tube")).Should().Equal("My YouTube tips");
        (await SearchAsync("tube -youtube")).Should().Equal("Tube amplifiers");
        (await SearchAsync("ube")).Should().Equal(["My YouTube tips", "Tube amplifiers"], "three letters");
        (await SearchAsync("title:ub")).Should().Equal(["My YouTube tips", "Tube amplifiers"], "two letters inside a word");
        (await SearchAsync("title:y")).Should().Equal(["My YouTube tips", "Physics lecture one"], "one letter");
    }

    [Fact]
    public async Task QuotedWord_ShouldOnlyBeFoundAsAWholeWord()
    {
        await AddAsync("YouTube tips");
        await AddAsync("Tube amplifiers");

        (await SearchAsync("\"tube\"")).Should().Equal("Tube amplifiers");
    }

    [Fact]
    public async Task Relevance_ShouldPutWordStartsBeforeTextInsideWords()
    {
        await AddAsync("All about YouTube");
        await AddAsync("Tube amplifiers");
        await AddAsync("Travelling", description: "We took the tube");

        (await FindAsync(new LibraryFilter { SearchText = "tube" }, VideoSortBy.Relevance))
            .Should().Equal("Tube amplifiers", "Travelling", "All about YouTube");
    }

    [Theory]
    [InlineData("ete", "Un été à Paris")]        // accents do not matter,
    [InlineData("ÉTÉ", "Un été à Paris")]        // nor does case
    [InlineData("rasserie", "La brasserie")]
    [InlineData("iet", "Việt Nam")]              // two marks on one letter
    [InlineData("naive", "Nai\u0308ve art")]     // an accent that is a character of its own
    [InlineData("كتبة", "المكتبة العربية")]     // inside a word with its article
    [InlineData("بي", "المكتبة العربية")]        // two letters inside a word
    [InlineData("té", "Un été à Paris")]
    [InlineData("TE", "Un été à Paris")]
    [InlineData("ри", "Привет")]
    [InlineData("ис", "Париж и Борис")]          // the last two letters of the title
    [InlineData("4k", "Mountains in 4K")]
    [InlineData("в", "Привет")]
    [InlineData("東京", "観光東京")]               // the last two letters of the title
    [InlineData("京", "観光東京")]
    [InlineData("光東京", "観光東京")]
    [InlineData("\"光東\"", "観光東京")]
    [InlineData("50%", "Sale 50% off")]
    [InlineData("c++", "Learn C++ now")]
    [InlineData("rock'n", "Rock'n'roll")]
    public async Task OtherScriptsAccentsAndSigns_ShouldBeFoundAnywhere(string text, string title)
    {
        await AddAsync(title);

        (await SearchAsync("title:" + text)).Should().Contain(title);
    }

    private async Task AddAsync(string title, string? description = null)
    {
        await using var context = _factory.CreateDbContext();
        context.Videos.Add(new Video { Url = $"https://example.com/{Guid.NewGuid():N}", Title = title, Description = description, CreatedAt = DateTime.UtcNow });
        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task ChineseAndJapanese_ShouldBeFoundInsideASentence()
    {
        (await SearchAsync("東京")).Should().Equal("東京の夜景");
        (await SearchAsync("タワー")).Should().Equal("東京の夜景");
    }

    [Fact]
    public async Task Search_ShouldCombineWithChannelAndStatus()
    {
        (await FindAsync(new LibraryFilter { SearchText = "seeded", ChannelId = _channelId })).Should()
            .Equal("Garden tour", "Seeded cooking show");
        (await FindAsync(new LibraryFilter { SearchText = "seeded", ChannelId = _channelId, Status = DownloadStatus.Failed }))
            .Should().Equal("Garden tour");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Relevance_ShouldPutTitleMatchesFirst(bool withIndex)
    {
        if (!withIndex)
            await DropIndexAsync();

        var found = await FindAsync(new LibraryFilter { SearchText = "seeded" }, VideoSortBy.Relevance, descending: true);

        found[0].Should().Be("Seeded cooking show");
        found[1].Should().Be("Concert rehearsal", "an uploader counts more than a description");
        found.Should().HaveCount(3);
    }

    [Fact]
    public async Task Relevance_WithoutAWordToRank_ShouldStillList()
    {
        (await FindAsync(new LibraryFilter { SearchText = "-music" }, VideoSortBy.Relevance)).Should().HaveCount(4);
        (await FindAsync(new LibraryFilter(), VideoSortBy.Relevance)).Should().HaveCount(6);
    }

    [Fact]
    public async Task VideosChangedAfterTheIndexWasBuilt_ShouldBeFound()
    {
        await using (var context = _factory.CreateDbContext())
        {
            var video = await context.Videos.SingleAsync(v => v.Title == "Live concert");
            video.Title = "Open air festival";
            await context.SaveChangesAsync();
        }

        (await SearchAsync("festival")).Should().Equal("Open air festival");
        (await SearchAsync("concert")).Should().Equal("Concert rehearsal");
    }

    [Theory]
    [InlineData("\"")]
    [InlineData("NEAR(")]
    [InlineData("* - :")]
    [InlineData("title:\"")]
    public async Task HostileText_ShouldNotFail(string text)
    {
        await FindAsync(new LibraryFilter { SearchText = text });
    }

    [Fact]
    public async Task OldSearchMethods_ShouldUseTheSameSearch()
    {
        (await _repository.SearchPagedAsync("seed", 0, 10, VideoSortBy.Title, false)).Select(v => v.Title).Should()
            .Equal("Concert rehearsal", "Garden tour", "Seeded cooking show");
        (await _repository.GetSearchCountAsync("seed", DownloadStatus.Failed)).Should().Be(1);
    }

    [Fact]
    public async Task Uploader_ShouldMatchPartOfTheName()
    {
        (await FindAsync(new LibraryFilter { Uploader = "thumb" })).Should().Equal("Garden tour");
    }

    [Fact]
    public async Task Duration_ShouldCompareInSecondsPastADay()
    {
        (await FindAsync(new LibraryFilter { MinDurationSeconds = 60 * 60 })).Should()
            .Equal("Garden tour", "Live concert", "Physics lecture one");
        (await FindAsync(new LibraryFilter { MinDurationSeconds = 25 * 3600 })).Should().Equal("Physics lecture one");
        (await FindAsync(new LibraryFilter { MaxDurationSeconds = 5 * 60 })).Should().Equal("Concert rehearsal", "Seeded cooking show");
        (await FindAsync(new LibraryFilter { MinDurationSeconds = 60, MaxDurationSeconds = 3 * 3600 })).Should()
            .Equal("Garden tour", "Live concert", "Seeded cooking show");
    }

    [Fact]
    public async Task FileSize_ShouldBeARange()
    {
        (await FindAsync(new LibraryFilter { MinFileSizeBytes = 10_000_000 })).Should().Equal("Garden tour");
        (await FindAsync(new LibraryFilter { MaxFileSizeBytes = 10_000_000 })).Should().Equal("Seeded cooking show");
    }

    [Fact]
    public async Task Dates_ShouldIncludeTheDaysChosen()
    {
        (await FindAsync(new LibraryFilter { DownloadedAfter = new DateTime(2026, 2, 20) })).Should().Equal("Garden tour");
        (await FindAsync(new LibraryFilter { DownloadedBefore = new DateTime(2026, 1, 10) })).Should().Equal("Seeded cooking show");
        (await FindAsync(new LibraryFilter { UploadedAfter = new DateTime(2025, 7, 1), UploadedBefore = new DateTime(2025, 12, 24) }))
            .Should().Equal("Garden tour");
    }

    [Fact]
    public async Task QualityAndFormat_ShouldMatchPartOfTheValue()
    {
        (await FindAsync(new LibraryFilter { Quality = "1080" })).Should().Equal("Seeded cooking show");
        (await FindAsync(new LibraryFilter { Format = "WEBM" })).Should().Equal("Garden tour");
    }

    [Fact]
    public async Task AdvancedFilters_ShouldCombineWithSearchAndChannel()
    {
        (await FindAsync(new LibraryFilter
        {
            SearchText = "seeded",
            ChannelId = _channelId,
            MinDurationSeconds = 600,
            Format = "webm"
        })).Should().Equal("Garden tour");
    }

    [Fact]
    public void AdvancedFilters_ShouldMakeTheFilterNotEmpty()
    {
        new LibraryFilter().IsEmpty.Should().BeTrue();
        new LibraryFilter { Quality = "720p" }.IsEmpty.Should().BeFalse();
        new LibraryFilter { MinDurationSeconds = 1 }.IsEmpty.Should().BeFalse();
        new LibraryFilter { UploadedBefore = DateTime.Today }.IsEmpty.Should().BeFalse();
    }

    [Fact]
    public async Task SystemViewTagCollectionFolderSearchAndFilters_ShouldAllCombine()
    {
        await using (var context = _factory.CreateDbContext())
        {
            // The channel sits in a library folder, so its videos are in the folder too
            var folder = new Folder { Name = "Kitchen" };
            context.Folders.Add(folder);
            await context.SaveChangesAsync();
            var channel = await context.Channels.SingleAsync(c => c.Id == _channelId);
            channel.LibraryFolderId = folder.Id;

            var tag = await context.Tags.SingleAsync();
            var collection = new Collection { Name = "Favourite shows", CreatedAt = DateTime.UtcNow };
            foreach (var video in await context.Videos.Include(v => v.Tags).Where(v => v.ChannelId == _channelId).ToListAsync())
            {
                video.IsNew = true;
                video.NewSince = DateTime.UtcNow;
                video.Tags.Add(tag);
                collection.Videos.Add(video);
            }

            context.Collections.Add(collection);
            await context.SaveChangesAsync();
        }

        await using var read = _factory.CreateDbContext();
        var filter = new LibraryFilter
        {
            NewOnly = true,
            TagId = (await read.Tags.SingleAsync()).Id,
            CollectionId = (await read.Collections.SingleAsync()).Id,
            LibraryFolderId = (await read.Folders.SingleAsync()).Id,
            SearchText = "seeded",
            MinDurationSeconds = 600
        };

        (await FindAsync(filter)).Should().Equal("Garden tour");
        (await FindAsync(filter with { NewOnly = false, BookmarksOnly = true })).Should().BeEmpty("no video is bookmarked");
        (await FindAsync(filter with { MinDurationSeconds = null })).Should().Equal("Garden tour", "Seeded cooking show");
    }
}
