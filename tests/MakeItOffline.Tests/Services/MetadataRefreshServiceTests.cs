using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
using Moq;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Refreshing the metadata of videos: new side files next to the file, which keeps its name; the database only for
/// a video never downloaded; a note for a video gone from the site.
/// </summary>
public sealed class MetadataRefreshServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly VideoRepository _videos;
    private readonly ChannelRepository _channels;
    private readonly AppSettings _settings;
    private readonly Mock<ISubscriptionService> _subscriptions = new();
    private readonly FakeYtDlpRunner _runner = new();
    private readonly List<string> _summaries = [];
    private readonly List<(string Url, string? Route)> _fetches = [];
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "MetadataRefresh", Guid.NewGuid().ToString("N"));

    public MetadataRefreshServiceTests()
    {
        Directory.CreateDirectory(_folder);
        _settings = new AppSettings { DownloadFolder = _folder, DelayBetweenDownloadsMs = 0 };
        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        var factory = new TestDbContextFactory(options);
        _videos = new VideoRepository(factory);
        _channels = new ChannelRepository(factory);

        _subscriptions.Setup(s => s.FetchVideoAsync(It.IsAny<string>(), It.IsAny<string?>()))
            .ReturnsAsync((string url, string? route) =>
            {
                _fetches.Add((url, route));
                return url.Contains("deleted")
                    ? new RunResult<VideoData>(false, ["ERROR: [youtube] This video has been deleted"], null!)
                    : new RunResult<VideoData>(true, [], new VideoData
                    {
                        ID = "x",
                        Title = "New title",
                        Description = "New description",
                        ViewCount = 5000,
                        LikeCount = 50,
                        Uploader = "New uploader",
                        Duration = 61,
                        Thumbnail = "https://i.ytimg.com/vi/x/new.jpg"
                    });
            });
        _runner.DownloadHandler = (_, _, _, _, options) =>
        {
            // Like yt-dlp with --skip-download: only the side files, named by the template
            var template = options!.Output.Replace("%%", "%");
            if (options.WriteInfoJson)
                File.WriteAllText(template.Replace("%(ext)s", "info.json"), "{\"title\":\"New title\"}");
            if (options.WriteThumbnail)
                File.WriteAllBytes(template.Replace("%(ext)s", "jpg"), [1, 2]);
            return Task.FromResult(new RunResult<string>(true, [], string.Empty));
        };
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }

    private MetadataRefreshService Service(Func<string, string, Task<bool>>? saveThumbnail = null) => new(
        _videos, _subscriptions.Object, _settings, _runner, null,
        title => new SummaryLog(_summaries), saveThumbnail ?? ((_, _) => Task.FromResult(false)),
        () => new DateTime(2026, 12, 1), (_, _) => Task.FromResult(_measured), probePicture: (_, _) => Task.FromResult(_picture));

    private TimeSpan? _measured;
    private (int, int)? _picture;

    [Fact]
    public async Task FillMissing_ForAFileFoundOnDisk_ReadsTheFileAndTheSite_AndKeepsWhatIsKnown()
    {
        _measured = TimeSpan.FromSeconds(75);
        _picture = (1280, 720);
        var video = await AddDownloadedAsync("عنوان", "fillmiss001");
        await _videos.UpdateMetadataAsync(video.Id, new VideoMetadataUpdate { Description = "My words" });

        var result = await Service().FillMissingAsync(video.Id);

        result.Problem.Should().BeNull();
        var saved = (await _videos.GetByIdAsync(video.Id))!;
        saved.Title.Should().Be("عنوان", "the title stays");
        saved.OtherTitle.Should().Be("New title");
        saved.Description.Should().Be("My words");
        saved.ViewCount.Should().Be(5000);
        saved.LikeCount.Should().Be(50);
        saved.Uploader.Should().Be("New uploader");
        saved.Duration.Should().Be(TimeSpan.FromSeconds(75), "the file's own length counts");
        saved.Quality.Should().Be("1280x720");
        saved.Format.Should().Be("mp4");
        saved.FileSizeBytes.Should().Be(64);
        result.Video!.ViewCount.Should().Be(5000);
        _runner.DownloadCalls.Should().BeEmpty("no side files are written");

        // The site did not give an upload date: it is not asked for it at every look
        var service = Service();
        await service.FillMissingAsync(video.Id);
        await service.FillMissingAsync(video.Id);
        _fetches.Should().HaveCount(2);
    }

    [Fact]
    public async Task FillMissing_WithAnInfoFile_DoesNotAskTheSite_AndThenHasNothingToDo()
    {
        _measured = TimeSpan.FromSeconds(75);
        _picture = (640, 360);
        var video = await AddDownloadedAsync("Saved", "fillmiss002");
        await File.WriteAllTextAsync(Path.Combine(_folder, "Saved.info.json"),
            "{\"id\":\"fillmiss002\",\"title\":\"Other\",\"description\":\"From file\",\"upload_date\":\"20200102\",\"view_count\":7,\"duration\":80}");

        var result = await Service().FillMissingAsync(video.Id);

        (result.Video!.Description, result.Video.ViewCount, result.Video.UploadDate).Should().Be(("From file", 7L, new DateTime(2020, 1, 2)));
        result.Video.Title.Should().Be("Saved");
        (await Service().FillMissingAsync(video.Id)).Should().Be(new MissingDetailsResult(null));
        _fetches.Should().BeEmpty();
    }

    [Fact]
    public async Task FillMissing_WhenTheSiteNoLongerHasIt_ShowsWhatTheFileSays_AndTheReason()
    {
        _picture = (640, 360);
        var video = await AddDownloadedAsync("Gone", "deleted0001");

        var result = await Service().FillMissingAsync(video.Id);

        result.Video!.Quality.Should().Be("640x360");
        result.Problem.Should().Contain("deleted");
        (await _videos.GetByIdAsync(video.Id))!.Status.Should().Be(MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete);
    }

    private async Task<Video> AddDownloadedAsync(string name, string id = "refresh0001", int? channelId = null)
    {
        var file = Path.Combine(_folder, $"{name}.mp4");
        await File.WriteAllBytesAsync(file, new byte[64]);
        return await _videos.AddAsync(new Video
        {
            Url = $"https://www.youtube.com/watch?v={id}",
            Title = name,
            FilePath = file,
            ChannelId = channelId,
            Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        });
    }

    [Fact]
    public async Task DownloadedVideo_ShouldGetNewSideFilesUnderItsOwnNameWithoutADownload()
    {
        var video = await AddDownloadedAsync("Old title");

        var result = await Service().RefreshAsync([video.Id], "Old title");

        result.Refreshed.Should().Be(1);
        var options = _runner.DownloadCalls.Single().Options!;
        options.ToString().Should().Contain("--skip-download").And.Contain("--force-overwrites")
            .And.Contain("--write-info-json").And.Contain("--write-thumbnail");
        options.Output.Should().Be(Path.Combine(_folder, "Old title.%(ext)s"));
        File.Exists(Path.Combine(_folder, "Old title.info.json")).Should().BeTrue();
        File.Exists(Path.Combine(_folder, "Old title.jpg")).Should().BeTrue();
    }

    [Fact]
    public async Task AThumbnailWithAFolderOfItsOwn_ShouldBeReplacedThereAndRecorded()
    {
        var video = await AddDownloadedAsync("Old title");
        var art = Path.Combine(_folder, "art", "abc");
        Directory.CreateDirectory(Path.GetDirectoryName(art)!);
        File.WriteAllText(art + ".webp", "old");
        video.SeparateFiles = art + ".webp";
        await _videos.UpdateAsync(video);
        _runner.DownloadHandler = (_, _, _, _, _) =>
        {
            File.WriteAllText(art + ".jpg", "new");
            return Task.FromResult(new RunResult<string>(true, [], string.Empty));
        };

        (await Service().RefreshAsync([video.Id], "Old title")).Refreshed.Should().Be(1);

        _runner.DownloadCalls.Single().Options!.ToString().Should().Contain($"thumbnail:{art}.%(ext)s");
        var saved = (await _videos.GetByIdAsync(video.Id))!;
        saved.ThumbnailFilePath.Should().Be(art + ".jpg");
        SeparateFiles.Read(saved.SeparateFiles).Should().Contain(art + ".jpg");
    }

    [Fact]
    public async Task AVideoWithoutAnAddress_ShouldNotBeAskedFor()
    {
        var video = await AddDownloadedAsync("Home video");
        video.Url = string.Empty;
        await _videos.UpdateAsync(video);

        var result = await Service().RefreshAsync([video.Id], "Home video");

        result.Failed.Should().Be(1);
        result.Lines.Should().ContainSingle().Which.Should().Contain("it has no address");
        _runner.FetchCalls.Should().BeEmpty();
        _runner.DownloadCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Refresh_ShouldUpdateTheFieldsAndKeepTheFileNameAfterATitleChange()
    {
        var video = await AddDownloadedAsync("Old title");

        await Service().RefreshAsync([video.Id], "Old title");

        var saved = (await _videos.GetByIdAsync(video.Id))!;
        saved.Title.Should().Be("New title");
        saved.Description.Should().Be("New description");
        saved.ViewCount.Should().Be(5000);
        saved.LikeCount.Should().Be(50);
        saved.Uploader.Should().Be("New uploader");
        saved.Duration.Should().Be(TimeSpan.FromSeconds(61));
        saved.FilePath.Should().Be(Path.Combine(_folder, "Old title.mp4"), "the file is never renamed");
        File.Exists(saved.FilePath).Should().BeTrue();
        saved.InfoJsonPath.Should().Be(Path.Combine(_folder, "Old title.info.json"));
        saved.ThumbnailFilePath.Should().Be(Path.Combine(_folder, "Old title.jpg"));
        saved.Status.Should().Be(MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete);
        _summaries.Should().ContainSingle().Which.Should().Be("Refreshed 1");
    }

    [Fact]
    public async Task PercentInTheName_ShouldBeEscapedInTheTemplate()
    {
        var video = await AddDownloadedAsync("100% done");

        await Service().RefreshAsync([video.Id], "100% done");

        _runner.DownloadCalls.Single().Options!.Output.Should().Be(Path.Combine(_folder, "100%% done.%(ext)s"));
        File.Exists(Path.Combine(_folder, "100% done.info.json")).Should().BeTrue();
    }

    [Fact]
    public async Task VideoNeverDownloaded_ShouldOnlyUpdateTheDatabaseAndItsThumbnail()
    {
        var thumbnail = Path.Combine(_folder, "thumb.jpg");
        await File.WriteAllBytesAsync(thumbnail, [0]);
        var video = await _videos.AddAsync(new Video
        {
            Url = "https://www.youtube.com/watch?v=notdown0001",
            Title = "Old",
            ThumbnailFilePath = thumbnail,
            Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        });
        var saved = new List<(string Url, string Path)>();

        await Service((url, path) => { saved.Add((url, path)); return Task.FromResult(true); }).RefreshAsync([video.Id], "Old");

        _runner.DownloadCalls.Should().BeEmpty("there is no file to write side files next to");
        var stored = (await _videos.GetByIdAsync(video.Id))!;
        stored.Title.Should().Be("New title");
        stored.ThumbnailUrl.Should().Be("https://i.ytimg.com/vi/x/new.jpg");
        stored.FilePath.Should().BeNull();
        saved.Should().ContainSingle().Which.Should().Be(("https://i.ytimg.com/vi/x/new.jpg", thumbnail));
    }

    [Fact]
    public async Task DeletedVideo_ShouldKeepItsFileAndStatusAndGetANote()
    {
        var video = await AddDownloadedAsync("Gone", "deleted0001");

        // Its years are Hijri, which a saved note does not follow. This changes the culture of this test only
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("ar-SA");
        var result = await Service().RefreshAsync([video.Id], "Gone");

        result.Unavailable.Should().Be(1);
        result.Summary.Should().Be("Refreshed 0, 1 no longer available");
        var saved = (await _videos.GetByIdAsync(video.Id))!;
        saved.Status.Should().Be(MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete);
        saved.FilePath.Should().NotBeNull();
        saved.ErrorMessage.Should().Be("No longer available on the site (checked 2026-12-01)");
        _runner.DownloadCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task ChannelRoute_ShouldBeUsed()
    {
        _settings.VpnGateways = "Proton 1=socks5h://127.0.0.1:18120";
        var channel = await _channels.AddAsync(new Channel { Url = "https://www.youtube.com/@routed", Name = "Routed", VpnRoute = "Proton 1", CreatedAt = DateTime.UtcNow });
        var video = await AddDownloadedAsync("Routed video", channelId: channel.Id);

        await Service().RefreshAsync([video.Id], "Routed video");

        _fetches.Single().Route.Should().Be("Proton 1");
        _runner.DownloadCalls.Single().Options!.Proxy.Should().Be("socks5h://127.0.0.1:18120");
    }

    [Fact]
    public void SideFileOptions_ShouldWriteTheDescriptionOnlyWhenAsked()
    {
        MetadataRefreshService.BuildSideFileOptions(Path.Combine(_folder, "A.mp4"), new DownloadSettings { WriteDescription = true }).ToString()
            .Should().Contain("--write-description");
        MetadataRefreshService.BuildSideFileOptions(Path.Combine(_folder, "A.mp4"), new DownloadSettings { WriteDescription = false }).ToString()
            .Should().NotContain("--write-description");
    }

    [Fact]
    public async Task SideFilesThatAreOffInSettings_ShouldNotBeWritten()
    {
        _settings.Download.WriteInfoJson = false;
        _settings.Download.WriteDescription = false;
        var video = await AddDownloadedAsync("Old title");

        (await Service().RefreshAsync([video.Id], "Old title")).Refreshed.Should().Be(1);

        File.Exists(Path.Combine(_folder, "Old title.info.json")).Should().BeFalse();
        File.Exists(Path.Combine(_folder, "Old title.jpg")).Should().BeTrue();

        _settings.Download.WriteThumbnail = false;
        await Service().RefreshAsync([video.Id], "Old title");

        _runner.DownloadCalls.Should().ContainSingle("there is nothing left to write");
        (await _videos.GetByIdAsync(video.Id))!.Title.Should().Be("New title");
    }

    [Fact]
    public async Task SideFiles_ShouldGoInTheirSubFolders_AndThoseDeletedAfterADownloadAreNotWritten()
    {
        _settings.Download.InfoJsonPlacement = CompanionPlacement.SubFolder;
        _settings.Download.ThumbnailPlacement = CompanionPlacement.DeleteAfterDownload;
        _settings.Download.SubtitlePlacement = CompanionPlacement.DeleteAfterDownload;
        var video = await AddDownloadedAsync("Old title");
        var subtitles = Path.Combine(_folder, "Old title.en.vtt");
        await File.WriteAllTextAsync(subtitles, "WEBVTT");
        var inData = Path.Combine(_folder, ".data", "Old title.info.json");
        Directory.CreateDirectory(Path.GetDirectoryName(inData)!);
        await File.WriteAllTextAsync(inData, "old");

        await Service().RefreshAsync([video.Id], "Old title");

        (await File.ReadAllTextAsync(inData)).Should().Contain("New title");
        File.Exists(Path.Combine(_folder, "Old title.info.json")).Should().BeFalse();
        File.Exists(Path.Combine(_folder, "Old title.jpg")).Should().BeFalse();
        File.Exists(subtitles).Should().BeTrue("the refresh did not write them");
        var saved = (await _videos.GetByIdAsync(video.Id))!;
        saved.InfoJsonPath.Should().Be(inData);
        saved.ThumbnailFilePath.Should().BeNull();
    }

    [Fact]
    public async Task SideFiles_ShouldGoWhereTheVideosProfileSays()
    {
        var video = await AddDownloadedAsync("Old title");
        var profile = new DownloadProfile
        {
            Name = "Own places",
            InfoJsonPlacement = CompanionPlacement.SubFolder,
            ThumbnailPlacement = CompanionPlacement.DeleteAfterDownload
        };
        _context.DownloadProfiles.Add(profile);
        await _context.SaveChangesAsync();
        await _context.Videos.Where(v => v.Id == video.Id).ExecuteUpdateAsync(set => set.SetProperty(v => v.DownloadProfileId, profile.Id));

        await Service().RefreshAsync([video.Id], "Old title");

        File.Exists(Path.Combine(_folder, ".data", "Old title.info.json")).Should().BeTrue();
        File.Exists(Path.Combine(_folder, "Old title.info.json")).Should().BeFalse();
        (await _videos.GetByIdAsync(video.Id))!.ThumbnailFilePath.Should().BeNull();
    }

    // ===== Reload from the files =====

    private const string InfoJson = """
        {"title":"Title in the file","description":"Text in the file","uploader":"Author","upload_date":"20250203",
         "duration":61.5,"view_count":1234,"like_count":null,"age_limit":18,"comments":[{"id":"1","text":"Hello","author":"A"}]}
        """;

    [Theory]
    [InlineData("")]
    [InlineData(".data")]
    public async Task Reload_ShouldReadTheInfoFileAndTheVideoFile_WithoutTheSite(string folder)
    {
        var video = await AddDownloadedAsync("Old title", "deleted0001");
        await _videos.UpdateMetadataAsync(video.Id, new VideoMetadataUpdate { LikeCount = 7, FileSizeBytes = 1, Note = "No longer available on the site (checked 2026-11-01)" });
        var info = Path.Combine(_folder, folder, "Old title.info.json");
        Directory.CreateDirectory(Path.GetDirectoryName(info)!);
        await File.WriteAllTextAsync(info, InfoJson);
        _measured = TimeSpan.FromSeconds(70);

        var result = await Service().ReloadFromFilesAsync([video.Id], "Old title");

        result.Summary.Should().Be("Reloaded 1");
        _fetches.Should().BeEmpty();
        _runner.DownloadCalls.Should().BeEmpty();
        var saved = (await _videos.GetByIdAsync(video.Id))!;
        saved.Title.Should().Be("Title in the file");
        saved.Description.Should().Be("Text in the file");
        saved.Uploader.Should().Be("Author");
        saved.UploadDate.Should().Be(new DateTime(2025, 2, 3));
        saved.ViewCount.Should().Be(1234);
        saved.LikeCount.Should().Be(7, "the file does not say");
        saved.AgeLimit.Should().Be(18);
        saved.FileSizeBytes.Should().Be(64);
        saved.Duration.Should().Be(TimeSpan.FromSeconds(70), "the video itself is measured");
        saved.InfoJsonPath.Should().Be(info);
        saved.ErrorMessage.Should().StartWith("No longer available", "nothing new is known of the site");
        (await _videos.HasCommentsAsync(video.Id)).Should().BeFalse("Settings do not keep comments in the database");
    }

    [Fact]
    public async Task Reload_ShouldKeepAGivenNameAndTakeTheLengthOfTheInfoFile_WhenTheVideoCannotBeMeasured()
    {
        _settings.Download.StoreComments = true;
        var video = await AddDownloadedAsync("My name");
        video.OriginalTitle = "Site title";
        video.FilePath = null;
        video.InfoJsonPath = Path.Combine(_folder, "kept.info.json");
        await _videos.UpdateAsync(video);
        await File.WriteAllTextAsync(video.InfoJsonPath, InfoJson);

        (await Service().ReloadFromFilesAsync([video.Id], "My name")).Reloaded.Should().Be(1);

        var saved = (await _videos.GetByIdAsync(video.Id))!;
        saved.Title.Should().Be("My name");
        saved.OriginalTitle.Should().Be("Title in the file");
        saved.Duration.Should().Be(TimeSpan.FromSeconds(61.5));
        (await _videos.HasCommentsAsync(video.Id)).Should().BeTrue();
    }

    [Fact]
    public async Task Reload_ShouldCountTheVideosItCouldNotReload_AndLeaveThemAsTheyAre()
    {
        var good = await AddDownloadedAsync("Good", "good0000001");
        var none = await AddDownloadedAsync("None", "none0000001");
        var broken = await AddDownloadedAsync("Broken", "broken00001");
        await File.WriteAllTextAsync(Path.Combine(_folder, "Good.info.json"), InfoJson);
        await File.WriteAllTextAsync(Path.Combine(_folder, "Broken.info.json"), "{ \"title\": ");

        var result = await Service().ReloadFromFilesAsync([good.Id, none.Id, broken.Id], "3 videos");

        result.Summary.Should().Be("Reloaded 1, 2 not reloaded");
        result.Lines.Should().HaveCount(3);
        result.Lines[1].Should().Be("[2/3] Not reloaded, no .info.json file: None");
        (await _videos.GetByIdAsync(none.Id))!.Title.Should().Be("None");
        (await _videos.GetByIdAsync(broken.Id))!.Title.Should().Be("Broken");
        _summaries.Should().Equal("Reloaded 1, 2 not reloaded");
    }

    [Fact]
    public async Task Reload_ShouldReadOddFiles_AndGoOnAfterAVideoThatFails()
    {
        var half = await AddDownloadedAsync("Half", "half0000001");
        var fails = await AddDownloadedAsync("Fails", "fails000001");
        var good = await AddDownloadedAsync("Good", "good0000001");
        await File.WriteAllTextAsync(Path.Combine(_folder, "Half.info.json"), """{"title":"Cat \ud83d","duration":1e300,"uploader":"Author"}""");
        await File.WriteAllTextAsync(Path.Combine(_folder, "Fails.info.json"), InfoJson);
        await File.WriteAllTextAsync(Path.Combine(_folder, "Good.info.json"), InfoJson);
        var service = new MetadataRefreshService(_videos, _subscriptions.Object, _settings, _runner, null, _ => new SummaryLog(_summaries), null, null,
            (path, _) => path.Contains("Fails") ? throw new InvalidOperationException("odd") : Task.FromResult<TimeSpan?>(null));

        var result = await service.ReloadFromFilesAsync([half.Id, fails.Id, good.Id], "3 videos");

        result.Summary.Should().Be("Reloaded 2, 1 not reloaded");
        result.Lines[1].Should().StartWith("[2/3] Not reloaded, odd");
        var saved = (await _videos.GetByIdAsync(half.Id))!;
        saved.Title.Should().Be("Cat \ufffd");
        saved.Uploader.Should().Be("Author");
        saved.Duration.Should().BeNull();
        (await _videos.GetByIdAsync(good.Id))!.Title.Should().Be("Title in the file");
    }

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=mine0000001", """{"id":"other000001"}""", false)]
    [InlineData("https://www.youtube.com/watch?v=mine0000001", """{"id":"other000001","webpage_url":"https://www.youtube.com/watch?v=other000001"}""", false)]
    [InlineData("https://www.youtube.com/watch?v=mine0000001", """{"id":"mine0000001"}""", true)]
    [InlineData("https://youtu.be/mine0000001?t=5", """{"webpage_url":"https://www.youtube.com/watch?v=mine0000001"}""", true)]
    [InlineData("https://example.com/v/1", """{"id":"9","webpage_url":"https://example.com/v/2"}""", false)]
    [InlineData("https://example.com/v/1", """{"id":"9","webpage_url":"http://www.example.com/v/1/"}""", true)]
    [InlineData("https://example.com/short", """{"id":"9","webpage_url":"https://example.com/v/1","original_url":"https://example.com/short"}""", true)]
    [InlineData("https://example.com/v/1", """{"id":"9"}""", true)]
    [InlineData("https://www.youtube.com/watch?v=mine0000001", "{}", true)]
    [InlineData("", """{"id":"other000001","webpage_url":"https://www.youtube.com/watch?v=other000001"}""", true)]
    public void AnInfoFile_ShouldBeOfTheVideo(string url, string info, bool itsOwn) =>
        MetadataRefreshService.IsAbout(new Video { Url = url, Title = "x" }, System.Text.Encoding.UTF8.GetBytes(info)).Should().Be(itsOwn);

    [Fact]
    public async Task Reload_ShouldRefuseTheInfoFileOfAnotherVideo()
    {
        var video = await AddDownloadedAsync("Mine", "mine0000001");
        await File.WriteAllTextAsync(Path.Combine(_folder, "Mine.info.json"), """{"id":"other000001","title":"Other"}""");

        var result = await Service().ReloadFromFilesAsync([video.Id], "Mine");

        result.Reloaded.Should().Be(0);
        result.Lines.Single().Should().Contain("is of another video: Mine");
        (await _videos.GetByIdAsync(video.Id))!.Title.Should().Be("Mine");
    }

    private sealed class SummaryLog(List<string> summaries) : IOperationLog
    {
        public void Line(string text) { }
        public void Progress(int done, int total) { }
        public void Finish(bool success, string summary) => summaries.Add(summary);
    }
}
