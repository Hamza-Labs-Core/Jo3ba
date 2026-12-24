using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>Installing Streamlink's portable Windows build (DL61), without the network.</summary>
public sealed class StreamlinkInstallerServiceTests : IDisposable
{
    private const string Asset = "streamlink-8.6.3-1-py314-x86_64.zip";
    private const string Address = "https://github.com/streamlink/windows-builds/releases/download/8.6.3-1/" + Asset;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "Streamlink", Guid.NewGuid().ToString("N"));
    private string Folder => Path.Combine(_root, "streamlink");
    private string Program => Path.Combine(Folder, "bin", "streamlink.exe");

    public StreamlinkInstallerServiceTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public async Task Install_ShouldUnpackTheWholeBuild_AndNameItsProgram()
    {
        var result = await InstallAsync(Build("new"));

        result.Success.Should().BeTrue(result.Message);
        result.ExecutablePath.Should().Be(Program);
        File.ReadAllText(Program).Should().Be("new");
        File.Exists(Path.Combine(Folder, "pkgs", "streamlink", "__init__.py")).Should().BeTrue("the program needs its packages");
        LeftBehind().Should().BeEmpty();
    }

    [Fact]
    public async Task Update_ShouldReplaceTheOldCopy_AndKeepNoneOfItsFiles()
    {
        InstalledBefore();

        var result = await InstallAsync(Build("new"));

        result.Success.Should().BeTrue(result.Message);
        File.ReadAllText(Program).Should().Be("new");
        File.Exists(Path.Combine(Folder, "old.txt")).Should().BeFalse();
        LeftBehind().Should().BeEmpty();
    }

    [Theory]
    [InlineData("wrong digest")]
    [InlineData("no digest")]
    [InlineData("other address")]
    [InlineData("no program")]
    [InlineData("path outside")]
    [InlineData("no network")]
    public async Task AFailedInstall_ShouldKeepTheCopyThatIsThere(string problem)
    {
        InstalledBefore();
        var archive = problem switch
        {
            "no program" => Zip(("streamlink-8/readme.txt", "x")),
            "path outside" => Zip(("streamlink-8/bin/streamlink.exe", "new"), ("../../evil.txt", "x")),
            _ => Build("new")
        };

        var result = await InstallAsync(archive,
            digest: problem switch { "wrong digest" => new string('0', 64), "no digest" => "", _ => null },
            address: problem == "other address" ? "https://example.test/streamlink/windows-builds/releases/download/" + Asset : Address,
            offline: problem == "no network");

        result.Success.Should().BeFalse();
        result.ExecutablePath.Should().BeNull();
        result.Message.Should().NotBeNullOrWhiteSpace();
        File.ReadAllText(Program).Should().Be("old");
        LeftBehind().Should().BeEmpty();
    }

    [Fact]
    public async Task Update_WhileStreamlinkRuns_ShouldBeRefused_AndTouchNothing()
    {
        InstalledBefore();
        using var running = RunInstalled();

        var result = await InstallAsync(Build("new"));

        result.Success.Should().BeFalse();
        result.Message.Should().Be(Loc.T("Settings.Tools.StreamlinkRunning"));
        File.Exists(Path.Combine(Folder, "old.txt")).Should().BeTrue();
        LeftBehind().Should().BeEmpty();
    }

    [Fact]
    public async Task Install_ShouldRemoveWhatEarlierInstallsLeft_AndNothingElse()
    {
        var left = Directory.CreateDirectory($"{Folder}.{Guid.NewGuid():N}").FullName;
        File.WriteAllText(Path.Combine(left, "streamlink.zip"), "x");
        var mine = Directory.CreateDirectory(Folder + ".mine").FullName;

        (await InstallAsync(Build("new"))).Success.Should().BeTrue();

        LeftBehind().Should().Equal(mine);
    }

    [Fact]
    public async Task WhenNeitherCopyCanBeMovedIn_TheOldOneShouldBeKept_AndNotBeRemovedByAFailedInstall()
    {
        InstalledBefore();
        // The old copy is moved away, then nothing can be moved to its place
        void Move(string from, string to)
        {
            if (to == Folder)
                throw new IOException("in use");
            Directory.Move(from, to);
        }

        (await InstallAsync(Build("new"), move: Move)).Success.Should().BeFalse();
        KeptCopy().Should().Be("old");

        (await InstallAsync(Build("new"), offline: true)).Success.Should().BeFalse();
        KeptCopy().Should().Be("old");

        (await InstallAsync(Build("new"))).Success.Should().BeTrue();
        LeftBehind().Should().BeEmpty();

        string KeptCopy() => File.ReadAllText(Path.Combine(LeftBehind().Should().ContainSingle().Subject, "previous", "bin", "streamlink.exe"));
    }

    [Fact]
    public async Task OnOtherSystems_ShouldSayHowToInstallIt_WithoutAskingTheNetwork()
    {
        var asked = false;
        using var http = new HttpClient(new Stub(_ =>
        {
            asked = true;
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        var result = await new StreamlinkInstallerService(http, new Mock<ILoggerService>().Object)
            .InstallOrUpdateAsync(false, Architecture.X64, Folder, CancellationToken.None);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("brew install streamlink").And.Contain("pipx");
        asked.Should().BeFalse();
    }

    [Fact]
    public void SelectReleaseAsset_ShouldTakeThePortableBuildOfA64BitWindows()
    {
        var json = $$"""
            { "assets": [
              { "name": "streamlink-8.6.3-1-py314-x86_64.exe", "browser_download_url": "https://x/installer" },
              { "name": "{{Asset}}", "browser_download_url": "{{Address}}" } ] }
            """;

        StreamlinkInstallerService.SelectReleaseAsset(json, Architecture.X64).Should().Be((Asset, Address));
        StreamlinkInstallerService.SelectReleaseAsset(json, Architecture.Arm64).Should().Be((Asset, Address));
        StreamlinkInstallerService.SelectReleaseAsset(json, Architecture.X86).Should().BeNull();
        StreamlinkInstallerService.SelectReleaseAsset("{}", Architecture.X64).Should().BeNull();
    }

    [Fact]
    public async Task TheInstalledProgram_ShouldBeWhatTheStreamlinkDownloaderRuns()
    {
        var result = await InstallAsync(Build("new"));
        var settings = new AppSettings();
        settings.Download.ExternalDownloader = "streamlink";
        settings.Download.StreamlinkPath = result.ExecutablePath;
        // Installed on Windows only, where a file needs no such mark to be run
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(Program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        ExternalDownloaderDetector.FindStreamlink(settings).Should().Be(Program);
    }

    private async Task<StreamlinkInstallResult> InstallAsync(byte[] archive, string? digest = null, string address = Address, bool offline = false, Action<string, string>? move = null)
    {
        digest ??= Convert.ToHexString(SHA256.HashData(archive)).ToLowerInvariant();
        var digestField = digest.Length == 0 ? "" : $", \"digest\": \"sha256:{digest}\"";
        var json = $"{{ \"assets\": [ {{ \"name\": \"{Asset}\", \"browser_download_url\": \"{address}\"{digestField} }} ] }}";
        using var http = new HttpClient(new Stub(request =>
        {
            if (offline)
                throw new HttpRequestException("No such host is known");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = request.RequestUri!.ToString() == StreamlinkInstallerService.LatestReleaseApiUrl
                    ? new StringContent(json)
                    : new ByteArrayContent(archive)
            };
        }));
        return await new StreamlinkInstallerService(http, new Mock<ILoggerService>().Object) { MoveFolder = move ?? Directory.Move }
            .InstallOrUpdateAsync(true, Architecture.X64, Folder, CancellationToken.None);
    }

    private void InstalledBefore()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Program)!);
        File.WriteAllText(Program, "old");
        File.WriteAllText(Path.Combine(Folder, "old.txt"), "old");
    }

    /// <summary>Really runs the installed program on Windows; elsewhere it is held open, which counts the same.</summary>
    private IDisposable RunInstalled()
    {
        if (!OperatingSystem.IsWindows())
            return new FileStream(Program, FileMode.Open, FileAccess.Read, FileShare.Read);

        File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), Program, overwrite: true);
        return new Running(Process.Start(new ProcessStartInfo(Program, "-n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!);
    }

    private sealed class Running(Process process) : IDisposable
    {
        public void Dispose()
        {
            process.Kill();
            process.WaitForExit();
            process.Dispose();
        }
    }

    /// <summary>Anything beside the installed copy: work folders, or a file that left the archive's folder.</summary>
    private string[] LeftBehind() => Directory.GetFileSystemEntries(_root).Where(e => e != Folder).ToArray();

    private static byte[] Build(string program) => Zip(
        ("streamlink-8.6.3-1-py314-x86_64/bin/streamlink.exe", program),
        ("streamlink-8.6.3-1-py314-x86_64/pkgs/streamlink/__init__.py", ""));

    private static byte[] Zip(params (string Name, string Text)[] entries)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in entries)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(text);
            }
        }

        return stream.ToArray();
    }

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(answer(request));
    }
}
