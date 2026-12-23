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
/// Downloads save the companion files Tartube saves: info.json, description, thumbnail, subtitles,
/// plus each dubbed audio track as its own file.
/// </summary>
public sealed class DownloadCompanionFilesTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "Companions", Guid.NewGuid().ToString("N"));

    public DownloadCompanionFilesTests() => Directory.CreateDirectory(_folder);

    [Fact]
    public async Task Download_ShouldSaveTartubeStyleCompanionFilesByDefault()
    {
        var runner = new FakeYtDlpRunner { DownloadHandler = SucceedWithFile("Video.webm") };

        await CreateService(new AppSettings { DownloadFolder = _folder }, runner).DownloadVideoAsync(Item());

        var options = runner.DownloadCalls.First().Options!;
        options.WriteInfoJson.Should().BeTrue();
        options.WriteDescription.Should().BeTrue();
        options.WriteThumbnail.Should().BeTrue();
        options.ConvertThumbnails.Should().Be("jpg", "Tartube's thumbnails are .jpg");
        options.WriteSubs.Should().BeTrue();
        options.SubLangs.Should().Be("all,-live_chat", "every creator-made subtitle, never live chat");
        options.WriteAutoSubs.Should().BeFalse("auto-generated subtitles are not saved");
    }

    [Fact]
    public async Task Download_WithProxyAndSpeedLimitInSettings_ShouldPassThemToYtDlp()
    {
        var settings = new AppSettings { DownloadFolder = _folder };
        settings.Proxy = new ProxySettings { IsEnabled = true, ProxyType = ProxyType.Socks5, Host = "proxy.invalid", Port = 1080 };
        settings.Bandwidth.LimitEnabled = true;
        settings.Bandwidth.LimitKbps = 2048;
        var runner = new FakeYtDlpRunner { DownloadHandler = SucceedWithFile("Video.webm") };

        await CreateService(settings, runner).DownloadVideoAsync(Item());

        var options = runner.DownloadCalls.First().Options!;
        options.Proxy.Should().Be("socks5://proxy.invalid:1080");
        options.ToString().Should().Contain("--limit-rate \"2048K\"");
    }

    [Fact]
    public async Task Download_WithASpeedLimitForAllDownloads_ShouldGetItsShare()
    {
        var settings = new AppSettings { DownloadFolder = _folder, MaxConcurrentDownloads = 4 };
        settings.Bandwidth.LimitEnabled = true;
        settings.Bandwidth.LimitKbps = 2048;
        settings.Bandwidth.LimitIsForAllDownloads = true;
        var runner = new FakeYtDlpRunner { DownloadHandler = SucceedWithFile("Video.webm") };

        await CreateService(settings, runner).DownloadVideoAsync(Item());

        runner.DownloadCalls.First().Options!.ToString().Should().Contain("--limit-rate \"512K\"");
    }

    [Fact]
    public async Task Download_WithAnUnfinishedProxy_ShouldNotUseIt()
    {
        var settings = new AppSettings { DownloadFolder = _folder };
        settings.Proxy = new ProxySettings { IsEnabled = true, ProxyType = ProxyType.Http };
        var runner = new FakeYtDlpRunner { DownloadHandler = SucceedWithFile("Video.webm") };

        await CreateService(settings, runner).DownloadVideoAsync(Item());

        runner.DownloadCalls.First().Options!.Proxy.Should().BeNullOrEmpty();
    }

    [Fact]
    public async Task Download_WithCompanionFilesTurnedOff_ShouldSaveOnlyTheVideo()
    {
        var settings = new AppSettings { DownloadFolder = _folder };
        settings.Download.WriteInfoJson = false;
        settings.Download.WriteDescription = false;
        settings.Download.WriteThumbnail = false;
        settings.Subtitle.AutoDownload = false;
        var runner = new FakeYtDlpRunner { DownloadHandler = SucceedWithFile("Video.webm") };

        await CreateService(settings, runner).DownloadVideoAsync(Item());

        var options = runner.DownloadCalls.First().Options!;
        options.WriteInfoJson.Should().BeFalse();
        options.WriteDescription.Should().BeFalse();
        options.WriteThumbnail.Should().BeFalse();
        options.WriteSubs.Should().BeFalse();
    }

    [Fact]
    public async Task Download_WithSubtitleLanguagesInSettings_ShouldUseThoseLanguages()
    {
        var settings = new AppSettings { DownloadFolder = _folder };
        settings.Subtitle.AutoDownload = true;
        settings.Subtitle.DownloadAllLanguages = false;
        settings.Subtitle.PreferredLanguages = ["ar", "en"];
        var runner = new FakeYtDlpRunner { DownloadHandler = SucceedWithFile("Video.webm") };

        await CreateService(settings, runner).DownloadVideoAsync(Item());

        var options = runner.DownloadCalls.First().Options!;
        options.WriteSubs.Should().BeTrue();
        options.SubLangs.Should().Be("ar,en");
    }

    [Fact]
    public async Task Download_WithNamesAndFoldersOfTheirOwn_RecordsWhereYtDlpSavedTheFiles()
    {
        var settings = new AppSettings { DownloadFolder = _folder };
        settings.Download.DownloadDubs = false;
        settings.Download.FileNames = new FileNameRules
        {
            ExactTypeNames = true,
            TypeTemplates = new() { ["thumbnail"] = "%(id)s.%(ext)s" },
            TypeFolders = new() { ["thumbnail"] = "art", ["infojson"] = "meta", ["temp"] = "unfinished" }
        };
        var art = Path.Combine(_folder, "art", "abc.jpg");
        var meta = Path.Combine(_folder, "meta", "Video.info.json");
        string? ran = null;
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (url, progress, output, ct, options) =>
            {
                ran = options!.ToString();
                foreach (var file in new[] { art, meta })
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    File.WriteAllText(file, "{}");
                }
                output!.Report($"[info] Writing video metadata as JSON to: {meta}");
                output.Report($"[MoveFiles] Moving file \"{Path.Combine(_folder, "Video.jpg")}\" to \"{art}\"");
                return SucceedWithFile("Video.webm")(url, progress, output, ct, options);
            }
        };
        Video? saved = null;
        var service = CreateService(settings, runner, video => saved = video);

        (await service.DownloadVideoAsync(Item())).Should().BeTrue();

        ran.Should().Contain("thumbnail:" + Path.Combine(_folder, "art", "%(id)s.%(ext)s"))
            .And.Contain("home:" + _folder).And.Contain("temp:" + Path.Combine(_folder, "unfinished"));
        saved!.SeparateFiles.Should().Be(string.Join('\n', meta, art));
        saved.ThumbnailFilePath.Should().Be(art);
        saved.InfoJsonPath.Should().Be(meta);
    }

    private async Task<OptionSet> MainOptionsAsync(AppSettings settings, DownloadProfile? profile)
    {
        settings.Download.DownloadDubs = false;
        var runner = new FakeYtDlpRunner { DownloadHandler = SucceedWithFile("Video.webm") };
        await CreateService(settings, runner).DownloadVideoAsync(Item(), profile);
        return runner.DownloadCalls.First().Options!;
    }

    private static DownloadProfile Profile(ProfileSubtitleMode mode) => new() { Name = "Subtitle profile", SubtitleMode = mode };

    [Fact]
    public async Task ProfileWithSettingsMode_ShouldUseTheSubtitleSettings()
    {
        var settings = new AppSettings { DownloadFolder = _folder };
        settings.Subtitle.DownloadAllLanguages = false;
        settings.Subtitle.PreferredLanguages = ["en", "ar"];
        settings.Subtitle.Format = SubtitleFormat.SRT;

        var options = await MainOptionsAsync(settings, Profile(ProfileSubtitleMode.Settings));

        options.WriteSubs.Should().BeTrue();
        options.SubLangs.Should().Be("en,ar");
        options.SubFormat.Should().Be("srt/best");
    }

    [Fact]
    public async Task ProfileWithNoSubtitles_ShouldSaveNoneWhileSettingsSaveThem()
    {
        var settings = new AppSettings { DownloadFolder = _folder };
        settings.Subtitle.AutoDownload.Should().BeTrue();

        var profile = Profile(ProfileSubtitleMode.None);
        profile.EmbedSubtitles = true;
        var options = await MainOptionsAsync(settings, profile);

        options.WriteSubs.Should().BeFalse();
        options.SubLangs.Should().BeNull();
        options.EmbedSubs.Should().BeFalse();
    }

    [Fact]
    public async Task ProfileWithCustomLanguages_ShouldUseThemAndTheirFormat()
    {
        var settings = new AppSettings { DownloadFolder = _folder };
        settings.Subtitle.AutoDownload = false;
        var profile = Profile(ProfileSubtitleMode.Custom);
        profile.SubtitleLanguages = "es";
        profile.SubtitleFormat = SubtitleFormat.VTT;
        profile.IncludeAutoGeneratedSubtitles = false;
        profile.EmbedSubtitles = true;

        var options = await MainOptionsAsync(settings, profile);

        options.WriteSubs.Should().BeTrue("the profile saves subtitles though Settings does not");
        options.SubLangs.Should().Be("es");
        options.SubFormat.Should().Be("vtt/best");
        options.WriteAutoSubs.Should().BeFalse();
        options.EmbedSubs.Should().BeTrue();
    }

    [Fact]
    public async Task ProfileWithCustomAllLanguages_ShouldNeverSaveLiveChat()
    {
        var profile = Profile(ProfileSubtitleMode.Custom);
        profile.DownloadAllSubtitles = true;
        profile.IncludeAutoGeneratedSubtitles = true;

        var options = await MainOptionsAsync(new AppSettings { DownloadFolder = _folder }, profile);

        options.SubLangs.Should().Be("all,-live_chat");
        options.WriteAutoSubs.Should().BeTrue();
        options.SubFormat.Should().BeNull("Best keeps what the site gives");
    }

    [Fact]
    public async Task ProfileWithSettingsMode_ShouldIgnoreItsOldSubtitleFields()
    {
        var settings = new AppSettings { DownloadFolder = _folder };
        var profile = Profile(ProfileSubtitleMode.Settings);
        profile.SubtitleLanguages = "fr";
        profile.EmbedSubtitles = true;

        var options = await MainOptionsAsync(settings, profile);

        options.SubLangs.Should().Be("all,-live_chat");
        options.EmbedSubs.Should().BeFalse();
    }

    [Fact]
    public async Task Download_WithDubbedTracks_ShouldSaveEachDubAsItsOwnAudioFile()
    {
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
            {
                Title = "Video",
                Formats =
                [
                    Audio("251", "en", "English original, medium"),
                    Audio("251-1", "es", "Spanish dubbed, medium"),
                    Audio("140-2", "fr", "French dubbed-auto, low"),
                    Audio("251-3", "es", "Spanish dubbed, low"),
                    new FormatData { FormatId = "399", VideoCodec = "av01", AudioCodec = "none", Language = "en" }
                ]
            })),
            DownloadHandler = SucceedWithFile("Video.webm")
        };

        (await CreateService(new AppSettings { DownloadFolder = _folder }, runner).DownloadVideoAsync(Item())).Should().BeTrue();

        var dubs = runner.DownloadCalls.Skip(1).Select(call => call.Options!).ToList();
        dubs.Select(options => options.Format).Should().Equal("ba[language=es]", "ba[language=fr]");
        dubs.Select(options => options.Output).Should().Equal(
            Path.Combine(_folder, "Video.es.%(ext)s"),
            Path.Combine(_folder, "Video.fr.%(ext)s"));
        dubs.Should().OnlyContain(options => options.WriteInfoJson != true && options.WriteSubs != true,
            "companion files belong to the video, not to each dub");
    }

    [Fact]
    public async Task Download_WithAProfileThatUsesOnlyItsOwnOptions_ShouldNotAddTheDubs()
    {
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
            {
                Title = "Video",
                Formats = [Audio("251", "en", "English original"), Audio("251-1", "es", "Spanish dubbed")]
            })),
            DownloadHandler = SucceedWithFile("Video.webm")
        };
        var profile = new DownloadProfile { Name = "Own", CustomArguments = "-f 18", OnlyCustomArguments = true };

        await CreateService(new AppSettings { DownloadFolder = _folder }, runner).DownloadVideoAsync(Item(), profile);

        runner.DownloadCalls.Should().ContainSingle();
    }

    [Fact]
    public async Task Download_WithDubsTurnedOff_ShouldDownloadOnlyTheVideo()
    {
        var settings = new AppSettings { DownloadFolder = _folder };
        settings.Download.DownloadDubs = false;
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
            {
                Title = "Video",
                Formats = [Audio("251", "en", "English original"), Audio("251-1", "es", "Spanish dubbed")]
            })),
            DownloadHandler = SucceedWithFile("Video.webm")
        };

        await CreateService(settings, runner).DownloadVideoAsync(Item());

        runner.DownloadCalls.Should().ContainSingle();
    }

    [Fact]
    public async Task FailedDub_ShouldNotFailTheVideo()
    {
        var calls = 0;
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
            {
                Title = "Video",
                Formats = [Audio("251", "en", "English original"), Audio("251-1", "es", "Spanish dubbed")]
            })),
            DownloadHandler = (url, progress, output, ct, options) => Interlocked.Increment(ref calls) == 1
                ? SucceedWithFile("Video.webm")(url, progress, output, ct, options)
                : Task.FromResult(new RunResult<string>(false, ["ERROR: Requested format is not available"], null!))
        };

        (await CreateService(new AppSettings { DownloadFolder = _folder }, runner).DownloadVideoAsync(Item())).Should().BeTrue();
    }

    [Theory]
    [InlineData(new[] { "en|English original, medium", "es|Spanish dubbed", "es|Spanish dubbed, low", "de|German dubbed-auto" }, new[] { "de", "es" })]
    [InlineData(new[] { "en|English, medium", "es|Spanish, low" }, new string[0])]
    [InlineData(new[] { "ar|Arabic original" }, new string[0])]
    public void FindDubLanguages_ShouldListEveryAudioLanguageOtherThanTheOriginal(string[] tracks, string[] expected)
    {
        var formats = tracks.Select((track, index) =>
        {
            var parts = track.Split('|');
            return Audio(index.ToString(), parts[0], parts[1]);
        });

        DownloadService.FindDubLanguages(formats).Should().Equal(expected);
    }

    [Fact]
    public void DubOptions_ShouldKeepTheRouteAndCookiesOfTheMainDownload()
    {
        var main = new OptionSet { Proxy = "socks5h://127.0.0.1:18120", IgnoreConfig = true, CookiesFromBrowser = "brave" };

        var dub = DownloadService.BuildDubOptions(main, "es", "Video.es.%(ext)s");

        dub.Proxy.Should().Be(main.Proxy);
        dub.IgnoreConfig.Should().BeTrue();
        dub.CookiesFromBrowser.Should().Be("brave");
        dub.Format.Should().Be("ba[language=es]");
    }

    private static FormatData Audio(string id, string language, string note) =>
        new() { FormatId = id, VideoCodec = "none", AudioCodec = "opus", Language = language, FormatNote = note };

    private Func<string, IProgress<DownloadProgress>?, IProgress<string>?, CancellationToken, OptionSet?, Task<RunResult<string>>> SucceedWithFile(string name) =>
        (_, _, _, _, _) =>
        {
            var path = Path.Combine(_folder, name);
            File.WriteAllBytes(path, new byte[16]);
            return Task.FromResult(new RunResult<string>(true, [], path));
        };

    private static DownloadItem Item() => new() { Url = "https://www.youtube.com/watch?v=abc", VpnRoute = VpnRoutes.Direct };

    private static DownloadService CreateService(AppSettings settings, FakeYtDlpRunner runner, Action<Video>? saved = null)
    {
        var videos = new Mock<IVideoRepository>();
        videos.Setup(repository => repository.AddAsync(It.IsAny<Video>())).ReturnsAsync((Video video) => { video.Id = 1; return video; });
        videos.Setup(repository => repository.UpdateAsync(It.IsAny<Video>())).ReturnsAsync((Video video) => { saved?.Invoke(video); return video; });
        return new DownloadService(settings, videos.Object, new Mock<ILoggerService>().Object, null, runner, null);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }
}
