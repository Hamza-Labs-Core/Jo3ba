using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Cli.Tests;

[Collection(AppCollection.Name)]
public sealed class AppUpdateTests(AppFixture app)
{
    [Fact]
    public async Task SelfUpdate_ShouldCheckDownloadVerifyAndStageFromSettings()
    {
        var assetName = AppUpdateService.GetPlatformAssetName();
        assetName.Should().NotBeNull("CI and developer hosts should match a published platform asset");
        var exeName = AppUpdateService.GetExecutableName();
        var archiveBytes = CreatePlatformArchive(assetName!, exeName, "staged-v9.9.9-beta");
        var sha = Convert.ToHexString(SHA256.HashData(archiveBytes)).ToLowerInvariant();

        await using var server = StartMockReleaseServer(assetName!, archiveBytes, $"{sha}  {assetName}\n", "v9.9.9-beta");
        await using var other = await app.StartOtherAsync(
            settings =>
            {
                settings.Update.CheckForAppUpdatesOnStartup = false;
                settings.Update.IncludePrereleases = true;
            },
            new Dictionary<string, string?>
            {
                [AppUpdateService.ReleasesApiOverrideVariable] = server.ReleasesUrl
            });

        await other.RunAsync("open", "settings", "Tools");
        await other.RunAsync("click", "button:Check for App Updates");
        await AppFixture.EventuallyAsync(
            async () => (await other.RunAsync("text")).Contains("v9.9.9-beta"),
            "Settings shows v9.9.9-beta update available");

        await other.RunAsync("click", "button:Download Update");
        await AppFixture.EventuallyAsync(
            async () => (await other.RunAsync("text")).Contains("Restart & Update"),
            "Update is verified, staged, and Restart & Update button appears");
    }

    [Fact]
    public async Task SelfUpdate_ShouldCheckDownloadAndStageFromTheAboutWindow_AndSettingsShowsTheSame()
    {
        var assetName = AppUpdateService.GetPlatformAssetName()!;
        var exeName = AppUpdateService.GetExecutableName();
        var archiveBytes = CreatePlatformArchive(assetName, exeName, "staged-from-about-v9.9.9-beta");
        var sha = Convert.ToHexString(SHA256.HashData(archiveBytes)).ToLowerInvariant();

        await using var server = StartMockReleaseServer(assetName, archiveBytes, $"{sha}  {assetName}\n", "v9.9.9-beta");
        await using var other = await app.StartOtherAsync(
            settings =>
            {
                settings.Update.CheckForAppUpdatesOnStartup = false;
                settings.Update.IncludePrereleases = true;
            },
            new Dictionary<string, string?>
            {
                [AppUpdateService.ReleasesApiOverrideVariable] = server.ReleasesUrl
            });

        await other.RunAsync("menu", "More options", "About");
        await other.RunAsync("click", "button:Check for App Updates");
        await AppFixture.EventuallyAsync(
            async () => (await other.RunAsync("text")).Contains("v9.9.9-beta"),
            "About shows v9.9.9-beta update available");

        await other.RunAsync("click", "button:Download Update");
        await AppFixture.EventuallyAsync(
            async () => (await other.RunAsync("text")).Contains("Restart & Update"),
            "the update is verified and staged, and About offers Restart & Update");
        await other.RunAsync("click", "button:Close");

        // Settings shares the same update, so it offers Restart & Update too
        await other.RunAsync("open", "settings", "Tools");
        (await other.RunAsync("text")).Should().Contain("Restart & Update");
    }

    [Fact]
    public async Task SelfUpdate_WhenChecksumMismatches_ShouldShowErrorToastAndTerminalOutput()
    {
        var assetName = AppUpdateService.GetPlatformAssetName()!;
        var exeName = AppUpdateService.GetExecutableName();
        var archiveBytes = CreatePlatformArchive(assetName, exeName, "corrupted-binary");
        var badSha = new string('f', 64);

        await using var server = StartMockReleaseServer(assetName, archiveBytes, $"{badSha}  {assetName}\n", "v9.9.9-beta");
        await using var other = await app.StartOtherAsync(
            settings =>
            {
                settings.Update.CheckForAppUpdatesOnStartup = false;
                settings.Update.IncludePrereleases = true;
            },
            new Dictionary<string, string?>
            {
                [AppUpdateService.ReleasesApiOverrideVariable] = server.ReleasesUrl
            });

        await other.RunAsync("open", "settings", "Tools");
        await other.RunAsync("click", "button:Check for App Updates");
        await AppFixture.EventuallyAsync(
            async () => (await other.RunAsync("text")).Contains("v9.9.9-beta"),
            "Update available appears");

        await other.RunAsync("click", "button:Download Update");
        await other.RunAsync("click", "button:Close");
        await AppFixture.EventuallyAsync(
            async () => (await other.RunAsync("text")).Contains("View update output"),
            "Error toast offers View update output");

        await other.RunAsync("click", "button:View update output");
        var text = await other.RunAsync("text");
        text.Should().Contain("Jo3ba update").And.Contain("checksum");
    }

