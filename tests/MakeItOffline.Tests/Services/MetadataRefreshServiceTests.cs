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
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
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
            File.WriteAllText(template.Replace("%(ext)s", "info.json"), "{\"title\":\"New title\"}");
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
        () => new DateTime(2026, 12, 1));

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
        MetadataRefreshService.BuildSideFileOptions(Path.Combine(_folder, "A.mp4"), writeDescription: true).ToString()
            .Should().Contain("--write-description");
        MetadataRefreshService.BuildSideFileOptions(Path.Combine(_folder, "A.mp4"), writeDescription: false).ToString()
            .Should().NotContain("--write-description");
    }

    private sealed class SummaryLog(List<string> summaries) : IOperationLog
    {
        public void Line(string text) { }
        public void Progress(int done, int total) { }
        public void Finish(bool success, string summary) => summaries.Add(summary);
    }
}
