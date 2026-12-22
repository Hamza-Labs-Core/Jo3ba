using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

public sealed class FFmpegInstallerServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"mio-ffmpeg-test-{Guid.NewGuid():N}");

    public FFmpegInstallerServiceTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    [Theory]
    [InlineData("ffmpeg version N-117890-g1234abc-20261210 Copyright (c) 2000-2026 the FFmpeg developers", "N-117890-g1234abc-20261210")]
    [InlineData("ffmpeg version 7.1-essentials_build-www.gyan.dev Copyright (c) 2000-2024", "7.1-essentials_build-www.gyan.dev")]
    [InlineData("ffmpeg version 6.1.1-3ubuntu5 Copyright (c) 2000-2023", "6.1.1-3ubuntu5")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ParseVersionLine_ExtractsVersionToken(string? stdout, string? expected)
    {
        FFmpegInstallerService.ParseVersionLine(stdout).Should().Be(expected);
    }

    [Fact]
    public void SelectReleaseAsset_PicksMatchingStaticBuildPerPlatform()
    {
        const string json = """
        {
          "assets": [
            { "name": "ffmpeg-master-latest-win64-gpl-shared.zip", "browser_download_url": "https://example.com/win64-shared.zip" },
            { "name": "ffmpeg-master-latest-win64-gpl.zip", "browser_download_url": "https://example.com/win64.zip" },
            { "name": "ffmpeg-master-latest-winarm64-gpl.zip", "browser_download_url": "https://example.com/winarm64.zip" },
            { "name": "ffmpeg-master-latest-linux64-gpl.tar.xz", "browser_download_url": "https://example.com/linux64.tar.xz" },
            { "name": "ffmpeg-master-latest-linuxarm64-gpl.tar.xz", "browser_download_url": "https://example.com/linuxarm64.tar.xz" }
          ]
        }
        """;

        FFmpegInstallerService.SelectReleaseAsset(json, OSPlatform.Windows, Architecture.X64)
            .DownloadUrl.Should().Be("https://example.com/win64.zip");
        FFmpegInstallerService.SelectReleaseAsset(json, OSPlatform.Windows, Architecture.Arm64)
            .DownloadUrl.Should().Be("https://example.com/winarm64.zip");
        FFmpegInstallerService.SelectReleaseAsset(json, OSPlatform.Linux, Architecture.X64)
            .DownloadUrl.Should().Be("https://example.com/linux64.tar.xz");
        FFmpegInstallerService.SelectReleaseAsset(json, OSPlatform.Linux, Architecture.Arm64)
            .DownloadUrl.Should().Be("https://example.com/linuxarm64.tar.xz");
        FFmpegInstallerService.SelectReleaseAsset(json, OSPlatform.OSX, Architecture.Arm64)
            .DownloadUrl.Should().BeNull();
    }

    [Fact]
    public void ExtractFFmpegFromZip_ExtractsFfmpegAndFfprobeSafely()
    {
        var zipPath = Path.Combine(_tempDir, "ffmpeg.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, "ffmpeg-latest/bin/ffmpeg.exe", "FAKE_FFMPEG");
            WriteZipEntry(zip, "ffmpeg-latest/bin/ffprobe.exe", "FAKE_FFPROBE");
            WriteZipEntry(zip, "ffmpeg-latest/README.txt", "readme");
            WriteZipEntry(zip, "../../evil.txt", "should-not-extract");
        }

        var destDir = Path.Combine(_tempDir, "out");
        var extracted = FFmpegInstallerService.ExtractFFmpegFromZip(zipPath, destDir, isWindows: true);

        extracted.Should().Be(Path.Combine(destDir, "ffmpeg.exe"));
        File.Exists(Path.Combine(destDir, "ffmpeg.exe")).Should().BeTrue();
        File.Exists(Path.Combine(destDir, "ffprobe.exe")).Should().BeTrue();
        File.Exists(Path.Combine(destDir, "README.txt")).Should().BeFalse();
        File.Exists(Path.Combine(_tempDir, "evil.txt")).Should().BeFalse();
    }

    [Theory]
    [InlineData("https://github.com/yt-dlp/FFmpeg-Builds/releases/download/latest/ffmpeg-win64-gpl.zip", true, true)]
    [InlineData("https://github.com/yt-dlp/FFmpeg-Builds/releases/download/latest/ffmpeg-win64-gpl.zip", false, false)]
    [InlineData("https://example.test/FFmpeg-Builds/releases/download/latest/ffmpeg-win64-gpl.zip", true, false)]
    public async Task InstallOrUpdateAsync_InstallsOnlyAMatchingFileFromGitHub(string address, bool rightDigest, bool installs)
    {
        if (!OperatingSystem.IsWindows())
            return;

        var zipBytes = BuildFakeWindowsZip();
        var digest = rightDigest ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(zipBytes)).ToLowerInvariant() : new string('0', 64);
        var releaseJson = $$"""
        {
          "assets": [
            { "name": "ffmpeg-master-latest-win64-gpl.zip", "browser_download_url": "{{address}}", "digest": "sha256:{{digest}}" },
            { "name": "ffmpeg-master-latest-winarm64-gpl.zip", "browser_download_url": "{{address}}", "digest": "sha256:{{digest}}" }
          ]
        }
        """;

        var handler = new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.AbsoluteUri.Contains("releases/latest", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(releaseJson, Encoding.UTF8, "application/json") };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) };
        });

        using var http = new HttpClient(handler);
        var service = new FFmpegInstallerService(http);
        var installDir = Path.Combine(_tempDir, "installed");

        var result = await service.InstallOrUpdateAsync(installDir);

        result.Success.Should().Be(installs, result.Message);
        if (!installs)
        {
            Directory.Exists(installDir).Should().BeFalse();
            return;
        }

        result.ExecutablePath.Should().Be(Path.Combine(installDir, "ffmpeg.exe"));
        File.Exists(result.ExecutablePath!).Should().BeTrue();
    }

    [Fact]
    public void DownloaderPresets_OfferOnlyYtDlpBuilds()
    {
        FFmpegInstallerService.DownloaderPresets.Should().Contain("yt-dlp");
        FFmpegInstallerService.DownloaderPresets.Should().NotContain("youtube-dl", "youtube-dl cannot run the options every download uses");
        FFmpegInstallerService.DownloaderPresets.Should().NotContain("yt-dlc");
        FFmpegInstallerService.DownloaderPresets.Should().OnlyContain(p => !DownloaderChoice.IsUnsupported(p));
    }

    private static void WriteZipEntry(ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(content);
    }

    private static byte[] BuildFakeWindowsZip()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteZipEntry(zip, "ffmpeg-master/bin/ffmpeg.exe", "FAKE_BINARY");
            WriteZipEntry(zip, "ffmpeg-master/bin/ffprobe.exe", "FAKE_PROBE");
        }
        return ms.ToArray();
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
