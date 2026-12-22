using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace MakeItOffline.Avalonia.Services;

/// <summary>What installing yt-dlp did.</summary>
public sealed record YtDlpInstallResult(bool Success, string? ExecutablePath, string Message);

/// <summary>
/// Downloads the latest yt-dlp release from its GitHub page into the app's tools folder (the first-run setup, ST7).
/// yt-dlp publishes one program per system, so there is nothing to unpack.
/// </summary>
public sealed class YtDlpInstallerService
{
    /// <summary>Where yt-dlp's latest release files are served.</summary>
    public const string LatestDownloadUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/";

    /// <summary>The release's list of SHA-256 checksums.</summary>
    internal const string ChecksumsFile = "SHA2-256SUMS";

    private readonly HttpClient _httpClient;
    private readonly ILoggerService _logger;

    public YtDlpInstallerService(HttpClient? httpClient = null, ILoggerService? logger = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        if (!_httpClient.DefaultRequestHeaders.Contains("User-Agent"))
            _httpClient.DefaultRequestHeaders.Add("User-Agent", "Jo3ba");
        _logger = logger ?? LoggerService.ForContext<YtDlpInstallerService>();
    }

    /// <summary>The folder yt-dlp is installed in.</summary>
    public static string DefaultToolsDirectory => Path.Combine(AppPaths.LocalDataFolder, "tools", "yt-dlp");

    /// <summary>
    /// The release file for a system and processor, or null when yt-dlp publishes none (then Python's
    /// <c>pip install yt-dlp</c> or the system's packages are the way).
    /// </summary>
    public static string? AssetFor(OSPlatform platform, Architecture architecture)
    {
        if (platform == OSPlatform.Windows)
        {
            return architecture switch
            {
                Architecture.X64 => "yt-dlp.exe",
                Architecture.X86 => "yt-dlp_x86.exe",
                Architecture.Arm64 => "yt-dlp_arm64.exe",
                _ => null
            };
        }

        if (platform == OSPlatform.Linux)
        {
            return architecture switch
            {
                Architecture.X64 => "yt-dlp_linux",
                Architecture.Arm64 => "yt-dlp_linux_aarch64",
                Architecture.Arm => "yt-dlp_linux_armv7l",
                _ => null
            };
        }

        // One universal program for Intel and Apple Silicon
        if (platform == OSPlatform.OSX)
            return architecture is Architecture.X64 or Architecture.Arm64 ? "yt-dlp_macos" : null;

        return null;
    }

    /// <summary>The name the program is saved under: yt-dlp.exe on Windows, yt-dlp elsewhere.</summary>
    public static string ProgramName(OSPlatform platform) => platform == OSPlatform.Windows ? "yt-dlp.exe" : "yt-dlp";

    /// <summary>Where <see cref="InstallAsync(string?, CancellationToken)"/> puts yt-dlp on this computer.</summary>
    public static string InstalledProgramPath =>
        Path.Combine(DefaultToolsDirectory, OperatingSystem.IsWindows() ? "yt-dlp.exe" : "yt-dlp");

    /// <summary>Downloads the latest yt-dlp for this computer into <paramref name="targetDirectory"/>.</summary>
    public async Task<YtDlpInstallResult> InstallAsync(string? targetDirectory = null, CancellationToken cancellationToken = default)
    {
        var platform = OperatingSystem.IsWindows() ? OSPlatform.Windows
            : OperatingSystem.IsLinux() ? OSPlatform.Linux
            : OperatingSystem.IsMacOS() ? OSPlatform.OSX
            : OSPlatform.Create("UNKNOWN");
        return await InstallAsync(platform, RuntimeInformation.OSArchitecture, targetDirectory, cancellationToken);
    }

    internal async Task<YtDlpInstallResult> InstallAsync(
        OSPlatform platform, Architecture architecture, string? targetDirectory, CancellationToken cancellationToken)
    {
        var asset = AssetFor(platform, architecture);
        if (asset == null)
        {
            _logger.LogWarning("yt-dlp publishes no program for {Platform}/{Arch}", platform, architecture);
            return new YtDlpInstallResult(false, null, Loc.F("Welcome.NoYtDlpBuild", architecture));
        }

        var folder = string.IsNullOrWhiteSpace(targetDirectory) ? DefaultToolsDirectory : targetDirectory;
        var target = Path.Combine(folder, ProgramName(platform));
        var partial = target + ".part";
        var url = LatestDownloadUrl + asset;
        _logger.LogInformation("Installing yt-dlp: downloading {Url} to {Path}", url, target);

        try
        {
            Directory.CreateDirectory(folder);
            using (var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                response.EnsureSuccessStatusCode();
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var file = File.Create(partial);
                await stream.CopyToAsync(file, cancellationToken);
            }

            if (new FileInfo(partial).Length == 0)
            {
                File.Delete(partial);
                _logger.LogWarning("The yt-dlp download from {Url} was empty", url);
                return new YtDlpInstallResult(false, null, Loc.T("Welcome.YtDlpDownloadEmpty"));
            }

            var sums = await _httpClient.GetStringAsync(LatestDownloadUrl + ChecksumsFile, cancellationToken);
            var expected = ChecksumOf(sums, asset);
            string actual;
            await using (var file = File.OpenRead(partial))
                actual = Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken));
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(partial);
                _logger.LogError("The yt-dlp download does not match its published checksum: Asset={Asset}, Expected={Expected}, Actual={Actual}",
                    asset, expected ?? "(none)", actual);
                return new YtDlpInstallResult(false, null, Loc.F("Welcome.YtDlpInstallFailed", "the file does not match yt-dlp's published checksum"));
            }

            File.Move(partial, target, overwrite: true);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(target,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }

            _logger.LogInformation("yt-dlp installed at {Path}", target);
            return new YtDlpInstallResult(true, target, Loc.F("Welcome.YtDlpInstalled", target));
        }
        catch (OperationCanceledException)
        {
            TryDelete(partial);
            _logger.LogInformation("yt-dlp install cancelled");
            return new YtDlpInstallResult(false, null, Loc.T("Welcome.InstallCancelled"));
        }
        catch (Exception ex)
        {
            TryDelete(partial);
            _logger.LogError(ex, "Could not install yt-dlp from {Url}", url);
            return new YtDlpInstallResult(false, null, Loc.F("Welcome.YtDlpInstallFailed", ex.Message));
        }
    }

    /// <summary>The checksum of one file in a "hash  name" list, or null.</summary>
    internal static string? ChecksumOf(string sums, string asset) => sums
        .Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        .FirstOrDefault(parts => parts.Length == 2 && parts[1].TrimStart('*') == asset)?[0];

    private void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex)
        {
            _logger.LogDebug("Could not remove {Path}: {Message}", path, ex.Message);
        }
    }
}
