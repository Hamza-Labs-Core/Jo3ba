using System;
using System.IO;
using System.Linq;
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
/// "Advanced yt-dlp options" of a download profile that act on one video (ST2, DL6), a profile's own subtitle format
/// list (DL15), and where the download archive is (DL32).
/// </summary>
public sealed class ProfileAdvancedOptionsTests : IDisposable
{
    private const string Archive = "--download-archive";
    private static readonly string[] Switches =
    [
        "--video-multistreams", "--prefer-free-formats", "--allow-unplayable-formats", "--no-clean-info-json", "--hls-split-discontinuity"
    ];

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "AdvancedOptions", Guid.NewGuid().ToString("N"));
    private readonly FakeYtDlpRunner _runner;
    private FakeMediaProbe _probe = FakeMediaProbe.Answering(null);
    private Video? _saved;

    public ProfileAdvancedOptionsTests()
    {
        Directory.CreateDirectory(_folder);
        _runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, _) =>
            {
                var file = Path.Combine(_folder, "Video.webm");
                File.WriteAllBytes(file, new byte[16]);
                return Task.FromResult(new RunResult<string>(true, [], file));
            }
        };
    }

    public void Dispose() => Directory.Delete(_folder, true);

    internal static DownloadProfile Everything() => new()
    {
        Name = "Everything",
        SubtitleMode = ProfileSubtitleMode.Custom,
        SubtitleLanguages = "en",
        SubtitleFormatList = "srt/vtt/best",
        BreakOnExisting = true,
        BreakOnReject = true,
        SkipPlaylistAfterErrors = 3,
        WritePlaylistMetafiles = true,
        ThrottledRate = "100K",
        VideoMultistreams = true,
        PreferFreeFormats = true,
        AllowUnplayableFormats = true,
        KeepFullInfoJson = true,
        HlsSplitDiscontinuity = true,
        ForceWriteArchive = true,
        ExtractorArguments = "youtube:skip=dash,hls;player_client=android\nyoutubetab:skip=webpage",
        ThumbnailPlacement = CompanionPlacement.SubFolder,
        DescriptionPlacement = CompanionPlacement.DeleteAfterDownload,
        InfoJsonPlacement = CompanionPlacement.NextToVideo,
        SubtitlePlacement = CompanionPlacement.SubFolder
    };

    /// <summary>The new fields of a profile, so a copy, an import or a saved one can be compared.</summary>
    internal static object NewFields(DownloadProfile p) => new
    {
        p.SubtitleFormatList,
        p.BreakOnExisting,
        p.BreakOnReject,
        p.SkipPlaylistAfterErrors,
        p.WritePlaylistMetafiles,
        p.ThrottledRate,
        p.VideoMultistreams,
        p.PreferFreeFormats,
        p.AllowUnplayableFormats,
        p.KeepFullInfoJson,
        p.HlsSplitDiscontinuity,
        p.ForceWriteArchive,
        p.ExtractorArguments,
        p.ThumbnailPlacement,
        p.DescriptionPlacement,
        p.InfoJsonPlacement,
        p.SubtitlePlacement,
        p.OnlyCustomArguments
    };

    [Fact]
    public async Task AProfilesOptions_ShouldReachTheDownload_AndThoseOfTheFormatsItsDetailsToo()
    {
        var item = Item();
        var options = await DownloadAsync(Everything(), item: item);

        YtDlpArgs.Values(options, "--throttled-rate").Should().Equal("100K");
        foreach (var option in Switches)
            YtDlpArgs.Count(options, option).Should().Be(1, option);
        YtDlpArgs.Values(options, "--sub-format").Should().Equal("srt/vtt/best");
        // Those that act on a whole list do nothing in a run for one video, so they are not passed there
        foreach (var option in new[] { "--break-on-existing", "--break-on-reject", "--skip-playlist-after-errors", "--write-playlist-metafiles", "--force-write-archive" })
            YtDlpArgs.Count(options, option).Should().Be(0, option);
        item.SkipListAfterErrors.Should().Be(3);

        var fetch = _runner.FetchCalls.First().Options!;
        string[] extractorArguments = ["youtube:skip=dash,hls;player_client=android", "youtubetab:skip=webpage"];
        YtDlpArgs.Values(options, "--extractor-args").Should().Equal(extractorArguments);
        YtDlpArgs.Values(fetch, "--extractor-args").Should().Equal(extractorArguments);
        YtDlpArgs.Count(fetch, "--allow-unplayable-formats").Should().Be(1);
        YtDlpArgs.Count(fetch, "--hls-split-discontinuity").Should().Be(1);
    }

    [Fact]
    public async Task APlainProfile_ShouldPassNone()
    {
        var options = await DownloadAsync(new DownloadProfile { Name = "Plain" });

        YtDlpArgs.Values(options, "--throttled-rate").Should().BeEmpty();
        foreach (var option in Switches)
            YtDlpArgs.Count(options, option).Should().Be(0, option);
    }

    [Fact]
    public async Task ExtraArguments_ShouldWinOverTheOptions()
    {
        var profile = Everything();
        profile.CustomArguments = "--throttled-rate 50K --no-prefer-free-formats";

        var options = await DownloadAsync(profile);

        YtDlpArgs.Values(options, "--throttled-rate").Should().Equal("50K");
        YtDlpArgs.Count(options, "--prefer-free-formats").Should().Be(0);
    }

    [Theory]
    [InlineData("100K", null, true)]
    [InlineData("1.5M", 1, true)]
    [InlineData("", 1000, true)]
    [InlineData("fast", null, false)]
    [InlineData("100K --exec x", null, false)]
    [InlineData(null, 0, false)]
    [InlineData(null, 1001, false)]
    public void Validate_ShouldCheckTheRateAndTheErrors(string? rate, int? errors, bool valid)
    {
        var profile = new DownloadProfile { Name = "P", ThrottledRate = rate, SkipPlaylistAfterErrors = errors };

        (ProfileValidator.Validate(profile) == null).Should().Be(valid);
    }

    [Theory]
    [InlineData("srt/vtt/best", true)]
    [InlineData("", true)]
    [InlineData("srt --exec x", false)]
    [InlineData("srt//vtt", false)]
    public void Validate_ShouldCheckTheSubtitleFormatList(string list, bool valid) =>
        (ProfileValidator.Validate(new DownloadProfile { Name = "P", SubtitleFormatList = list }) == null).Should().Be(valid);

    [Fact]
    public void Clone_ShouldCopyEveryOption() =>
        NewFields(Everything().Clone("Copy")).Should().BeEquivalentTo(NewFields(Everything()));

    [Theory]
    [InlineData("youtube:player_client=tv", true)]
    [InlineData("youtube:a=1\r\n\r\nyoutubepot-bgutilhttp:base_url=http://127.0.0.1:4416", true)]
    [InlineData("player_client=tv", false)]
    [InlineData("youtube:", false)]
    [InlineData("you tube:a=1", false)]
    [InlineData("youtube:a=\"b\"", false)]
    public void Validate_ShouldCheckTheExtractorArguments(string arguments, bool valid) =>
        (ProfileValidator.Validate(new DownloadProfile { Name = "P", ExtractorArguments = arguments }) == null).Should().Be(valid);

    [Fact]
    public async Task OnlyTheseOptions_ShouldReplaceEverythingButWhatFindsTheFile()
    {
        var profile = Everything();
        profile.OnlyCustomArguments = true;
        profile.CustomArguments = "-f 18 --no-mtime";
        profile.EmbedThumbnail = profile.EmbedMetadata = profile.SplitChapters = profile.KeepVideo = true;
        profile.OutputTemplate = "%(id)s.%(ext)s";
        var settings = ArchiveSettings(ArchivePlace.BesideVideos);
        settings.Bandwidth.LimitEnabled = true;
        settings.Download.CookiesFromBrowser = "firefox";
        settings.Download.ConcurrentFragments = 4;
        settings.Proxy = new ProxySettings { IsEnabled = true, ProxyType = ProxyType.Socks5, Host = "proxy.invalid", Port = 1080 };
        settings.Network.Retries = 7;

        var options = await DownloadAsync(profile, settings,
            new DownloadItem { Url = "https://example.org/video", VpnRoute = VpnRoutes.Direct, SpeedLimitKbps = 300 });

        YtDlpArgs.Values(options, "-f", "--format").Should().Equal("18");
        YtDlpArgs.Count(options, "--no-mtime").Should().Be(1);
        YtDlpArgs.Values(options, "-o", "--output").Should().Equal(Path.Combine(_folder, "%(id)s.%(ext)s"));
        YtDlpArgs.Values(options, "--proxy").Should().Equal(["socks5://proxy.invalid:1080"], "a download never leaves the proxy silently");
        foreach (var option in new[]
        {
            "--limit-rate", "-r", "--cookies-from-browser", "-N", "--concurrent-fragments", "-R", "--retries", "--write-thumbnail",
            "--write-info-json", "--write-description", "--embed-thumbnail", "--embed-metadata", "--add-metadata", "--write-subs",
            "--sub-langs", "--split-chapters", "--keep-video", "--extractor-args", "--throttled-rate", Archive
        }.Concat(Switches))
            YtDlpArgs.Count(options, option).Should().Be(0, option);
        _saved!.Status.Should().Be(MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete);
        _saved.FilePath.Should().Be(Path.Combine(_folder, "Video.webm"));
    }

    // ===== DL32: where the archive is =====

    [Fact]
    public async Task ArchiveBesideVideos_ShouldBeInTheFolderTheVideoGoesTo()
    {
        var channelFolder = Path.Combine(_folder, "Channel");

        var options = await DownloadAsync(null, ArchiveSettings(ArchivePlace.BesideVideos), channelFolder: channelFolder);

        YtDlpArgs.Values(options, Archive).Should().Equal(Path.Combine(channelFolder, "ytdl-archive.txt"));
    }

    [Theory]
    [InlineData(ArchivePlace.OneFile, false)]
    [InlineData(ArchivePlace.OneFile, true)]
    [InlineData(ArchivePlace.BesideVideos, false)]
    [InlineData(ArchivePlace.BesideVideos, true)]
    public async Task ADownloadOutsideTheLibrary_ShouldUseTheArchiveOnlyWhenAsked(ArchivePlace place, bool asked)
    {
        var settings = ArchiveSettings(place);
        settings.Download.ArchiveOutsideLibrary = asked;
        var save = Path.Combine(_folder, "Saved");
        var item = new DownloadItem { Url = "https://example.org/video", VpnRoute = VpnRoutes.Direct, SkipLibrary = true, SaveFolder = save };

        var options = await DownloadAsync(null, settings, item);

        YtDlpArgs.Values(options, Archive).Should().Equal(!asked ? [] : place == ArchivePlace.OneFile
            ? [settings.Download.DownloadArchivePath!]
            : [Path.Combine(save, "ytdl-archive.txt")]);
    }

    [Fact]
    public async Task ADownloadTheArchiveSkipped_ShouldSayThatNothingWasDownloaded()
    {
        _runner.DownloadHandler = (_, _, _, _, _) => Task.FromResult(new RunResult<string>(true, [], string.Empty));
        var settings = ArchiveSettings(ArchivePlace.OneFile);
        settings.Download.ArchiveOutsideLibrary = true;
        var item = new DownloadItem { Url = "https://example.org/video", VpnRoute = VpnRoutes.Direct, SkipLibrary = true, SaveFolder = _folder };

        await DownloadAsync(null, settings, item);

        item.ProgressInfo.Should().Be("Complete: already in the download archive, nothing was downloaded");
    }

    [Theory]
    [InlineData(ArchivePlace.BesideVideos)]
    [InlineData(ArchivePlace.OneFile)]
    public async Task AnArchiveInAFolderWithVariableCharacters_ShouldStayInThatFolder(ArchivePlace place)
    {
        var folder = Path.Combine(_folder, "A$$AP it's 100%% $$");
        var settings = ArchiveSettings(place);
        settings.Download.DownloadArchivePath = Path.Combine(folder, "one.txt");

        var options = await DownloadAsync(null, settings, channelFolder: folder);

        // On Windows yt-dlp reads "$$" as "$" and "%%" as "%", but not after a single quote without a second
        var given = OperatingSystem.IsWindows() ? "A$$$$AP it's 100%% $$" : "A$$AP it's 100%% $$";
        YtDlpArgs.Values(options, Archive).Should().Equal(Path.Combine(_folder, given, place == ArchivePlace.OneFile ? "one.txt" : "ytdl-archive.txt"));
        DownloadArchive.EscapePath("100%% $$").Should().Be(OperatingSystem.IsWindows() ? "100%%%% $$$$" : "100%% $$");
    }

    // ===== Formats yt-dlp does not merge =====

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task UnmergedFormats_ShouldSaveTheFileWithThePictureAsTheVideo(bool named, bool probed)
    {
        var (picture, sound) = (Path.Combine(_folder, "Video.f137.mp4"), Path.Combine(_folder, "Video.f140.m4a"));
        _runner.FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
        {
            ID = "abc",
            Title = "Video",
            Formats = [new FormatData { FormatId = "137", VideoCodec = "avc1" }, new FormatData { FormatId = "140", VideoCodec = "none" }]
        }));
        _runner.DownloadHandler = (_, _, output, _, _) =>
        {
            foreach (var file in new[] { picture, sound })
            {
                File.WriteAllBytes(file, new byte[16]);
                if (named)
                    output!.Report($"[download] Destination: {file}");
            }

            return Task.FromResult(new RunResult<string>(true, [], Path.Combine(_folder, "Video.mkv")));
        };
        _probe = new FakeMediaProbe((path, _) => Task.FromResult(!probed ? null : new MediaProbeDetail([FakeMediaProbe.Stream(path == picture ? "video" : "audio", 5)], 5, [])));

        await DownloadAsync(new DownloadProfile { Name = "Unplayable", AllowUnplayableFormats = true });

        _saved!.FilePath.Should().Be(picture);
    }

    [Fact]
    public void PathBeside_ShouldStayAboveFolderTemplates()
    {
        DownloadArchive.PathBeside(Path.Combine(_folder, "%(uploader)s", "%(title)s.%(ext)s")).Should().Be(Path.Combine(_folder, "ytdl-archive.txt"));
        DownloadArchive.PathBeside("%(title)s.%(ext)s").Should().BeNull();
    }

    private AppSettings ArchiveSettings(ArchivePlace place)
    {
        var settings = new AppSettings { DownloadFolder = _folder };
        settings.Download.UseDownloadArchive = true;
        settings.Download.ArchivePlace = place;
        settings.Download.DownloadArchivePath = Path.Combine(_folder, "one.txt");
        return settings;
    }

    private static DownloadItem Item() => new() { Url = "https://www.youtube.com/watch?v=abc", VpnRoute = VpnRoutes.Direct };

    private async Task<OptionSet> DownloadAsync(DownloadProfile? profile, AppSettings? settings = null, DownloadItem? item = null, string? channelFolder = null)
    {
        settings ??= new AppSettings { DownloadFolder = _folder };
        settings.Download.DownloadDubs = false;
        item ??= Item();
        var repository = new Mock<IVideoRepository>();
        repository.Setup(r => r.GetByUrlAsync(It.IsAny<string>())).ReturnsAsync(() => new Video
        {
            Id = 1,
            Url = item.Url,
            Title = "Video",
            ChannelId = channelFolder == null ? null : 5,
            Channel = channelFolder == null ? null : new Channel { Id = 5, Url = "c", Name = "Channel", DownloadFolder = channelFolder }
        });
        repository.Setup(r => r.AddAsync(It.IsAny<Video>())).ReturnsAsync((Video v) => v);
        repository.Setup(r => r.UpdateAsync(It.IsAny<Video>())).ReturnsAsync((Video v) => _saved = v);
        var service = new DownloadService(settings, repository.Object, new TestLoggerService(), null, _runner)
        {
            CompletionVerifier = new CompletedDownloadVerifier(_probe)
        };
        await service.DownloadVideoAsync(item, profile);
        return _runner.DownloadCalls.Single().Options!;
    }
}
