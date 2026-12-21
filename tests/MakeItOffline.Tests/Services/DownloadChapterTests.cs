using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Moq;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// A profile's chapter choices: one file per chapter next to the video, and chapters cut out by title.
/// </summary>
public sealed class DownloadChapterTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "Chapters", Guid.NewGuid().ToString("N"));
    private readonly string _ffmpeg;
    private readonly Mock<ILoggerService> _logger = new();

    public DownloadChapterTests()
    {
        Directory.CreateDirectory(_folder);
        _ffmpeg = Path.Combine(_folder, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
        File.WriteAllBytes(_ffmpeg, [0]);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }

    private AppSettings Settings()
    {
        var settings = new AppSettings { DownloadFolder = _folder, FFmpegPath = _ffmpeg };
        settings.Download.DownloadDubs = false;
        return settings;
    }

    private async Task<string> MainOptionsAsync(AppSettings settings, DownloadProfile? profile)
    {
        var runner = new FakeYtDlpRunner { DownloadHandler = SucceedWithFile("Video.mp4") };
        var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=abc", VpnRoute = VpnRoutes.Direct };
        await CreateService(settings, runner).DownloadVideoAsync(item, profile);
        return runner.DownloadCalls.First().Options!.ToString();
    }

    [Fact]
    public async Task NoChapterChoice_ShouldAddNoChapterOptions()
    {
        var options = await MainOptionsAsync(Settings(), new DownloadProfile { Name = "Plain" });

        options.Should().NotContain("--split-chapters").And.NotContain("--remove-chapters").And.NotContain("chapter:");
    }

    [Fact]
    public async Task NoProfile_ShouldAddNoChapterOptions()
    {
        (await MainOptionsAsync(Settings(), null)).Should().NotContain("chapters");
    }

    [Fact]
    public async Task SplitChapters_ShouldSaveChapterFilesInAFolderNextToTheVideo()
    {
        var options = await MainOptionsAsync(Settings(), new DownloadProfile { Name = "Lectures", SplitChapters = true });

        options.Should().Contain("--split-chapters");
        options.Should().Contain("--output \"chapter:" + _folder).And.Contain(DownloadService.ChapterFileTemplate + "\"");
        options.Should().NotContain("--remove-chapters");
    }

    [Fact]
    public async Task SplitChapters_UsesTheCustomNumberedNameWithoutChangingTheVideo()
    {
        var settings = Settings();
        settings.Download.FileNames.TypeTemplates = new()
        {
            ["chapter"] = "lesson %(section_number)03d.%(ext)s",
            ["description"] = "notes.%(ext)s"
        };

        var options = await MainOptionsAsync(settings, new DownloadProfile { Name = "Course", SplitChapters = true });

        options.Should().Contain("lesson %(section_number)03d.%(ext)s").And.Contain("%(title)s.desc-notes.%(ext)s");
        options.Split("chapter:").Should().HaveCount(2);
        (await MainOptionsAsync(settings, null)).Should().NotContain("chapter:");
        var custom = await MainOptionsAsync(settings, new DownloadProfile { Name = "Manual", CustomArguments = "--split-chapters" });
        custom.Should().Contain("lesson %(section_number)03d.%(ext)s");
        custom.Split("--split-chapters").Should().HaveCount(2);
    }

    [Fact]
    public async Task RemoveChapters_ShouldPassThePatternOn()
    {
        var options = await MainOptionsAsync(Settings(), new DownloadProfile { Name = "No intros", RemoveChapters = " (?i)intro|outro " });

        options.Should().Contain("--remove-chapters \"(?i)intro|outro\"");
        options.Should().NotContain("--split-chapters");
    }

    [Fact]
    public async Task BothChoices_ShouldBothBeSent()
    {
        var profile = new DownloadProfile { Name = "Both", SplitChapters = true, RemoveChapters = "*0:00-0:30" };

        var options = await MainOptionsAsync(Settings(), profile);

        options.Should().Contain("--split-chapters").And.Contain("--remove-chapters \"*0:00-0:30\"");
    }

    [Fact]
    public async Task AnInvalidPattern_ShouldBeLeftOutWithAWarning()
    {
        var options = await MainOptionsAsync(Settings(), new DownloadProfile { Name = "Broken", RemoveChapters = "(" });

        options.Should().NotContain("--remove-chapters");
        _logger.Verify(l => l.LogWarning(It.Is<string>(m => m.Contains("chapters are not removed")), It.IsAny<object[]>()), Times.Once);
    }

    [Fact]
    public async Task MissingFFmpeg_ShouldDownloadTheWholeVideoAndWarn()
    {
        var settings = Settings();
        settings.FFmpegPath = Path.Combine(_folder, "missing", "ffmpeg.exe");
        var profile = new DownloadProfile { Name = "Lectures", SplitChapters = true, RemoveChapters = "intro" };

        var options = await MainOptionsAsync(settings, profile);

        options.Should().NotContain("--split-chapters").And.NotContain("--remove-chapters");
        _logger.Verify(l => l.LogWarning(It.Is<string>(m => m.Contains("Chapters skipped")), It.IsAny<object[]>()), Times.AtLeastOnce);
    }

    [Fact]
    public async Task ProfileExtraArguments_ShouldWinWithoutRepeats()
    {
        var profile = new DownloadProfile
        {
            Name = "Own arguments",
            SplitChapters = true,
            RemoveChapters = "intro",
            CustomArguments = "--split-chapters --remove-chapters outro"
        };

        var options = await MainOptionsAsync(Settings(), profile);

        options.Split("--split-chapters").Should().HaveCount(2, "it is asked for once");
        options.Should().Contain("--remove-chapters \"outro\"").And.NotContain("--remove-chapters \"intro\"");
    }

    [Theory]
    [InlineData("Video.%(ext)s")]
    [InlineData("%(title)s.%(ext)s")]
    public void ChapterOutput_ShouldUseTheVideosFolder(string fileName)
    {
        var folder = Path.Combine(_folder, "Channel");

        DownloadService.ChapterOutput(Path.Combine(folder, fileName))
            .Should().Be("chapter:" + Path.Combine(folder, "%(title)s - chapters/%(section_number)03d %(section_title)s.%(ext)s"));
    }

    [Fact]
    public void ChapterOutput_WithoutAFolder_ShouldStillNameTheFiles()
    {
        DownloadService.ChapterOutput("%(title)s.%(ext)s").Should().Be("chapter:" + DownloadService.ChapterFileTemplate);
    }

    private Func<string, IProgress<DownloadProgress>?, IProgress<string>?, CancellationToken, OptionSet?, Task<RunResult<string>>> SucceedWithFile(string name) =>
        (_, _, _, _, _) =>
        {
            var path = Path.Combine(_folder, name);
            File.WriteAllBytes(path, new byte[16]);
            return Task.FromResult(new RunResult<string>(true, [], path));
        };

    private DownloadService CreateService(AppSettings settings, FakeYtDlpRunner runner)
    {
        var videos = new Mock<IVideoRepository>();
        videos.Setup(repository => repository.AddAsync(It.IsAny<Video>())).ReturnsAsync((Video video) => { video.Id = 1; return video; });
        videos.Setup(repository => repository.UpdateAsync(It.IsAny<Video>())).ReturnsAsync((Video video) => video);
        return new DownloadService(settings, videos.Object, _logger.Object, null, runner, null);
    }
}
