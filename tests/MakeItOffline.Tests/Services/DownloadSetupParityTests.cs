using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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
/// Tartube's download setup that Jo3ba lacked: youtube-dl as downloader (DL24), no overwriting and the file time (DL48),
/// internet shortcuts (DL50), other logins, .netrc and yt-dlp's own config file (DL51), the JavaScript runtime (DL57).
/// </summary>
public sealed class DownloadSetupParityTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "DownloadSetup", Guid.NewGuid().ToString("N"));
    private readonly List<string> _loginFiles = [];

    public DownloadSetupParityTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        foreach (var file in _loginFiles)
            LoginConfigFiles.Delete(file);
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }

    // ===== DL24: youtube-dl, yt-dlc and other forks =====

    [Theory]
    [InlineData("youtube-dl")]
    [InlineData("youtube-dl.exe")]
    [InlineData("/usr/bin/youtube-dl")]
    [InlineData(@"C:\Tools\youtube_dl.exe")]
    [InlineData("yt-dlc")]
    [InlineData("YT-DLC.EXE")]
    [InlineData("youtube-dlc")]
    public void DownloaderChoice_ShouldKnowYoutubeDlAndSayWhatItLacks(string program)
    {
        DownloaderChoice.IsYoutubeDl(program).Should().BeTrue();
        DownloaderChoice.Note(program).Should().StartWith(DownloaderChoice.Name(program)).And.Contain("SponsorBlock");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("yt-dlp")]
    [InlineData("yt-dlp.exe")]
    [InlineData("yt-dlp_x86.exe")]
    [InlineData("/home/me/bin/yt-dlp_linux")]
    [InlineData("python -m yt_dlp")]
    [InlineData("/opt/tools/ytdlp-nightly")]
    public void DownloaderChoice_ShouldTakeAnyNameWithYtDlpAsYtDlp(string? program)
    {
        DownloaderChoice.IsYoutubeDl(program).Should().BeFalse();
        DownloaderChoice.Name(program).Should().Be("yt-dlp");
        DownloaderChoice.Note(program).Should().BeNull();
    }

    [Theory]
    [InlineData("my-fork", "my-fork")]
    [InlineData(@"C:\yt-dlp\youtube-dlx.exe", "youtube-dlx")]
    [InlineData("/opt/hypervideo", "hypervideo")]
    public void DownloaderChoice_ShouldTakeAnotherForkByItsName_AndFilterItUnlessTurnedOff(string program, string name)
    {
        var settings = new AppSettings { YtDlpPath = program };

        DownloaderChoice.Name(program).Should().Be(name);
        DownloaderChoice.IsFiltered(settings).Should().BeTrue("the filter is on at first, as in Tartube");
        new SettingsValidator(_ => true, _ => true).Validate(settings).Should().ContainSingle(p => p.Field == SettingsFields.YtDlpPath)
            .Which.Should().Match<SettingsProblem>(p => !p.IsError && p.Message.StartsWith(name) && p.Message.Contains("Leave out yt-dlp's own options"));

        settings.FilterYtDlpOptions = false;
        DownloaderChoice.IsFiltered(settings).Should().BeFalse();
        new SettingsValidator(_ => true, _ => true).Validate(settings).Should().NotContain(p => p.Field == SettingsFields.YtDlpPath);

        SettingsDefaults.Reset(settings, SettingsSection.Tools);
        settings.FilterYtDlpOptions.Should().BeTrue();
    }

    [Theory]
    [InlineData(@"C:\tools\yt-dlp\main.exe", "yt-dlp")]
    [InlineData("/opt/yt-dlp-nightly/run.sh", "yt-dlp")]
    [InlineData("/opt/yt-dlp/youtube-dl", "youtube-dl")]
    [InlineData("/opt/yt-dlp/other/run.sh", "run")]
    public void DownloaderChoice_ShouldAlsoKnowYtDlpByItsFolder(string program, string name) =>
        DownloaderChoice.Name(program).Should().Be(name);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Clip_WithAnotherFork_ShouldRunOnlyWhenTheFilterIsOff(bool filter)
    {
        var settings = Settings();
        settings.YtDlpPath = "my-fork";
        settings.FilterYtDlpOptions = filter;
        var runner = new FakeYtDlpRunner { DownloadHandler = SucceedWithFiles("Video.webm") };
        var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=abc", VpnRoute = VpnRoutes.Direct, DownloadSections = "*0:10-0:20" };

        await CreateService(settings, runner).DownloadVideoAsync(item, null);

        runner.DownloadCalls.Count.Should().Be(filter ? 0 : 1);
        (item.ErrorMessage?.StartsWith("my-fork cannot download a part") == true).Should().Be(filter);
    }

    [Theory]
    [InlineData("[ffmpeg] Merging formats into \"{0}\"")]
    [InlineData("[ffmpeg] Destination: {0}")]
    [InlineData("[ffmpeg] Converting video from mkv to mp4, Destination: {0}")]
    [InlineData("[download] {0} has already been downloaded and merged")]
    public async Task Download_WithYoutubeDlChosen_ShouldFindTheFileInItsOutput(string line)
    {
        var settings = Settings();
        settings.YtDlpPath = "youtube-dl";
        var file = Path.Combine(_folder, "Video.mp4");
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, output, _, _) =>
            {
                File.WriteAllBytes(file, new byte[16]);
                // An older, unrelated file must not be taken for the download
                File.WriteAllBytes(Path.Combine(_folder, "Another.mp4"), new byte[32]);
                output!.Report(string.Format(line, file));
                return Task.FromResult(new RunResult<string>(true, [], string.Empty));
            }
        };
        var item = Item();

        var result = await CreateService(settings, runner).DownloadVideoAsync(item, null);

        result.Should().BeTrue(item.ErrorMessage);
        item.FilePath.Should().Be(file);
    }

    [Fact]
    public async Task Clip_WithYoutubeDlChosen_ShouldFailWithoutDownloadingTheWholeVideo()
    {
        var settings = Settings();
        settings.YtDlpPath = "youtube-dl";
        var runner = new FakeYtDlpRunner { DownloadHandler = SucceedWithFiles("Video.webm") };
        var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=abc", VpnRoute = VpnRoutes.Direct, DownloadSections = "*0:10-0:20" };

        var result = await CreateService(settings, runner).DownloadVideoAsync(item, null);

        result.Should().BeFalse();
        runner.DownloadCalls.Should().BeEmpty();
        item.Status.Should().Be(UiDownloadStatus.Failed);
        item.ErrorMessage.Should().Contain("yt-dlp");
    }

    [Fact]
    public void Validator_ShouldWarnAboutYoutubeDl()
    {
        var settings = new AppSettings { YtDlpPath = "youtube-dl" };

        new SettingsValidator(_ => false, _ => false).Validate(settings).Should().Contain(p => p.Field == SettingsFields.YtDlpPath);
    }

    // ===== DL48: never overwrite, and the file's time =====

    [Fact]
    public async Task ByDefault_ShouldNotAddFileRulesOrShortcuts()
    {
        var options = await DownloadOptionsAsync(Settings());

        options.ToString().Should().NotContain("--no-overwrites").And.NotContain("--no-mtime").And.NotContain("-link");
    }

    [Fact]
    public async Task NoOverwrites_ShouldComeAfterForceOverwritesSoItWins()
    {
        var settings = Settings();
        settings.Download.NoOverwrites = true;

        var text = (await DownloadOptionsAsync(settings)).ToString();

        text.Should().Contain("--no-overwrites");
        var force = text.IndexOf("--force-overwrites", StringComparison.Ordinal);
        if (force >= 0)
            text.IndexOf("--no-overwrites", StringComparison.Ordinal).Should().BeGreaterThan(force);
    }

    [Fact]
    public async Task ServerFileTimeOff_ShouldAddNoMtime()
    {
        var settings = Settings();
        settings.Download.UseServerFileTime = false;

        (await DownloadOptionsAsync(settings)).ToString().Should().Contain("--no-mtime");
    }

    // ===== DL50: internet shortcuts =====

    [Theory]
    [InlineData(InternetShortcut.None, null)]
    [InlineData(InternetShortcut.ForThisSystem, "--write-link")]
    [InlineData(InternetShortcut.Url, "--write-url-link")]
    [InlineData(InternetShortcut.Webloc, "--write-webloc-link")]
    [InlineData(InternetShortcut.Desktop, "--write-desktop-link")]
    public void ShortcutOption_ShouldNameYtDlpsOption(InternetShortcut shortcut, string? option)
    {
        DownloadExtras.ShortcutOption(shortcut).Should().Be(option);
    }

    [Fact]
    public async Task Shortcut_ShouldBePassedToTheDownload()
    {
        var settings = Settings();
        settings.Download.InternetShortcut = InternetShortcut.Webloc;

        (await DownloadOptionsAsync(settings)).ToString().Should().Contain("--write-webloc-link");
    }

    [Fact]
    public void DownloadSettings_Clone_ShouldCopyTheNewOptionsAndDropZones()
    {
        var download = new DownloadSettings
        {
            NoOverwrites = true,
            UseServerFileTime = false,
            InternetShortcut = InternetShortcut.Desktop,
            DropZones = [new DropZone { Name = "Music", ProfileId = 3, Folder = "/music" }]
        };

        var copy = download.Clone();

        copy.NoOverwrites.Should().BeTrue();
        copy.UseServerFileTime.Should().BeFalse();
        copy.InternetShortcut.Should().Be(InternetShortcut.Desktop);
        copy.DropZones.Single().Name.Should().Be("Music");
        copy.DropZones.Single().Should().NotBeSameAs(download.DropZones.Single());
    }

    // ===== DL57: the JavaScript runtime =====

    [Theory]
    [InlineData(JavaScriptRuntime.Automatic, null, "node")]
    [InlineData(JavaScriptRuntime.Deno, null, "deno")]
    [InlineData(JavaScriptRuntime.Node, "", "node")]
    [InlineData(JavaScriptRuntime.Bun, "/opt/bun/bin/bun", "bun:/opt/bun/bin/bun")]
    [InlineData(JavaScriptRuntime.QuickJs, " qjs ", "quickjs:qjs")]
    public void JavaScriptRuntimeValue_ShouldNameTheRuntimeAndItsPath(JavaScriptRuntime runtime, string? path, string expected)
    {
        DownloadExtras.JavaScriptRuntimeValue(runtime, path, supported: true).Should().Be(expected);
    }

    [Fact]
    public void JavaScriptRuntimeValue_WhenYtDlpIsTooOld_ShouldBeNull()
    {
        DownloadExtras.JavaScriptRuntimeValue(JavaScriptRuntime.Bun, null, supported: false).Should().BeNull();
    }

    [Fact]
    public void ApplyJavaScriptRuntime_OtherThanDeno_ShouldClearYtDlpsOwnChoiceFirst()
    {
        var settings = new AppSettings { JavaScriptRuntime = JavaScriptRuntime.Bun, JavaScriptRuntimePath = "/opt/bun" };
        settings.Update.InstalledYtDlpVersion = "2025.12.01";
        var options = new OptionSet();

        DownloadExtras.ApplyJavaScriptRuntime(options, settings);

        var text = options.ToString();
        text.Should().Contain("--no-js-runtimes").And.Contain("--js-runtimes").And.Contain("bun:/opt/bun");
        text.IndexOf("--no-js-runtimes", StringComparison.Ordinal).Should().BeLessThan(text.IndexOf("--js-runtimes ", StringComparison.Ordinal));
    }

    [Fact]
    public void ApplyJavaScriptRuntime_Deno_ShouldNotClearTheList()
    {
        var settings = new AppSettings { JavaScriptRuntime = JavaScriptRuntime.Deno };
        settings.Update.InstalledYtDlpVersion = "2025.12.01";
        var options = new OptionSet();

        DownloadExtras.ApplyJavaScriptRuntime(options, settings);

        options.ToString().Should().Contain("--js-runtimes").And.NotContain("--no-js-runtimes");
    }

    [Fact]
    public void Validator_ShouldWarnAboutAMissingRuntimeProgram()
    {
        var settings = new AppSettings
        {
            JavaScriptRuntime = JavaScriptRuntime.Node,
            JavaScriptRuntimePath = Path.Combine(_folder, "missing", "node.exe")
        };

        new SettingsValidator(_ => false, _ => false).Validate(settings).Should().Contain(p => p.Field == SettingsFields.JavaScriptRuntime);
    }

    // ===== DL51: .netrc, yt-dlp's config file and other logins =====

    [Fact]
    public void Netrc_ShouldBePassedWithItsPlace()
    {
        var options = new OptionSet();

        DownloadExtras.ApplyNetrcAndConfigFile(options, new OtherLoginSettings { UseNetrc = true, NetrcLocation = "/home/me/.netrc" });

        options.ToString().Should().Contain("--netrc").And.Contain("--netrc-location").And.Contain("/home/me/.netrc");
    }

    [Fact]
    public void ConfigFile_ShouldBeReadOnlyWhenItIsThere()
    {
        var file = Path.Combine(_folder, "yt-dlp.conf");
        var options = new OptionSet();
        var other = new OtherLoginSettings { UseYtDlpConfigFile = true, YtDlpConfigFilePath = file };

        DownloadExtras.ApplyNetrcAndConfigFile(options, other, fileExists: _ => false);
        options.ToString().Should().NotContain("--config-locations");

        DownloadExtras.ApplyNetrcAndConfigFile(options, other, fileExists: path => path == file);
        options.ToString().Should().Contain("--config-locations").And.Contain(file);
    }

    [Fact]
    public void ConfigFile_Candidates_ShouldFollowYtDlpsOrder()
    {
        var home = Path.Combine("home", "me");
        var appData = Path.Combine("data", "roaming");

        var candidates = YtDlpConfigFile.Candidates(null, appData, home);

        candidates[0].Should().Be(Path.Combine(home, ".config", "yt-dlp.conf"));
        candidates.Should().Contain(Path.Combine(appData, "yt-dlp", "config"));
        candidates.Should().Contain(Path.Combine(home, ".yt-dlp", "config.txt"));
        candidates.ToList().IndexOf(Path.Combine(appData, "yt-dlp.conf"))
            .Should().BeLessThan(candidates.ToList().IndexOf(Path.Combine(home, "yt-dlp.conf")));
    }

    [Fact]
    public void ConfigFile_Resolve_ShouldTakeTheChosenFileOrTheUsualOne()
    {
        YtDlpConfigFile.Resolve(" /my/config ", path => path == "/my/config").Should().Be("/my/config");
        YtDlpConfigFile.Resolve("/my/config", _ => false).Should().BeNull();
        YtDlpConfigFile.Resolve(null, _ => false).Should().BeNull();
    }

    [Fact]
    public void LoginArguments_ShouldReadTheSecretsAndSkipThoseThatCannotBeRead()
    {
        var other = new OtherLoginSettings
        {
            ProtectedVideoPassword = "enc:video",
            ProtectedTwoFactorCode = "enc:broken",
            AdobePassProvider = " Comcast_SSO ",
            AdobePassUsername = "viewer",
            ProtectedAdobePassPassword = "enc:adobe"
        };

        var arguments = DownloadExtras.LoginArguments(other, stored => stored == "enc:broken" ? null : stored[4..] + "-secret");

        arguments.Select(a => a.Option).Should().Equal("--video-password", "--ap-mso", "--ap-username", "--ap-password");
        arguments.Single(a => a.Option == "--ap-mso").Value.Should().Be("Comcast_SSO");
        arguments.Where(a => a.IsSecret).Select(a => a.Value).Should().Equal("video-secret", "adobe-secret");
    }

    [Fact]
    public void LoginArguments_AdobePassWithoutProvider_ShouldBeLeftOut()
    {
        var other = new OtherLoginSettings { AdobePassUsername = "viewer", ProtectedAdobePassPassword = "x" };

        DownloadExtras.LoginArguments(other, s => s).Should().BeEmpty();
    }

    [Fact]
    public void Secrets_ShouldJoinEverySecretOnce()
    {
        var arguments = new[]
        {
            new DownloadExtras.LoginArgument("--video-password", "pw", true),
            new DownloadExtras.LoginArgument("--ap-mso", "Comcast_SSO", false)
        };

        DownloadExtras.Secrets(arguments, "site-pass").Should().Be("site-pass\npw");
        DownloadExtras.Secrets([], null).Should().BeNull();
    }

    [Fact]
    public void Redact_WithSeveralSecrets_ShouldHideEachOfThem()
    {
        var text = LoginConfigFiles.Redact("password pw1 and code 123456 and pw10", "pw1\n123456\npw10");

        text.Should().NotContain("pw1").And.NotContain("123456").And.NotContain("pw10");
    }

    [Fact]
    public void Create_ShouldWriteEachOptionQuoted()
    {
        var file = LoginConfigFiles.Create([("--video-password", "it's"), ("--ap-mso", "Comcast_SSO")]);
        _loginFiles.Add(file);

        var lines = File.ReadAllLines(file).Where(line => !line.StartsWith('#')).ToArray();

        lines.Should().Equal("--video-password 'it'\"'\"'s'", "--ap-mso 'Comcast_SSO'");
    }

    [Fact]
    public async Task OtherLogins_ShouldGoInAConfigFileAndNeverOnTheCommandLine()
    {
        var settings = Settings();
        settings.OtherLogins.ProtectedVideoPassword = "enc:pw";
        var credentials = new Mock<ICredentialService>();
        credentials.Setup(c => c.DecryptPassword("enc:pw")).Returns("hunter2");
        var service = CreateService(settings, new FakeYtDlpRunner(), credentials.Object);
        var options = new OptionSet();

        var login = await service.ApplyAuthenticationOptions("https://vimeo.com/1", options);
        _loginFiles.Add(login!.OtherConfigFile!);

        options.ToString().Should().NotContain("hunter2").And.Contain("--config-locations");
        File.ReadAllText(login.OtherConfigFile!).Should().Contain("--video-password").And.Contain("hunter2");
        login.Secret.Should().Contain("hunter2");
    }

    [Fact]
    public async Task OtherLogins_WithoutASecretStore_ShouldBeLeftOut()
    {
        var settings = Settings();
        settings.OtherLogins.ProtectedVideoPassword = "enc:pw";
        var options = new OptionSet();

        var login = await CreateService(settings, new FakeYtDlpRunner()).ApplyAuthenticationOptions("https://vimeo.com/1", options);

        login?.OtherConfigFile.Should().BeNull();
        options.ToString().Should().NotContain("--config-locations");
    }

    [Fact]
    public void OtherLogins_Clone_ShouldCopyEverything()
    {
        var other = new OtherLoginSettings
        {
            UseNetrc = true,
            NetrcLocation = "n",
            ProtectedVideoPassword = "v",
            ProtectedTwoFactorCode = "t",
            AdobePassProvider = "p",
            AdobePassUsername = "u",
            ProtectedAdobePassPassword = "a",
            UseYtDlpConfigFile = true,
            YtDlpConfigFilePath = "c"
        };

        other.Clone().Should().BeEquivalentTo(other);
    }

    [Fact]
    public void Validator_ShouldWarnAboutAMissingNetrc()
    {
        var settings = new AppSettings();
        settings.OtherLogins.UseNetrc = true;
        settings.OtherLogins.NetrcLocation = Path.Combine(_folder, "missing.netrc");

        new SettingsValidator(_ => false, _ => false).Validate(settings).Should().Contain(p => p.Field == SettingsFields.OtherLogins);
    }

    [Fact]
    public void Validator_ShouldWarnAboutAnAdobePassPasswordWithoutProvider()
    {
        var settings = new AppSettings();
        settings.OtherLogins.ProtectedAdobePassPassword = "enc";

        new SettingsValidator(_ => false, _ => false).Validate(settings).Should().Contain(p => p.Field == SettingsFields.OtherLogins);
        settings.OtherLogins.AdobePassProvider = "Comcast_SSO";
        new SettingsValidator(_ => false, _ => false).Validate(settings).Should().NotContain(p => p.Field == SettingsFields.OtherLogins);
    }

    [Fact]
    public void SettingsExport_ShouldTreatTheOtherLoginsAsSecrets()
    {
        SettingsPortabilityService.Secrets.Should().Contain(["OtherLogins.ProtectedVideoPassword",
            "OtherLogins.ProtectedTwoFactorCode", "OtherLogins.ProtectedAdobePassPassword"]);
    }

    // ===== ST7: installing yt-dlp =====

    [Theory]
    [InlineData("WINDOWS", Architecture.X64, "yt-dlp.exe")]
    [InlineData("WINDOWS", Architecture.X86, "yt-dlp_x86.exe")]
    [InlineData("WINDOWS", Architecture.Arm64, "yt-dlp_arm64.exe")]
    [InlineData("LINUX", Architecture.X64, "yt-dlp_linux")]
    [InlineData("LINUX", Architecture.Arm64, "yt-dlp_linux_aarch64")]
    [InlineData("OSX", Architecture.Arm64, "yt-dlp_macos")]
    [InlineData("OSX", Architecture.X64, "yt-dlp_macos")]
    [InlineData("FREEBSD", Architecture.X64, null)]
    public void YtDlpInstaller_ShouldPickTheReleaseFileForTheSystem(string platform, Architecture architecture, string? asset)
    {
        YtDlpInstallerService.AssetFor(OSPlatform.Create(platform), architecture).Should().Be(asset);
    }

    [Fact]
    public async Task YtDlpInstaller_ShouldSaveTheDownloadedProgram()
    {
        using var http = new System.Net.Http.HttpClient(new StubHandler(new byte[] { 1, 2, 3 }));
        var installer = new YtDlpInstallerService(http, new Mock<ILoggerService>().Object);

        var result = await installer.InstallAsync(OSPlatform.Windows, Architecture.X64, _folder, CancellationToken.None);

        result.Success.Should().BeTrue(result.Message);
        result.ExecutablePath.Should().Be(Path.Combine(_folder, "yt-dlp.exe"));
        File.ReadAllBytes(result.ExecutablePath!).Should().Equal(1, 2, 3);
        Directory.GetFiles(_folder, "*.part").Should().BeEmpty();
    }

    [Fact]
    public async Task YtDlpInstaller_WhenTheDownloadFails_ShouldLeaveNothing()
    {
        using var http = new System.Net.Http.HttpClient(new StubHandler(null));
        var installer = new YtDlpInstallerService(http, new Mock<ILoggerService>().Object);

        var result = await installer.InstallAsync(OSPlatform.Windows, Architecture.X64, _folder, CancellationToken.None);

        result.Success.Should().BeFalse();
        Directory.GetFiles(_folder).Should().BeEmpty();
    }

    [Theory]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000  yt-dlp.exe")]
    [InlineData("039058c6f2c0cb492c533b0a4d14ef77cc0f78abccced5287d84a1a2011cfb81  yt-dlp_macos")]
    [InlineData("")]
    public async Task YtDlpInstaller_WhenTheChecksumDoesNotMatch_ShouldKeepTheProgramThatIsThere(string sums)
    {
        var program = Path.Combine(_folder, "yt-dlp.exe");
        Directory.CreateDirectory(_folder);
        File.WriteAllText(program, "old");
        using var http = new System.Net.Http.HttpClient(new StubHandler([1, 2, 3], sums));
        var installer = new YtDlpInstallerService(http, new Mock<ILoggerService>().Object);

        var result = await installer.InstallAsync(OSPlatform.Windows, Architecture.X64, _folder, CancellationToken.None);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("checksum");
        File.ReadAllText(program).Should().Be("old");
        Directory.GetFiles(_folder).Should().ContainSingle();
    }

    private sealed class StubHandler(byte[]? body, string sums = "039058c6f2c0cb492c533b0a4d14ef77cc0f78abccced5287d84a1a2011cfb81  yt-dlp.exe\n") : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.RequestUri!.ToString().Should().StartWith(YtDlpInstallerService.LatestDownloadUrl);
            if (body != null && request.RequestUri.ToString().EndsWith(YtDlpInstallerService.ChecksumsFile, StringComparison.Ordinal))
                return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.StringContent(sums) });
            return Task.FromResult(body == null
                ? new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.NotFound)
                : new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.ByteArrayContent(body) });
        }
    }

    // ===== Helpers =====

    private AppSettings Settings()
    {
        var settings = new AppSettings { DownloadFolder = _folder };
        settings.Download.DownloadDubs = false;
        return settings;
    }

    private async Task<OptionSet> DownloadOptionsAsync(AppSettings settings)
    {
        var runner = new FakeYtDlpRunner { DownloadHandler = SucceedWithFiles("Video.webm") };
        await CreateService(settings, runner).DownloadVideoAsync(Item(), null);
        return runner.DownloadCalls.First().Options!;
    }

    private Func<string, IProgress<DownloadProgress>?, IProgress<string>?, CancellationToken, OptionSet?, Task<RunResult<string>>> SucceedWithFiles(params string[] names) =>
        (_, _, _, _, _) =>
        {
            foreach (var name in names)
                File.WriteAllBytes(Path.Combine(_folder, name), new byte[16]);
            return Task.FromResult(new RunResult<string>(true, [], Path.Combine(_folder, names[0])));
        };

    private static DownloadItem Item() => new() { Url = "https://www.youtube.com/watch?v=abc", VpnRoute = VpnRoutes.Direct };

    private static DownloadService CreateService(AppSettings settings, FakeYtDlpRunner runner, ICredentialService? credentials = null)
    {
        var videos = new Mock<IVideoRepository>();
        videos.Setup(repository => repository.AddAsync(It.IsAny<Video>())).ReturnsAsync((Video video) => { video.Id = 1; return video; });
        videos.Setup(repository => repository.UpdateAsync(It.IsAny<Video>())).ReturnsAsync((Video video) => video);
        return new DownloadService(settings, videos.Object, new Mock<ILoggerService>().Object, credentials, runner, null);
    }
}
