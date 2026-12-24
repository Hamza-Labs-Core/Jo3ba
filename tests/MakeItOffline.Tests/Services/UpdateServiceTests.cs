using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Tests.Helpers;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

public class UpdateServiceTests : IDisposable
{
    private readonly string _tempDir;

    public UpdateServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"mio-update-tests-{Guid.NewGuid()}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, true);
        }
        catch { }
    }

    private string CreateMockYtDlpScript(string versionOutput, string updateOutput = "yt-dlp is up to date", int exitCode = 0)
    {
        if (OperatingSystem.IsWindows())
        {
            var scriptPath = Path.Combine(_tempDir, $"mock-ytdlp-{Guid.NewGuid():N}.cmd");
            var content = $"""
                @echo off
                if "%1"=="--version" (
                    echo {versionOutput}
                    exit /b {exitCode}
                )
                if "%1"=="-U" (
                    echo {updateOutput}
                    exit /b {exitCode}
                )
                exit /b {exitCode}
                """;
            File.WriteAllText(scriptPath, content);
            return scriptPath;
        }
        else
        {
            var scriptPath = Path.Combine(_tempDir, $"mock-ytdlp-{Guid.NewGuid():N}.sh");
            var content = $"#!/bin/sh\nif [ \"$1\" = \"--version\" ]; then echo \"{versionOutput}\"; exit {exitCode}; fi\necho \"{updateOutput}\"\nexit {exitCode}\n";
            File.WriteAllText(scriptPath, content);
            File.SetUnixFileMode(scriptPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return scriptPath;
        }
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) => _responder = responder;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_responder(request));
    }

    [Fact]
    public void FindPython_ShouldFindTheOneThatYtDlpBelongsTo()
    {
        var scripts = Directory.CreateDirectory(Path.Combine(_tempDir, "Scripts")).FullName;
        var ytDlp = Path.Combine(scripts, OperatingSystem.IsWindows() ? "yt-dlp.exe" : "yt-dlp");
        File.WriteAllText(ytDlp, string.Empty);
        UpdateService.FindPython(ytDlp).Should().BeNull();

        var python = OperatingSystem.IsWindows() ? Path.Combine(_tempDir, "python.exe") : Path.Combine(scripts, "python3");
        File.WriteAllText(python, string.Empty);
        UpdateService.FindPython(ytDlp).Should().Be(python);

        UpdateService.FindPython(Path.Combine(_tempDir, "nothing")).Should().BeNull();
    }

    [Fact]
    public void GetAppVersion_ShouldReturnNonEmptyVersionString()
    {
        var service = new UpdateService(new AppSettings());

        var version = service.GetAppVersion();

        version.Should().NotBeNullOrWhiteSpace();
        version.Should().Contain(".");
    }

    [Fact]
    public async Task CheckForUpdate_OfAnotherFork_ShouldNotCompareWithYtDlp()
    {
        var script = CreateMockYtDlpScript("2020.01.01");
        var program = Path.Combine(_tempDir, "my-fork" + Path.GetExtension(script));
        File.Move(script, program);
        using var http = new HttpClient(new StubHttpMessageHandler(_ => throw new InvalidOperationException("nothing to ask")));

        var result = await new UpdateService(new AppSettings { YtDlpPath = program }, http).CheckYtDlpUpdateAsync();

        result.UpdateAvailable.Should().BeFalse();
        result.ErrorMessage.Should().BeNull();
    }

    [Fact]
    public async Task CheckForUpdate_OfYoutubeDl_ShouldCompareWithItsOwnReleases()
    {
        var script = CreateMockYtDlpScript("2021.12.17");
        var program = Path.Combine(_tempDir, "youtube-dl" + Path.GetExtension(script));
        File.Move(script, program);
        string? asked = null;
        using var http = new HttpClient(new StubHttpMessageHandler(request =>
        {
            asked = request.RequestUri!.ToString();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"tag_name\":\"2021.12.17\"}") };
        }));

        var result = await new UpdateService(new AppSettings { YtDlpPath = program }, http).CheckYtDlpUpdateAsync();

        asked.Should().Contain("ytdl-org/youtube-dl");
        result.UpdateAvailable.Should().BeFalse();
    }

    [Fact]
    public async Task GetInstalledYtDlpVersionAsync_WithMissingExecutable_ShouldReturnNull()
    {
        var settings = new AppSettings { YtDlpPath = Path.Combine(_tempDir, "does-not-exist-yt-dlp.exe") };
        var service = new UpdateService(settings);

        var version = await service.GetInstalledYtDlpVersionAsync();

        version.Should().BeNull();
    }

    [Fact]
    public async Task GetInstalledYtDlpVersionAsync_WithValidExecutable_ShouldReturnTrimmedVersion()
    {
        var script = CreateMockYtDlpScript("2025.11.12");
        var settings = new AppSettings { YtDlpPath = script };
        var service = new UpdateService(settings);

        var version = await service.GetInstalledYtDlpVersionAsync();

        version.Should().Be("2025.11.12");
    }

    [Fact]
    public async Task GetInstalledYtDlpVersionAsync_WhenProcessFails_ShouldReturnNull()
    {
        var script = CreateMockYtDlpScript("error", exitCode: 1);
        var settings = new AppSettings { YtDlpPath = script };
        var service = new UpdateService(settings);

        var version = await service.GetInstalledYtDlpVersionAsync();

        version.Should().BeNull();
    }

    [Fact]
    public async Task CheckYtDlpUpdateAsync_WhenNewerVersionAvailable_ShouldReturnAvailableAndUpdateSettings()
    {
        var script = CreateMockYtDlpScript("2025.11.12");
        var settings = new AppSettings { YtDlpPath = script };
        var json = """{"tag_name":"2026.11.23","html_url":"https://github.com/yt-dlp/yt-dlp/releases/tag/2026.11.23","body":"Release notes","published_at":"2026-11-23T00:00:00Z"}""";
        using var client = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") }));

        var service = new UpdateService(settings, client);

        var result = await service.CheckYtDlpUpdateAsync();

        result.Success.Should().BeTrue();
        result.UpdateAvailable.Should().BeTrue();
        result.CurrentVersion.Should().Be("2025.11.12");
        result.LatestVersion.Should().Be("2026.11.23");
        result.ReleaseNotes.Should().Be("Release notes");
        settings.Update.InstalledYtDlpVersion.Should().Be("2025.11.12");
        settings.Update.LatestYtDlpVersion.Should().Be("2026.11.23");
        settings.Update.LastYtDlpUpdateCheck.Should().NotBeNull();
    }

    [Fact]
    public async Task CheckYtDlpUpdateAsync_WhenAlreadyUpToDate_ShouldReturnNoUpdateAvailable()
    {
        var script = CreateMockYtDlpScript("2026.11.23");
        var settings = new AppSettings { YtDlpPath = script };
        var json = """{"tag_name":"2026.11.23","html_url":"https://github.com/yt-dlp/yt-dlp/releases/tag/2026.11.23"}""";
        using var client = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") }));

        var service = new UpdateService(settings, client);

        var result = await service.CheckYtDlpUpdateAsync();

        result.Success.Should().BeTrue();
        result.UpdateAvailable.Should().BeFalse();
        result.CurrentVersion.Should().Be("2026.11.23");
    }

    [Fact]
    public async Task CheckYtDlpUpdateAsync_WhenHttpReturnsError_ShouldReturnFailed()
    {
        var script = CreateMockYtDlpScript("2025.11.12");
        var settings = new AppSettings { YtDlpPath = script };
        using var client = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.InternalServerError)));

        var service = new UpdateService(settings, client);

        var result = await service.CheckYtDlpUpdateAsync();

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("InternalServerError");
    }

    [Fact]
    public async Task CheckYtDlpUpdateAsync_WhenNetworkFails_ShouldReturnNetworkError()
    {
        var script = CreateMockYtDlpScript("2025.11.12");
        var settings = new AppSettings { YtDlpPath = script };
        using var client = new HttpClient(new StubHttpMessageHandler(_ => throw new HttpRequestException("offline")));

        var service = new UpdateService(settings, client);

        var result = await service.CheckYtDlpUpdateAsync();

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Network error");
    }

    [Fact]
    public async Task CheckYtDlpUpdateAsync_WhenJsonIsInvalid_ShouldReturnParseError()
    {
        var script = CreateMockYtDlpScript("2025.11.12");
        var settings = new AppSettings { YtDlpPath = script };
        using var client = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{not valid json") }));

        var service = new UpdateService(settings, client);

        var result = await service.CheckYtDlpUpdateAsync();

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("parsing");
    }

    [Fact]
    public async Task UpdateYtDlpAsync_WhenUpToDate_ShouldReturnTrueAndReportProgress()
    {
        var script = CreateMockYtDlpScript("2026.11.23", updateOutput: "yt-dlp is up to date");
        var settings = new AppSettings { YtDlpPath = script };
        var service = new UpdateService(settings);
        double lastProgress = -1;
        var progress = new SynchronousProgress<double>(p => lastProgress = p);

        var ok = await service.UpdateYtDlpAsync(progress);

        ok.Should().BeTrue();
    }

    [Fact]
    public async Task UpdateYtDlpAsync_WhenUpdated_ShouldRefreshStoredVersionAndReturnTrue()
    {
        var script = CreateMockYtDlpScript("2026.11.24", updateOutput: "Updated yt-dlp to 2026.11.24");
        var settings = new AppSettings { YtDlpPath = script };
        var service = new UpdateService(settings);

        var ok = await service.UpdateYtDlpAsync();

        ok.Should().BeTrue();
        settings.Update.InstalledYtDlpVersion.Should().Be("2026.11.24");
        settings.Update.LatestYtDlpVersion.Should().Be("2026.11.24");
    }

    [Theory]
    [InlineData("It looks like you installed youtube-dl with a package manager, pip, setup.py or a tarball. Please use that to update.", false)]
    [InlineData("ERROR: unable to download latest version", false)]
    [InlineData("youtube-dl is up-to-date", true)]
    public async Task Update_OfYoutubeDl_ShouldReadItsAnswer_BecauseItAlwaysExitsWithZero(string answer, bool updated)
    {
        var script = CreateMockYtDlpScript("2021.12.17", updateOutput: answer);
        var program = Path.Combine(_tempDir, "youtube-dl" + Path.GetExtension(script));
        File.Move(script, program);
        var service = new UpdateService(new AppSettings { YtDlpPath = program });

        (await service.UpdateYtDlpAsync()).Should().Be(updated);

        service.LastUpdateTerminal!.Output.Should().Contain(answer);
    }

    [Theory]
    [InlineData("youtube-dl", "It looks like you installed youtube-dl with a package manager, pip, setup.py or a tarball.", 0, true, "youtube-dl")]
    [InlineData("my-fork", "ERROR: You installed my-fork with pip", 1, true, "my-fork")]
    [InlineData("my-fork", "ERROR: You installed my-fork with pip", 1, false, null)]
    [InlineData("renamed", "ERROR: You installed yt-dlp with pip or using the wheel from PyPi", 1, false, "yt-dlp[default]")]
    [InlineData("yt-dlp", "ERROR: You installed yt-dlp with pip or using the wheel from PyPi", 1, false, "yt-dlp[default]")]
    public async Task Update_OfAProgramFromPip_ShouldUpgradeItsOwnPackage(string name, string answer, int exitCode, bool installed, string? upgraded)
    {
        var script = CreateMockYtDlpScript("2025.11.12", updateOutput: answer, exitCode: exitCode);
        var program = Path.Combine(_tempDir, name + Path.GetExtension(script));
        File.Move(script, program, overwrite: true);
        File.WriteAllText(Path.Combine(_tempDir, OperatingSystem.IsWindows() ? "python.exe" : "python3"), "not run");
        var upgrades = new System.Collections.Generic.List<string>();
        var service = new UpdateService(new AppSettings { YtDlpPath = program })
        {
            RunPython = (_, arguments) =>
            {
                if (arguments[2] == "show")
                    return Task.FromResult<(int, string, string)?>((installed ? 0 : 1, "", ""));
                upgrades.Add(arguments[^1]);
                return Task.FromResult<(int, string, string)?>((0, "Successfully installed", ""));
            }
        };

        (await service.UpdateYtDlpAsync()).Should().Be(upgraded != null);

        upgrades.Should().Equal(upgraded == null ? [] : [upgraded]);
    }

    [Fact]
    public async Task UpdateYtDlpAsync_WhenExitCodeNonZero_ShouldReturnFalse()
    {
        var script = CreateMockYtDlpScript("2025.11.12", updateOutput: "failed", exitCode: 1);
        var settings = new AppSettings { YtDlpPath = script };
        var service = new UpdateService(settings);

        var ok = await service.UpdateYtDlpAsync();

        ok.Should().BeFalse();
    }
}
