using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Xunit;

namespace MakeItOffline.Tests.Services;

public class AppUpdateServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _installDir;
    private readonly string _updatesRoot;

    public AppUpdateServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"mio-app-update-tests-{Guid.NewGuid():N}");
        _installDir = Directory.CreateDirectory(Path.Combine(_tempDir, "install")).FullName;
        _updatesRoot = Directory.CreateDirectory(Path.Combine(_tempDir, "updates")).FullName;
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

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    private static byte[] CreateReleaseZip(string executableName, string content = "fake-exe")
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry(executableName);
            using var s = entry.Open();
            using var w = new StreamWriter(s, Encoding.UTF8);
            w.Write(content);
        }
        return ms.ToArray();
    }

    private static string ComputeSha256Hex(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    [Fact]
    public async Task CheckForUpdatesAsync_WhenNewerPrereleaseExistsAndIncluded_ShouldReturnAvailable()
    {
        var settings = new AppSettings();
        settings.Update.IncludePrereleases = true;

        var releasesJson = """
        [
          {
            "tag_name": "v0.3.5-beta",
            "draft": true,
            "prerelease": true,
            "html_url": "https://github.com/Hamza-Labs-Core/Jo3ba/releases/tag/v0.3.5-beta",
            "assets": []
          },
          {
            "tag_name": "v0.3.4-beta",
            "draft": false,
            "prerelease": true,
            "html_url": "https://github.com/Hamza-Labs-Core/Jo3ba/releases/tag/v0.3.4-beta",
            "body": "Self-update release",
            "published_at": "2026-11-28T14:00:00Z",
            "assets": [
              {
                "name": "MakeItOffline-Windows-x64.zip",
                "browser_download_url": "https://example.test/MakeItOffline-Windows-x64.zip",
                "size": 1024
              },
              {
                "name": "SHA256SUMS.txt",
                "browser_download_url": "https://example.test/SHA256SUMS.txt",
                "size": 128
              }
            ]
          }
        ]
        """;

        using var client = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(releasesJson, Encoding.UTF8, "application/json") }));

        var service = new AppUpdateService(
            settings,
            client,
            currentVersionProvider: () => "0.3.3-beta",
            assetNameProvider: () => "MakeItOffline-Windows-x64.zip",
            executableNameProvider: () => "MakeItOffline.Avalonia.exe",
            installDirectoryProvider: () => _installDir,
            updatesRootProvider: () => _updatesRoot);

        var result = await service.CheckForUpdatesAsync();

        result.Success.Should().BeTrue();
        result.UpdateAvailable.Should().BeTrue();
        result.CurrentVersion.Should().Be("0.3.3-beta");
        result.LatestVersion.Should().Be("0.3.4-beta");
        result.TagName.Should().Be("v0.3.4-beta");
        result.AssetName.Should().Be("MakeItOffline-Windows-x64.zip");
        result.DownloadUrl.Should().Be("https://example.test/MakeItOffline-Windows-x64.zip");
        result.ChecksumUrl.Should().Be("https://example.test/SHA256SUMS.txt");
        result.ReleaseNotes.Should().Be("Self-update release");
        settings.Update.LatestAppVersion.Should().Be("0.3.4-beta");
        settings.Update.LastAppUpdateCheck.Should().NotBeNull();
    }

    [Fact]
    public async Task CheckForUpdatesAsync_WhenPrereleasesDisabled_ShouldSkipPrereleaseAndPickStableOnly()
    {
        var settings = new AppSettings();
        settings.Update.IncludePrereleases = false;

        var releasesJson = """
        [
          {
            "tag_name": "v0.4.0-beta",
            "draft": false,
            "prerelease": true,
            "html_url": "https://example.test/v0.4.0-beta",
            "assets": [
              { "name": "MakeItOffline-Windows-x64.zip", "browser_download_url": "https://example.test/beta.zip", "size": 100 }
            ]
          },
          {
            "tag_name": "v0.3.3",
            "draft": false,
            "prerelease": false,
            "html_url": "https://example.test/v0.3.3",
            "assets": [
              { "name": "MakeItOffline-Windows-x64.zip", "browser_download_url": "https://example.test/stable.zip", "size": 100 }
            ]
          }
        ]
        """;

        using var client = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(releasesJson, Encoding.UTF8, "application/json") }));

        var service = new AppUpdateService(
            settings,
            client,
            currentVersionProvider: () => "0.3.3-beta",
            assetNameProvider: () => "MakeItOffline-Windows-x64.zip",
            executableNameProvider: () => "MakeItOffline.Avalonia.exe",
            installDirectoryProvider: () => _installDir,
            updatesRootProvider: () => _updatesRoot);

        var result = await service.CheckForUpdatesAsync();

        result.Success.Should().BeTrue();
        result.UpdateAvailable.Should().BeTrue();
        result.LatestVersion.Should().Be("0.3.3");
        result.IsPrerelease.Should().BeFalse();
    }

    [Fact]
    public async Task CheckForUpdatesAsync_WhenUpToDate_ShouldReturnNoUpdateAvailable()
    {
        var settings = new AppSettings();
        var releasesJson = """
        [
          {
            "tag_name": "v0.3.4-beta",
            "draft": false,
            "prerelease": true,
            "html_url": "https://example.test/v0.3.4-beta",
            "assets": [
              { "name": "MakeItOffline-Windows-x64.zip", "browser_download_url": "https://example.test/zip", "size": 100 }
            ]
          }
        ]
        """;

        using var client = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(releasesJson, Encoding.UTF8, "application/json") }));

        var service = new AppUpdateService(
            settings,
            client,
            currentVersionProvider: () => "0.3.4-beta",
            assetNameProvider: () => "MakeItOffline-Windows-x64.zip",
            executableNameProvider: () => "MakeItOffline.Avalonia.exe",
            installDirectoryProvider: () => _installDir,
            updatesRootProvider: () => _updatesRoot);

        var result = await service.CheckForUpdatesAsync();

        result.Success.Should().BeTrue();
        result.UpdateAvailable.Should().BeFalse();
        result.CurrentVersion.Should().Be("0.3.4-beta");
    }

    [Fact]
    public async Task DownloadAndStageUpdateAsync_WithValidChecksum_ShouldVerifyExtractAndStage()
    {
        var zipBytes = CreateReleaseZip("MakeItOffline.Avalonia.exe", "new-version-binary");
        var sha = ComputeSha256Hex(zipBytes);
        var checksumsContent = $"{sha}  MakeItOffline-Windows-x64.zip\n";

        using var client = new HttpClient(new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.AbsoluteUri.EndsWith("SHA256SUMS.txt"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(checksumsContent) };

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) };
        }));

        var service = new AppUpdateService(
            new AppSettings(),
            client,
            currentVersionProvider: () => "0.3.3-beta",
            assetNameProvider: () => "MakeItOffline-Windows-x64.zip",
            executableNameProvider: () => "MakeItOffline.Avalonia.exe",
            installDirectoryProvider: () => _installDir,
            updatesRootProvider: () => _updatesRoot);

        var check = AppUpdateCheckResult.Available(
            currentVersion: "0.3.3-beta",
            latestVersion: "0.3.4-beta",
            tagName: "v0.3.4-beta",
            assetName: "MakeItOffline-Windows-x64.zip",
            downloadUrl: "https://example.test/MakeItOffline-Windows-x64.zip",
            checksumUrl: "https://example.test/SHA256SUMS.txt",
            expectedSha256: null,
            releasePageUrl: "https://example.test/releases/v0.3.4-beta",
            releaseNotes: "Notes",
            releaseDate: DateTime.UtcNow,
            isPrerelease: true,
            assetSizeBytes: zipBytes.Length);

        double lastProgress = 0;
        var progress = new SynchronousProgress<AppUpdateDownloadProgress>(p => lastProgress = p.Percentage);

        var staged = await service.DownloadAndStageUpdateAsync(check, progress);

        staged.Should().NotBeNull();
        staged!.Version.Should().Be("0.3.4-beta");
        staged.VerifiedSha256.Should().Be(sha);
        File.Exists(staged.StagedExecutablePath).Should().BeTrue();
        File.ReadAllText(staged.StagedExecutablePath).Should().Be("new-version-binary");
        lastProgress.Should().Be(100);
    }

    [Fact]
    public async Task DownloadAndStageUpdateAsync_WithChecksumMismatch_ShouldFailAndDeleteArchive()
    {
        var zipBytes = CreateReleaseZip("MakeItOffline.Avalonia.exe", "tampered");
        var wrongSha = new string('a', 64);
        var checksumsContent = $"{wrongSha}  MakeItOffline-Windows-x64.zip\n";

        using var client = new HttpClient(new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.AbsoluteUri.EndsWith("SHA256SUMS.txt"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(checksumsContent) };

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) };
        }));

        var service = new AppUpdateService(
            new AppSettings(),
            client,
            currentVersionProvider: () => "0.3.3-beta",
            assetNameProvider: () => "MakeItOffline-Windows-x64.zip",
            executableNameProvider: () => "MakeItOffline.Avalonia.exe",
            installDirectoryProvider: () => _installDir,
            updatesRootProvider: () => _updatesRoot);

        var check = AppUpdateCheckResult.Available(
            currentVersion: "0.3.3-beta",
            latestVersion: "0.3.4-beta",
            tagName: "v0.3.4-beta",
            assetName: "MakeItOffline-Windows-x64.zip",
            downloadUrl: "https://example.test/MakeItOffline-Windows-x64.zip",
            checksumUrl: "https://example.test/SHA256SUMS.txt",
            expectedSha256: null,
            releasePageUrl: "https://example.test/releases/v0.3.4-beta",
            releaseNotes: null,
            releaseDate: null,
            isPrerelease: true,
            assetSizeBytes: zipBytes.Length);

        var staged = await service.DownloadAndStageUpdateAsync(check);

        staged.Should().BeNull();
        service.LastErrorMessage.Should().Contain("checksum");
        Directory.GetFiles(_updatesRoot, "*.zip", SearchOption.AllDirectories).Should().BeEmpty();
    }

    [Fact]
    public void ConsumePendingUpdateResult_ShouldReadDeleteMarkerAndCleanStaging()
    {
        var oldStaging = Directory.CreateDirectory(Path.Combine(_updatesRoot, "staging-0.3.4-beta-old")).FullName;
        File.WriteAllText(Path.Combine(oldStaging, "temp.txt"), "cleanup-me");

        var markerPath = Path.Combine(_updatesRoot, AppUpdateService.ResultMarkerFileName);
        File.WriteAllText(markerPath, JsonSerializer.Serialize(new AppUpdateApplyResult
        {
            Success = true,
            TargetVersion = "0.3.4-beta",
            FromVersion = "0.3.3-beta",
            StagingDirectory = oldStaging,
            TimestampUtc = DateTime.UtcNow
        }));

        var service = new AppUpdateService(
            new AppSettings(),
            httpClient: null,
            currentVersionProvider: () => "0.3.4-beta",
            assetNameProvider: () => "MakeItOffline-Windows-x64.zip",
            executableNameProvider: () => "MakeItOffline.Avalonia.exe",
            installDirectoryProvider: () => _installDir,
            updatesRootProvider: () => _updatesRoot);

        var result = service.ConsumePendingUpdateResult(updatePending: false);

        result.Should().NotBeNull();
        result!.Success.Should().BeTrue();
        result.TargetVersion.Should().Be("0.3.4-beta");
        File.Exists(markerPath).Should().BeFalse();
        Directory.Exists(oldStaging).Should().BeFalse();
    }

    [Theory]
    // A success left from an earlier update (the updater writes it once the new version is up, so it can wait on disk
    // until a later start): this version is not the one it names
    [InlineData(true, "0.3.54-beta", "0.3.53-beta")]
    // A failure whose previous version is not the one that runs now
    [InlineData(false, "0.3.55-beta", "0.3.54-beta")]
    public void ConsumePendingUpdateResult_FromAnEarlierUpdate_IsRemovedAndNotReported(bool success, string target, string from)
    {
        var markerPath = WriteMarker(success, target, from);
        var service = CreateServiceForVersion("1.0.0-beta.2");

        service.ConsumePendingUpdateResult(updatePending: false).Should().BeNull();
        File.Exists(markerPath).Should().BeFalse();
    }

    [Theory]
    [InlineData(true, "1.0.0-beta.2", "0.3.54-beta")]
    [InlineData(true, "v1.0.0-beta.2", "0.3.54-beta")]
    [InlineData(false, "1.0.0-beta.3", "1.0.0-beta.2")]
    public void ConsumePendingUpdateResult_ForTheVersionThatRuns_IsReported(bool success, string target, string from)
    {
        WriteMarker(success, target, from);
        var service = CreateServiceForVersion("1.0.0-beta.2");

        var result = service.ConsumePendingUpdateResult(updatePending: false);

        result.Should().NotBeNull();
        result!.Success.Should().Be(success);
    }

    private string WriteMarker(bool success, string target, string from)
    {
        var markerPath = Path.Combine(_updatesRoot, AppUpdateService.ResultMarkerFileName);
        File.WriteAllText(markerPath, JsonSerializer.Serialize(new AppUpdateApplyResult
        {
            Success = success,
            TargetVersion = target,
            FromVersion = from,
            ErrorMessage = success ? null : "failed",
            TimestampUtc = DateTime.UtcNow
        }));
        return markerPath;
    }

    private AppUpdateService CreateServiceForVersion(string version) => new(
        new AppSettings(),
        httpClient: null,
        currentVersionProvider: () => version,
        assetNameProvider: () => "Jo3ba-Windows-x64.zip",
        executableNameProvider: () => "Jo3ba.exe",
        installDirectoryProvider: () => _installDir,
        updatesRootProvider: () => _updatesRoot);

    [Fact]
    public void ConsumePendingUpdateResult_WhileTheUpdaterWaitsForThisStart_KeepsItsStagingAndBackups()
    {
        // The updater runs from the staging folder and keeps the previous version's files there until this start
        // says that it is up; removing them would leave a rollback without the files to put back
        var staging = Directory.CreateDirectory(Path.Combine(_updatesRoot, "staging-0.3.51-beta-active")).FullName;
        var backup = Directory.CreateDirectory(Path.Combine(staging, "backup")).FullName;
        File.WriteAllText(Path.Combine(backup, "MakeItOffline.Avalonia.exe"), "previous");

        var service = new AppUpdateService(
            new AppSettings(),
            httpClient: null,
            currentVersionProvider: () => "0.3.51-beta",
            assetNameProvider: () => "Jo3ba-Windows-x64.zip",
            executableNameProvider: () => "Jo3ba.exe",
            installDirectoryProvider: () => _installDir,
            updatesRootProvider: () => _updatesRoot);

        service.ConsumePendingUpdateResult(updatePending: true).Should().BeNull();
        File.ReadAllText(Path.Combine(backup, "MakeItOffline.Avalonia.exe")).Should().Be("previous");

        // A later start, once the update is finished, tidies up
        service.ConsumePendingUpdateResult(updatePending: false);
        Directory.Exists(staging).Should().BeFalse();
    }

    [Fact]
    public void ParseChecksumForAsset_ShouldMatchStandardSha256SumsFormats()
    {
        var hash1 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        var hash2 = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";
        var content = $"""
            {hash1}  MakeItOffline-Windows-x64.zip
            {hash2} *MakeItOffline-Linux-x64.tar.gz
            """;

        AppUpdateService.ParseChecksumForAsset(content, "MakeItOffline-Windows-x64.zip").Should().Be(hash1);
        AppUpdateService.ParseChecksumForAsset(content, "MakeItOffline-Linux-x64.tar.gz").Should().Be(hash2);
        AppUpdateService.ParseChecksumForAsset(content, "MakeItOffline-macOS-arm64.tar.gz").Should().BeNull();
    }

    [Fact]
    public async Task DownloadAndStageUpdateAsync_WithoutAnyChecksum_ShouldFailClosed()
    {
        var zipBytes = CreateReleaseZip("MakeItOffline.Avalonia.exe", "unverified");
        using var client = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) }));

        var service = new AppUpdateService(
            new AppSettings(),
            client,
            currentVersionProvider: () => "0.3.3-beta",
            assetNameProvider: () => "MakeItOffline-Windows-x64.zip",
            executableNameProvider: () => "MakeItOffline.Avalonia.exe",
            installDirectoryProvider: () => _installDir,
            updatesRootProvider: () => _updatesRoot);

        var check = AppUpdateCheckResult.Available(
            currentVersion: "0.3.3-beta",
            latestVersion: "0.3.4-beta",
            tagName: "v0.3.4-beta",
            assetName: "MakeItOffline-Windows-x64.zip",
            downloadUrl: "https://example.test/MakeItOffline-Windows-x64.zip",
            checksumUrl: null,
            expectedSha256: null,
            releasePageUrl: "https://github.com/Hamza-Labs-Core/Jo3ba/releases/tag/v0.3.4-beta",
            releaseNotes: null,
            releaseDate: null,
            isPrerelease: true,
            assetSizeBytes: zipBytes.Length);

        var staged = await service.DownloadAndStageUpdateAsync(check);

        staged.Should().BeNull();
        service.LastErrorMessage.Should().Contain("SHA-256");
    }

    [Theory]
    [InlineData("https://github.com/Hamza-Labs-Core/Jo3ba/releases/tag/v0.3.4-beta", true)]
    [InlineData("file:///C:/Windows/System32/calc.exe", false)]
    [InlineData("http://evil.example.com/release", false)]
    [InlineData("javascript:alert(1)", false)]
    public void IsSafeReleaseUrl_ShouldRejectUntrustedUrls(string url, bool expected)
    {
        AppUpdateService.IsSafeReleaseUrl(url).Should().Be(expected);
    }

    [Theory]
    [InlineData(true, "Jo3ba-Windows-x64.zip", "https://example.test/new.zip")]
    [InlineData(false, "MakeItOffline-Windows-x64.zip", "https://example.test/old.zip")]
    public async Task CheckForUpdatesAsync_PrefersTheJo3baArchive_AndTakesTheOldNameWhenItIsTheOnlyOne(
        bool hasJo3baArchive, string expectedAsset, string expectedUrl)
    {
        var settings = new AppSettings();
        settings.Update.IncludePrereleases = true;
        var newAsset = hasJo3baArchive
            ? """{ "name": "Jo3ba-Windows-x64.zip", "browser_download_url": "https://example.test/new.zip", "size": 300 },"""
            : string.Empty;
        // The old name comes last, so taking it would replace the Jo3ba archive if the order decided
        var releasesJson = $$"""
        [
          {
            "tag_name": "v0.3.51-beta",
            "prerelease": true,
            "html_url": "https://github.com/Hamza-Labs-Core/Jo3ba/releases/tag/v0.3.51-beta",
            "assets": [
              {{newAsset}}
              { "name": "MakeItOffline-Windows-x64.zip", "browser_download_url": "https://example.test/old.zip", "size": 200 },
              { "name": "Jo3ba-Linux-x64.tar.gz", "browser_download_url": "https://example.test/linux.tar.gz", "size": 100 }
            ]
          }
        ]
        """;

        using var client = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(releasesJson, Encoding.UTF8, "application/json") }));
        var service = new AppUpdateService(
            settings,
            client,
            currentVersionProvider: () => "0.3.50-beta",
            assetNameProvider: () => "Jo3ba-Windows-x64.zip",
            executableNameProvider: () => "Jo3ba.exe",
            installDirectoryProvider: () => _installDir,
            updatesRootProvider: () => _updatesRoot);

        var result = await service.CheckForUpdatesAsync();

        result.UpdateAvailable.Should().BeTrue();
        result.AssetName.Should().Be(expectedAsset);
        result.DownloadUrl.Should().Be(expectedUrl);
    }

    [Fact]
    public void AssetAndProgramNames_AreJo3ba_WithTheOldNamesAsFallback()
    {
        AppUpdateService.LegacyAssetName("Jo3ba-Linux-x64.tar.gz").Should().Be("MakeItOffline-Linux-x64.tar.gz");
        AppUpdateService.LegacyAssetName("MakeItOffline-Linux-x64.tar.gz").Should().BeNull();
        AppUpdateService.GetExecutableName().Should().StartWith("Jo3ba");
        AppUpdateService.LegacyExecutableNameFor("Jo3ba.exe").Should().Be("MakeItOffline.Avalonia.exe");
        AppUpdateService.LegacyExecutableNameFor("Jo3ba").Should().Be("MakeItOffline.Avalonia");
        if (AppUpdateService.GetPlatformAssetName() is { } asset)
            asset.Should().StartWith(AppUpdateService.AssetPrefix);
    }

    [Fact]
    public async Task DownloadAndStageUpdateAsync_WhenTheArchiveHasOnlyTheOldProgramName_StagesIt()
    {
        var zipBytes = CreateReleaseZip("MakeItOffline.Avalonia.exe", "old-named-binary");
        var sha = ComputeSha256Hex(zipBytes);
        using var client = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) }));
        var service = new AppUpdateService(
            new AppSettings(),
            client,
            currentVersionProvider: () => "0.3.50-beta",
            assetNameProvider: () => "Jo3ba-Windows-x64.zip",
            executableNameProvider: () => "Jo3ba.exe",
            installDirectoryProvider: () => _installDir,
            updatesRootProvider: () => _updatesRoot);

        var check = AppUpdateCheckResult.Available(
            currentVersion: "0.3.50-beta",
            latestVersion: "0.3.51-beta",
            tagName: "v0.3.51-beta",
            assetName: "MakeItOffline-Windows-x64.zip",
            downloadUrl: "https://example.test/MakeItOffline-Windows-x64.zip",
            checksumUrl: null,
            expectedSha256: sha,
            releasePageUrl: null,
            releaseNotes: null,
            releaseDate: DateTime.UtcNow,
            isPrerelease: true,
            assetSizeBytes: zipBytes.Length);

        var staged = await service.DownloadAndStageUpdateAsync(check);

        staged.Should().NotBeNull();
        staged!.ExecutableName.Should().Be("MakeItOffline.Avalonia.exe");
        File.ReadAllText(staged.StagedExecutablePath).Should().Be("old-named-binary");
    }
}
