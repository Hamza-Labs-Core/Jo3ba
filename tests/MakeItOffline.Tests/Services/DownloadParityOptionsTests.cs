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
using YoutubeDLSharp.Options;
using UiDownloadStatus = MakeItOffline.Avalonia.Models.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Tartube's download options: a format string, embedding from Settings, remux / recode / thumbnail conversion,
/// fragments in parallel, a chosen file name, ignored errors and warnings, and where companion files go.
/// </summary>
public sealed class DownloadParityOptionsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "ParityOptions", Guid.NewGuid().ToString("N"));

    public DownloadParityOptionsTests() => Directory.CreateDirectory(_folder);

    private AppSettings Settings()
    {
        var settings = new AppSettings { DownloadFolder = _folder };
        settings.Download.DownloadDubs = false;
        return settings;
    }

    private async Task<(OptionSet Options, DownloadItem Item, bool Result)> DownloadAsync(
        AppSettings settings, DownloadProfile? profile = null, DownloadItem? item = null, FakeYtDlpRunner? runner = null)
    {
        runner ??= new FakeYtDlpRunner { DownloadHandler = SucceedWithFiles("Video.webm") };
        item ??= Item();
        var result = await CreateService(settings, runner).DownloadVideoAsync(item, profile);
        return (runner.DownloadCalls.First().Options!, item, result);
    }

    // ===== DL16: embed thumbnail and metadata from Settings =====

    [Fact]
    public async Task WithoutAProfile_SettingsEmbed_ShouldEmbedThumbnailAndMetadata()
    {
        var settings = Settings();
        settings.Download.EmbedThumbnail = true;
        settings.Download.EmbedMetadata = true;

        var (options, _, _) = await DownloadAsync(settings);

        options.EmbedThumbnail.Should().BeTrue();
        options.EmbedMetadata.Should().BeTrue();
    }

    [Fact]
    public async Task ByDefault_ShouldNotEmbed()
    {
        var (options, _, _) = await DownloadAsync(Settings());

        options.EmbedThumbnail.Should().BeFalse();
        options.EmbedMetadata.Should().BeFalse();
    }

    [Fact]
    public async Task AProfile_ShouldDecideEmbeddingOverSettings()
    {
        var settings = Settings();
        settings.Download.EmbedThumbnail = true;
        settings.Download.EmbedMetadata = true;

        var (options, _, _) = await DownloadAsync(settings, new DownloadProfile { Name = "Plain", EmbedMetadata = true });

        options.EmbedThumbnail.Should().BeFalse("the profile does not embed the thumbnail");
        options.EmbedMetadata.Should().BeTrue();
    }

    // ===== DL53: fragments in parallel =====

    [Fact]
    public async Task SettingsFragments_ShouldBePassedAndAProfileShouldOverrideThem()
    {
        var settings = Settings();
        settings.Download.ConcurrentFragments = 4;

        (await DownloadAsync(settings)).Options.ConcurrentFragments.Should().Be(4);
        (await DownloadAsync(settings, new DownloadProfile { Name = "Fast", ConcurrentFragments = 8 })).Options.ConcurrentFragments.Should().Be(8);
    }

    [Fact]
    public async Task OneFragment_ShouldAddNothing()
    {
        var (options, _, _) = await DownloadAsync(Settings());

        options.ToString().Should().NotContain("--concurrent-fragments").And.NotContain("-N ");
    }

    [Fact]
    public async Task AProfileWhoseExtraArgumentsSetFragments_ShouldKeepThem()
    {
        var settings = Settings();
        settings.Download.ConcurrentFragments = 4;

        var (options, _, _) = await DownloadAsync(settings, new DownloadProfile { Name = "Own", CustomArguments = "-N 2" });

        options.ConcurrentFragments.Should().BeNull("the profile's own -N is used");
        options.ToString().Should().Contain("-N \"2\"");
    }

    // ===== DL6: format string =====

    [Fact]
    public async Task AProfileFormatString_ShouldBeUsedInsteadOfItsQuality()
    {
        var (options, _, _) = await DownloadAsync(Settings(),
            new DownloadProfile { Name = "Own format", VideoQuality = "1080", FormatString = " bv*[height<=720]+ba/b " });

        options.Format.Should().Be("bv*[height<=720]+ba/b");
    }

    [Fact]
    public async Task AFormatChosenInAddDownload_ShouldWinOverTheProfile()
    {
        var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=abc", VpnRoute = VpnRoutes.Direct, FormatSelector = "137+140" };

        var (options, _, _) = await DownloadAsync(Settings(), new DownloadProfile { Name = "720", VideoQuality = "720" }, item);

        options.Format.Should().Be("137+140");
    }

    [Fact]
    public async Task AFormatThatIsNotAllowed_ShouldNotBeUsed()
    {
        var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=abc", VpnRoute = VpnRoutes.Direct, FormatSelector = "--exec rm" };

        var (options, _, _) = await DownloadAsync(Settings(), item: item);

        options.Format.Should().NotContain("exec");
    }

    // ===== DL52: remux, recode, thumbnails =====

    [Fact]
    public async Task AProfileWithConversions_ShouldRemuxRecodeAndConvertThumbnails()
    {
        var (options, _, _) = await DownloadAsync(Settings(),
            new DownloadProfile { Name = "Convert", RemuxVideo = "MKV", RecodeVideo = "mp4", ConvertThumbnails = "png" });

        var line = options.ToString();
        line.Should().Contain("--remux-video \"mkv\"").And.Contain("--recode-video \"mp4\"");
        options.ConvertThumbnails.Should().Be("png");
    }

    [Fact]
    public async Task AnAudioOnlyProfile_ShouldNotRemuxOrRecode()
    {
        var (options, _, _) = await DownloadAsync(Settings(),
            new DownloadProfile { Name = "Audio", AudioOnly = true, AudioFormat = "mp3", RemuxVideo = "mkv", RecodeVideo = "mp4" });

        options.ToString().Should().NotContain("--remux-video").And.NotContain("--recode-video");
    }

    [Fact]
    public async Task ARemuxValueThatIsNotAllowed_ShouldBeLeftOut()
    {
        var (options, _, _) = await DownloadAsync(Settings(), new DownloadProfile { Name = "Bad", RemuxVideo = "exe" });

        options.ToString().Should().NotContain("--remux-video");
    }

    [Fact]
    public async Task WithoutAThumbnailFormat_ThumbnailsStayJpg()
    {
        var (options, _, _) = await DownloadAsync(Settings(), new DownloadProfile { Name = "Plain" });

        options.ConvertThumbnails.Should().Be("jpg");
    }

    // ===== DL60: a chosen file name =====

    [Fact]
    public async Task AChosenFileName_ShouldNameTheFile()
    {
        var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=abc", VpnRoute = VpnRoutes.Direct, FileName = "Talk 100% live" };

        var (options, _, _) = await DownloadAsync(Settings(), item: item);

        Path.GetFileName(options.Output).Should().Be("Talk 100%% live.%(ext)s");
        Path.GetDirectoryName(options.Output).Should().Be(_folder);
    }

    [Fact]
    public async Task AChosenFileNameThatCannotBeUsed_ShouldNameTheFileAsUsual()
    {
        var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=abc", VpnRoute = VpnRoutes.Direct, FileName = "a/b" };

        var (options, _, _) = await DownloadAsync(Settings(), item: item);

        Path.GetFileName(options.Output).Should().Be("%(title)s.%(ext)s");
    }

    // ===== DL54: ignored errors and warnings =====

    [Fact]
    public async Task AnIgnoredError_ShouldSkipTheDownloadInsteadOfFailingIt()
    {
        var settings = Settings();
        settings.Download.IgnoreNotFoundErrors = true;
        var runner = Failing("ERROR: [youtube] abc: Unable to download webpage: HTTP Error 404: Not Found");

        var (_, item, result) = await DownloadAsync(settings, runner: runner);

        result.Should().BeFalse();
        item.Status.Should().Be(UiDownloadStatus.Cancelled);
        item.IgnoredError.Should().Contain("404");
        item.ErrorMessage.Should().BeEmpty();
    }

    [Fact]
    public async Task AnErrorThatIsNotIgnored_ShouldFailTheDownload()
    {
        var runner = Failing("ERROR: [youtube] abc: Unable to download webpage: HTTP Error 404: Not Found");

        var (_, item, result) = await DownloadAsync(Settings(), runner: runner);

        result.Should().BeFalse();
        item.Status.Should().Be(UiDownloadStatus.Failed);
        item.IgnoredError.Should().BeNull();
    }

    [Fact]
    public async Task AnErrorInTheOwnList_ShouldSkipTheDownload()
    {
        var settings = Settings();
        settings.Download.IgnoredMessages = "members-only content";
        var runner = Failing("ERROR: [youtube] abc: Join this channel to get access to members-only content");

        var (_, item, _) = await DownloadAsync(settings, runner: runner);

        item.Status.Should().Be(UiDownloadStatus.Cancelled);
    }

    [Fact]
    public async Task IgnoredWarnings_ShouldNotBeShownWithTheDownload()
    {
        var settings = Settings();
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, _) =>
            {
                var path = Path.Combine(_folder, "Video.webm");
                File.WriteAllBytes(path, new byte[16]);
                return Task.FromResult(new RunResult<string>(true,
                    ["WARNING: [youtube] abc: nsig extraction failed: Some formats may be missing", "WARNING: something else"], path));
            }
        };

        var (_, item, result) = await DownloadAsync(settings, runner: runner);

        result.Should().BeTrue();
        item.Warnings.Should().Contain("something else").And.NotContain("Some formats may be missing");
    }

    // ===== DL49: where companion files go =====

    [Fact]
    public async Task CompanionFiles_ShouldGoInSubFoldersOrBeDeletedAsSettingsSay()
    {
        var settings = Settings();
        settings.Download.InfoJsonPlacement = CompanionPlacement.SubFolder;
        settings.Download.ThumbnailPlacement = CompanionPlacement.SubFolder;
        settings.Download.DescriptionPlacement = CompanionPlacement.DeleteAfterDownload;
        var runner = new FakeYtDlpRunner { DownloadHandler = SucceedWithFiles("Video.webm", "Video.info.json", "Video.jpg", "Video.description", "Video.en.vtt") };

        var (_, _, result) = await DownloadAsync(settings, runner: runner);

        result.Should().BeTrue();
        File.Exists(Path.Combine(_folder, "Video.webm")).Should().BeTrue();
        File.Exists(Path.Combine(_folder, ".data", "Video.info.json")).Should().BeTrue();
        File.Exists(Path.Combine(_folder, ".thumbs", "Video.jpg")).Should().BeTrue();
        File.Exists(Path.Combine(_folder, "Video.description")).Should().BeFalse();
        File.Exists(Path.Combine(_folder, "Video.en.vtt")).Should().BeTrue("subtitles stay next to the video by default");
        File.Exists(Path.Combine(_folder, "Video.info.json")).Should().BeFalse();
    }

    [Fact]
    public async Task CompanionFiles_ByDefault_ShouldStayNextToTheVideo()
    {
        var runner = new FakeYtDlpRunner { DownloadHandler = SucceedWithFiles("Video.webm", "Video.info.json", "Video.jpg") };

        await DownloadAsync(Settings(), runner: runner);

        File.Exists(Path.Combine(_folder, "Video.info.json")).Should().BeTrue();
        File.Exists(Path.Combine(_folder, "Video.jpg")).Should().BeTrue();
        Directory.Exists(Path.Combine(_folder, ".data")).Should().BeFalse();
    }

    private FakeYtDlpRunner Failing(string error) => new()
    {
        DownloadHandler = (_, _, _, _, _) => Task.FromResult(new RunResult<string>(false, [error], null!))
    };

    private Func<string, IProgress<DownloadProgress>?, IProgress<string>?, CancellationToken, OptionSet?, Task<RunResult<string>>> SucceedWithFiles(params string[] names) =>
        (_, _, _, _, _) =>
        {
            foreach (var name in names)
                File.WriteAllBytes(Path.Combine(_folder, name), new byte[16]);
            return Task.FromResult(new RunResult<string>(true, [], Path.Combine(_folder, names[0])));
        };

    private static DownloadItem Item() => new() { Url = "https://www.youtube.com/watch?v=abc", VpnRoute = VpnRoutes.Direct };

    private static DownloadService CreateService(AppSettings settings, FakeYtDlpRunner runner)
    {
        var videos = new Mock<IVideoRepository>();
        videos.Setup(repository => repository.AddAsync(It.IsAny<Video>())).ReturnsAsync((Video video) => { video.Id = 1; return video; });
        videos.Setup(repository => repository.UpdateAsync(It.IsAny<Video>())).ReturnsAsync((Video video) => video);
        return new DownloadService(settings, videos.Object, new Mock<ILoggerService>().Object, null, runner, null);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }
}
