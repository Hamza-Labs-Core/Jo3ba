using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Options;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Comments: read from the video's .info.json (where yt-dlp's --write-comments puts them), threaded with replies
/// under their comment, sorted by top or newest, searched, and fetched again with "Get comments".
/// </summary>
public sealed class VideoCommentsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "Comments", Guid.NewGuid().ToString("N"));

    public VideoCommentsTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>
    /// What yt-dlp writes: a pinned comment by the uploader with few likes, a popular old comment with two replies (the
    /// second one hearted by the creator), and a new comment without likes.
    /// </summary>
    private const string InfoJson = """
        {
          "id": "abc",
          "title": "A talk",
          "upload_date": "20230415",
          "timestamp": 1681560000,
          "comment_count": 5,
          "comments": [
            { "id": "c1", "parent": "root", "text": "Thanks for watching!", "author": "The Channel", "author_is_uploader": true,
              "is_pinned": true, "like_count": 3, "timestamp": 1681600000 },
            { "id": "c2", "parent": "root", "text": "Great explanation of SQLite indexes", "author": "Ada", "like_count": 120,
              "timestamp": 1681570000, "upload_date": "19990101" },
            { "id": "c2.r1", "parent": "c2", "text": "Agreed", "author": "Bob", "like_count": 1, "timestamp": 1681580000 },
            { "id": "c2.r2", "parent": "c2", "text": "Which index?", "author": "Cy", "like_count": 0, "timestamp": 1681590000,
              "is_favorited": true },
            { "id": "c3", "parent": "root", "text": "first", "author": "Dee", "timestamp": 1681700000 }
          ]
        }
        """;

    private static VideoComment[] Read(string json) =>
        VideoComments.Read(Encoding.UTF8.GetBytes(json))!.ToArray();

    [Fact]
    public void Read_ShouldTakeEachCommentFromTheInfoFile()
    {
        var comments = Read(InfoJson);

        comments.Select(c => c.Id).Should().Equal("c1", "c2", "c2.r1", "c2.r2", "c3");
        var pinned = comments[0];
        pinned.ParentId.Should().BeNull("a comment on the video has the parent \"root\"");
        pinned.Author.Should().Be("The Channel");
        pinned.Text.Should().Be("Thanks for watching!");
        pinned.LikeCount.Should().Be(3);
        pinned.IsPinned.Should().BeTrue();
        pinned.ByUploader.Should().BeTrue();
        pinned.PostedAt.Should().Be(DateTimeOffset.FromUnixTimeSeconds(1681600000).UtcDateTime);

        comments[2].ParentId.Should().Be("c2");
        comments[3].IsFavorited.Should().BeTrue();
        comments[4].LikeCount.Should().BeNull();
    }

    [Fact]
    public async Task Fetch_WithYoutubeDl_ShouldSayItCannot_WithoutRunningIt()
    {
        var file = Path.Combine(_folder, "talk.mp4");
        File.WriteAllText(file, "x");
        var video = new Video { Id = 1, Title = "A talk", Url = "https://example.com/1", FilePath = file };
        var videos = new Moq.Mock<MakeItOffline.Avalonia.Data.Repositories.IVideoRepository>();
        var runner = new FakeYtDlpRunner();

        var result = await new VideoCommentsService(videos.Object, new AppSettings { DownloadFolder = _folder, YtDlpPath = "youtube-dl" }, runner, null)
            .FetchAsync(video);

        result.Success.Should().BeFalse();
        result.Error.Should().StartWith("youtube-dl").And.Contain("yt-dlp");
        runner.FetchCalls.Should().BeEmpty();
        runner.DownloadCalls.Should().BeEmpty();
    }

    [Fact]
    public void Read_ShouldTellNoCommentsSavedFromNoComments()
    {
        VideoComments.Read(Encoding.UTF8.GetBytes("""{ "id": "abc", "title": "x" }""")).Should().BeNull();
        VideoComments.Read(Encoding.UTF8.GetBytes("""{ "id": "abc", "comments": [] }""")).Should().BeEmpty();
        VideoComments.Read(Encoding.UTF8.GetBytes("not json")).Should().BeNull();
    }

    [Fact]
    public void Arrange_Top_ShouldPutPinnedFirst_ThenMostLiked_WithRepliesIndentedOldestFirst()
    {
        var lines = VideoComments.Arrange(Read(InfoJson), CommentSort.Top, search: null);

        lines.Select(l => (l.Comment.Id, l.Depth)).Should().Equal(
            ("c1", 0), ("c2", 0), ("c2.r1", 1), ("c2.r2", 1), ("c3", 0));
    }

    [Fact]
    public void Arrange_Newest_ShouldPutTheLatestCommentFirst_RepliesStayUnderTheirComment()
    {
        var lines = VideoComments.Arrange(Read(InfoJson), CommentSort.Newest, search: null);

        lines.Select(l => (l.Comment.Id, l.Depth)).Should().Equal(
            ("c3", 0), ("c1", 0), ("c2", 0), ("c2.r1", 1), ("c2.r2", 1));
    }

    [Fact]
    public void Arrange_Search_ShouldShowMatchesWithTheCommentTheyAnswer()
    {
        // A reply matches: its comment stays for context, the other reply does not
        VideoComments.Arrange(Read(InfoJson), CommentSort.Top, "which INDEX").Select(l => l.Comment.Id)
            .Should().Equal("c2", "c2.r2");

        // By author
        VideoComments.Arrange(Read(InfoJson), CommentSort.Top, "dee").Select(l => l.Comment.Id).Should().Equal("c3");

        VideoComments.Arrange(Read(InfoJson), CommentSort.Top, "nothing like this").Should().BeEmpty();
    }

    [Fact]
    public void Arrange_ShouldShowAReplyWhoseCommentIsMissingAsAComment()
    {
        var lines = VideoComments.Arrange(
            [new VideoComment("r", "gone", "A", "orphan", null, null, false, false, false)], CommentSort.Top, null);

        lines.Should().ContainSingle().Which.Depth.Should().Be(0);
    }

    [Fact]
    public void AddCommentOptions_ShouldLimitTheNumberOfComments_UnlessZero()
    {
        var limited = new OptionSet();
        VideoComments.AddCommentOptions(limited, 250);
        limited.WriteInfoJson.Should().BeTrue("yt-dlp writes comments into the .info.json file");
        limited.ToString().Should().Contain("--write-comments").And.Contain("youtube:max_comments=250");

        var all = new OptionSet();
        VideoComments.AddCommentOptions(all, 0);
        all.ToString().Should().Contain("--write-comments").And.NotContain("max_comments");
    }

    [Fact]
    public void DownloadOptions_ShouldLimitTheComments_WhenCommentsAreSaved()
    {
        var settings = new AppSettings { DownloadFolder = _folder };
        settings.Download.WriteComments = true;
        settings.Download.MaxComments = 40;
        var service = new DownloadService(settings, new Moq.Mock<IVideoRepository>().Object, LoggerService.ForContext<VideoCommentsTests>());

        service.BuildOptionsFromProfile(profile: null, url: null).ToString().Should().Contain("youtube:max_comments=40");
    }

    [Fact]
    public void MaxComments_ShouldDefaultTo500_AndBeCopied()
    {
        var settings = new DownloadSettings();
        settings.MaxComments.Should().Be(500);
        settings.MaxComments = 7;
        settings.Clone().MaxComments.Should().Be(7);
    }

    [Fact]
    public void BuildFetchOptions_ShouldWriteOnlyTheInfoFileWithComments_NextToTheVideo()
    {
        var video = Path.Combine(_folder, "100% talk.mp4");

        var options = VideoComments.BuildFetchOptions(video, 500);

        options.SkipDownload.Should().BeTrue();
        options.WriteInfoJson.Should().BeTrue();
        options.WriteThumbnail.Should().BeFalse();
        options.Output.Should().Be(Path.Combine(_folder, "100%% talk.%(ext)s"));
        options.ToString().Should().Contain("--write-comments").And.Contain("youtube:max_comments=500");
    }

    [Fact]
    public void ReadUploadDate_ShouldPreferTheUploadDate_ThenTheTimestamp_AndIgnoreNestedValues()
    {
        VideoComments.ReadUploadDate(Encoding.UTF8.GetBytes(InfoJson)).Should().Be(new DateTime(2023, 4, 15));
        VideoComments.ReadUploadDate(Encoding.UTF8.GetBytes("""{ "timestamp": 1681560000 }""")).Should().Be(new DateTime(2023, 4, 15));
        VideoComments.ReadUploadDate(Encoding.UTF8.GetBytes("""{ "release_date": "20200102" }""")).Should().Be(new DateTime(2020, 1, 2));
        VideoComments.ReadUploadDate(Encoding.UTF8.GetBytes("""{ "comments": [ { "upload_date": "19990101" } ] }""")).Should().BeNull();
        VideoComments.ReadUploadDate(Encoding.UTF8.GetBytes("""{ "upload_date": "soon" }""")).Should().BeNull();
    }

    private (VideoRepository Videos, SqliteConnection Connection, TestDbContextFactory Factory) Library()
    {
        var connection = TestDatabase.InMemory();
        connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(connection.ConnectionString).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        var factory = new TestDbContextFactory(options);
        return (new VideoRepository(factory), connection, factory);
    }

    private static async Task<Video> AddAsync(VideoRepository videos, string title, string? file, string? infoJson = null) =>
        await videos.AddAsync(new Video
        {
            Url = $"https://www.youtube.com/watch?v={title}",
            Title = title,
            FilePath = file,
            InfoJsonPath = infoJson,
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        });

    [Fact]
    public async Task Fetch_ShouldWriteTheInfoFileNextToTheVideo_RecordIt_AndReadTheComments()
    {
        var (videos, connection, _) = Library();
        using var _c = connection;
        var file = Path.Combine(_folder, "A talk.mp4");
        await File.WriteAllBytesAsync(file, [1]);
        var video = await AddAsync(videos, "talk", file);
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, options) =>
            {
                File.WriteAllText(options!.Output.Replace("%(ext)s", "info.json"), InfoJson);
                return Task.FromResult(new RunResult<string>(true, [], string.Empty));
            }
        };
        var settings = new AppSettings { DownloadFolder = _folder };
        settings.Download.MaxComments = 100;
        var service = new VideoCommentsService(videos, settings, runner, null);

        var result = await service.FetchAsync(video);

        result.Success.Should().BeTrue(result.Error);
        result.Comments.Should().HaveCount(5);
        runner.DownloadCalls.Should().ContainSingle().Which.Options!.ToString().Should().Contain("youtube:max_comments=100");
        var stored = await videos.GetByIdAsync(video.Id);
        stored!.InfoJsonPath.Should().Be(Path.Combine(_folder, "A talk.info.json"));
        stored.UploadDate.Should().Be(new DateTime(2023, 4, 15), "the info file also fills a missing upload date");
        (await service.LoadAsync(stored)).Should().HaveCount(5);
    }

    [Fact]
    public async Task Fetch_ShouldReplaceAnInfoFileWithAFolderOfItsOwnThere()
    {
        var (videos, connection, _) = Library();
        using var _c = connection;
        var file = Path.Combine(_folder, "A talk.mp4");
        await File.WriteAllBytesAsync(file, [1]);
        var own = Path.Combine(_folder, "meta", "abc.info.json");
        Directory.CreateDirectory(Path.GetDirectoryName(own)!);
        await File.WriteAllTextAsync(own, "{}");
        var video = await AddAsync(videos, "talk", file, own);
        video.SeparateFiles = own;
        await videos.UpdateAsync(video);
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, _) =>
            {
                File.WriteAllText(own, InfoJson);
                return Task.FromResult(new RunResult<string>(true, [], string.Empty));
            }
        };

        var result = await new VideoCommentsService(videos, new AppSettings { DownloadFolder = _folder }, runner, null).FetchAsync(video);

        result.Comments.Should().HaveCount(5);
        runner.DownloadCalls.Single().Options!.ToString().Should().Contain("infojson:" + own.Replace(".info.json", ".%(ext)s"));
        (await videos.GetByIdAsync(video.Id))!.InfoJsonPath.Should().Be(own);
    }

    [Fact]
    public async Task Fetch_ShouldNotRunYtDlp_ForAVideoThatIsNotDownloaded()
    {
        var (videos, connection, _) = Library();
        using var _c = connection;
        var video = await AddAsync(videos, "pending", null);
        var runner = new FakeYtDlpRunner();
        var service = new VideoCommentsService(videos, new AppSettings { DownloadFolder = _folder }, runner, null);

        var result = await service.FetchAsync(video);

        result.Success.Should().BeFalse();
        result.Error.Should().NotBeNullOrEmpty();
        runner.DownloadCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Fetch_ShouldReportYtDlpsError()
    {
        var (videos, connection, _) = Library();
        using var _c = connection;
        var file = Path.Combine(_folder, "Gone.mp4");
        await File.WriteAllBytesAsync(file, [1]);
        var video = await AddAsync(videos, "gone", file);
        var service = new VideoCommentsService(videos, new AppSettings { DownloadFolder = _folder }, new FakeYtDlpRunner(), null);

        var result = await service.FetchAsync(video);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("Download failed");
    }

    [Fact]
    public async Task Load_ShouldFindTheInfoFileNextToTheVideo_WhenNoneIsRecorded()
    {
        var (videos, connection, _) = Library();
        using var _c = connection;
        var file = Path.Combine(_folder, "Side.mp4");
        await File.WriteAllTextAsync(Path.Combine(_folder, "Side.info.json"), InfoJson);
        var service = new VideoCommentsService(videos, new AppSettings { DownloadFolder = _folder }, new FakeYtDlpRunner(), null);

        (await service.LoadAsync(new Video { Url = "u", Title = "t", FilePath = file })).Should().HaveCount(5);
        (await service.LoadAsync(new Video { Url = "u", Title = "t", FilePath = Path.Combine(_folder, "None.mp4") })).Should().BeNull();
    }

    [Fact]
    public async Task UploadDateBackfill_ShouldFillMissingDatesFromInfoFiles_AndKeepStoredOnes()
    {
        var (videos, connection, factory) = Library();
        using var _c = connection;
        var info = Path.Combine(_folder, "Old.info.json");
        await File.WriteAllTextAsync(info, InfoJson);
        var sibling = Path.Combine(_folder, "Sibling.mp4");
        await File.WriteAllTextAsync(Path.Combine(_folder, "Sibling.info.json"), """{ "upload_date": "20110203" }""");
        var recorded = await AddAsync(videos, "recorded", null, info);
        var nextTo = await AddAsync(videos, "next-to", sibling);
        var missing = await AddAsync(videos, "missing", null, Path.Combine(_folder, "Gone.info.json"));
        var dated = await AddAsync(videos, "dated", null, info);
        await videos.SetUploadDateIfMissingAsync(dated.Id, new DateTime(2001, 1, 1));

        var filled = await new UploadDateBackfill(factory).RunAsync();

        filled.Should().Be(2);
        (await videos.GetByIdAsync(recorded.Id))!.UploadDate.Should().Be(new DateTime(2023, 4, 15));
        (await videos.GetByIdAsync(nextTo.Id))!.UploadDate.Should().Be(new DateTime(2011, 2, 3));
        (await videos.GetByIdAsync(missing.Id))!.UploadDate.Should().BeNull();
        (await videos.GetByIdAsync(dated.Id))!.UploadDate.Should().Be(new DateTime(2001, 1, 1));
    }

    [Fact]
    public async Task UploadDateBackfill_ShouldReadAFolderOnce_AndGetPastVideosWithoutAnInfoFile()
    {
        var (videos, connection, factory) = Library();
        using var _c = connection;
        for (var i = 0; i < 30; i++)
            await AddAsync(videos, $"none-{i}", Path.Combine(_folder, $"None {i}.mp4"));
        await AddAsync(videos, "gone-folder", Path.Combine(_folder, "gone", "File.mp4"));
        await File.WriteAllTextAsync(Path.Combine(_folder, "Last.info.json"), """{ "upload_date": "20110203" }""");
        var last = await AddAsync(videos, "last", Path.Combine(_folder, "Last.mp4"));
        var folders = new System.Collections.Generic.List<string>();
        var backfill = new UploadDateBackfill(factory)
        {
            Limit = 5,
            InfoFilesIn = folder =>
            {
                folders.Add(folder);
                return Directory.EnumerateFiles(folder, "*.info.json");
            }
        };

        (await backfill.RunAsync()).Should().Be(1, "only info files that are read count for the limit");

        (await videos.GetByIdAsync(last.Id))!.UploadDate.Should().Be(new DateTime(2011, 2, 3));
        folders.Should().BeEquivalentTo(_folder, Path.Combine(_folder, "gone"));
    }
}