    private static byte[] CreatePlatformArchive(string assetName, string executableName, string content)
    {
        using var ms = new MemoryStream();
        if (assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true);
            var entry = zip.CreateEntry(executableName);
            using var s = entry.Open();
            using var w = new StreamWriter(s, Encoding.UTF8);
            w.Write(content);
        }
        else
        {
            using var gz = new GZipStream(ms, CompressionMode.Compress, leaveOpen: true);
            using var tar = new TarWriter(gz, leaveOpen: true);
            var bytes = Encoding.UTF8.GetBytes(content);
            var entry = new PaxTarEntry(TarEntryType.RegularFile, executableName)
            {
                DataStream = new MemoryStream(bytes)
            };
            tar.WriteEntry(entry);
        }

        return ms.ToArray();
    }

    private static MockReleaseServer StartMockReleaseServer(string assetName, byte[] archiveBytes, string checksumsText, string tagName)
    {
        var port = GetFreePort();
        var baseUrl = $"http://127.0.0.1:{port}/";
        var listener = new HttpListener();
        listener.Prefixes.Add(baseUrl);
        listener.Start();

        var releasesJson = JsonSerializer.Serialize(new[]
        {
            new
            {
                tag_name = tagName,
                draft = false,
                prerelease = true,
                html_url = $"{baseUrl}release-page",
                body = "Mock self-update release notes",
                published_at = "2026-11-28T14:00:00Z",
                assets = new[]
                {
                    new
                    {
                        name = assetName,
                        browser_download_url = $"{baseUrl}assets/{assetName}",
                        size = archiveBytes.Length
                    },
                    new
                    {
                        name = AppUpdateService.ChecksumsAssetName,
                        browser_download_url = $"{baseUrl}assets/{AppUpdateService.ChecksumsAssetName}",
                        size = Encoding.UTF8.GetByteCount(checksumsText)
                    }
                }
            }
        });

        var cts = new CancellationTokenSource();
        var loop = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await listener.GetContextAsync();
                }
                catch
                {
                    break;
                }

                var path = ctx.Request.Url?.AbsolutePath ?? "/";
                byte[] payload;
                string contentType;
                if (path == "/releases")
                {
                    payload = Encoding.UTF8.GetBytes(releasesJson);
                    contentType = "application/json";
                }
                else if (path == $"/assets/{AppUpdateService.ChecksumsAssetName}")
                {
                    payload = Encoding.UTF8.GetBytes(checksumsText);
                    contentType = "text/plain";
                }
                else if (path == $"/assets/{assetName}")
                {
                    payload = archiveBytes;
                    contentType = "application/octet-stream";
                }
                else
                {
                    ctx.Response.StatusCode = 404;
                    ctx.Response.Close();
                    continue;
                }

                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = contentType;
                ctx.Response.ContentLength64 = payload.Length;
                await ctx.Response.OutputStream.WriteAsync(payload);
                ctx.Response.Close();
            }
        });

        return new MockReleaseServer(listener, cts, loop, $"{baseUrl}releases");
    }

    private static int GetFreePort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        var port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        tcp.Stop();
        return port;
    }

    private sealed class MockReleaseServer(HttpListener listener, CancellationTokenSource cts, Task loop, string releasesUrl) : IAsyncDisposable
    {
        public string ReleasesUrl { get; } = releasesUrl;

        public async ValueTask DisposeAsync()
        {
            cts.Cancel();
            listener.Stop();
            listener.Close();
            try { await loop; } catch { }
            cts.Dispose();
        }
    }
}
