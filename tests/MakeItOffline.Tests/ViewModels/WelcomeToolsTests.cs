using System;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Xunit;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>The first-run setup of yt-dlp and FFmpeg in the welcome window (ST7).</summary>
public sealed class WelcomeToolsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"jo3ba-welcome-{Guid.NewGuid():N}");
    private readonly SettingsService _settings;

    public WelcomeToolsTests()
    {
        Directory.CreateDirectory(_folder);
        _settings = new SettingsService(Path.Combine(_folder, "settings.json"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }

    private WelcomeViewModel Welcome(string? ytDlpVersion = null, string? ffmpegVersion = null) => new(_settings)
    {
        GetYtDlpVersion = _ => Task.FromResult(ytDlpVersion),
        GetFFmpegVersion = _ => Task.FromResult(ffmpegVersion),
        FileExists = _ => false
    };

    [Fact]
    public async Task CheckTools_ShouldSayWhatWasFound()
    {
        var welcome = Welcome("2025.12.08", null);

        await welcome.CheckToolsAsync();

        welcome.HasYtDlp.Should().BeTrue();
        welcome.YtDlpStatus.Should().Contain("2025.12.08");
        welcome.HasFFmpeg.Should().BeFalse();
        welcome.FFmpegStatus.Should().Contain("Not found");
        welcome.IsIdle.Should().BeTrue();
    }

    [Fact]
    public async Task CheckTools_ShouldTakeTheYtDlpInstalledEarlier()
    {
        var installed = YtDlpInstallerService.InstalledProgramPath;
        var welcome = Welcome();
        welcome.GetYtDlpVersion = path => Task.FromResult(path == installed ? "2025.12.08" : null);
        welcome.FileExists = path => path == installed;

        await welcome.CheckToolsAsync();

        welcome.YtDlpVersion.Should().Be("2025.12.08");
        _settings.Settings.YtDlpPath.Should().Be(installed);
    }

    [Fact]
    public async Task Install_ShouldSaveThePathOfTheNewProgram()
    {
        var program = Path.Combine(_folder, "yt-dlp.exe");
        var welcome = Welcome();
        welcome.InstallYtDlpProgram = () => Task.FromResult(new YtDlpInstallResult(true, program, "installed"));
        welcome.GetYtDlpVersion = path => Task.FromResult(path == program ? "2025.12.08" : null);

        await welcome.InstallYtDlpCommand.ExecuteAsync(null);

        _settings.Settings.YtDlpPath.Should().Be(program);
        welcome.HasYtDlp.Should().BeTrue();
        welcome.ToolsMessage.Should().Be("installed");
        welcome.IsInstalling.Should().BeFalse();
    }

    [Fact]
    public async Task InstallFFmpeg_ThatFails_ShouldSayWhyAndKeepThePath()
    {
        var before = _settings.Settings.FFmpegPath;
        var welcome = Welcome();
        welcome.InstallFFmpegProgram = () => Task.FromResult(new FFmpegInstallResult(false, null, null, "no build"));

        await welcome.InstallFFmpegCommand.ExecuteAsync(null);

        welcome.ToolsMessage.Should().Be("no build");
        _settings.Settings.FFmpegPath.Should().Be(before);
        welcome.HasFFmpeg.Should().BeFalse();
    }

    [Fact]
    public async Task ChoosingAProgram_ThatRuns_ShouldBeSaved_AndOneThatDoesNotShouldNot()
    {
        var good = Path.Combine(_folder, "ffmpeg.exe");
        var welcome = Welcome();
        welcome.GetFFmpegVersion = path => Task.FromResult(path == good ? "7.1" : null);

        await welcome.UseFFmpegAsync(Path.Combine(_folder, "broken.exe"));
        welcome.HasFFmpeg.Should().BeFalse();
        welcome.ToolsMessage.Should().Contain("broken.exe");

        await welcome.UseFFmpegAsync(good);
        welcome.FFmpegVersion.Should().Be("7.1");
        _settings.Settings.FFmpegPath.Should().Be(good);
    }

    [Fact]
    public async Task ChoosingYoutubeDl_ShouldSaveIt_AndSayWhatItLacks()
    {
        var welcome = Welcome("2021.12.17");
        var program = Path.Combine(_folder, "youtube-dl.exe");

        await welcome.UseYtDlpAsync(program);

        _settings.Settings.YtDlpPath.Should().Be(program);
        welcome.ToolsMessage.Should().Be(DownloaderChoice.Note(program));
    }
}
