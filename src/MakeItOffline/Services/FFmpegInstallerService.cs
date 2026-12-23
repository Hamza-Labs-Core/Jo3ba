using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Outcome of an FFmpeg install or update attempt.
/// </summary>
public sealed record FFmpegInstallResult(
    bool Success,
    string? ExecutablePath,
    string? Version,
    string Message);

/// <summary>
/// Detects installed FFmpeg versions and downloads/extracts official static FFmpeg builds into the app tools folder.
/// </summary>
public sealed partial class FFmpegInstallerService
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/yt-dlp/FFmpeg-Builds/releases/latest";

    /// <summary>
    /// The downloaders to choose from. youtube-dl runs without yt-dlp's own options (see <see cref="DownloaderChoice"/>);
    /// any other program can be typed or chosen.
    /// </summary>
    public static IReadOnlyList<string> DownloaderPresets { get; } =
    [
        "yt-dlp",
        "yt-dlp_x86",
        "youtube-dl"
    ];

    private readonly HttpClient _httpClient;
    private readonly ILoggerService _logger;

    public FFmpegInstallerService(HttpClient? httpClient = null, ILoggerService? logger = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        if (!_httpClient.DefaultRequestHeaders.Contains("User-Agent"))
        {
            _httpClient.DefaultRequestHeaders.Add("User-Agent", "Jo3ba");
        }
        _logger = logger ?? LoggerService.ForContext<FFmpegInstallerService>();
    }

    /// <summary>
    /// Where the app installs FFmpeg: in the data folder, unless an older version already installed it in
    /// <c>&lt;LocalRoot&gt;/MakeItOffline</c> (that folder is never moved, so the path in the settings stays right).
    /// </summary>
    public static string DefaultToolsDirectory
    {
        get
        {
            var current = Path.Combine(AppPaths.LocalDataFolder, "tools", "ffmpeg");
            var older = Path.Combine(AppPaths.LocalRoot, AppPaths.OlderLegacyFolderName, "tools", "ffmpeg");
            return !Directory.Exists(current) && Directory.Exists(older) ? older : current;
        }
    }

    [GeneratedRegex(@"ffmpeg\s+version\s+(?<ver>[^\s]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex VersionRegex();

    /// <summary>Parses the version token from the first line of <c>ffmpeg -version</c>.</summary>
    public static string? ParseVersionLine(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return null;

        var match = VersionRegex().Match(output);
        if (match.Success)
            return match.Groups["ver"].Value.Trim();

        var firstLine = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        return string.IsNullOrWhiteSpace(firstLine) ? null : firstLine;
    }

    /// <summary>Runs <c>ffmpeg -version</c> and returns the parsed version, or null if unavailable.</summary>
    public async Task<string?> GetInstalledVersionAsync(string? configuredPath, CancellationToken cancellationToken = default)
    {
        var exe = string.IsNullOrWhiteSpace(configuredPath) ? "ffmpeg" : configuredPath.Trim();
        _logger.LogDebug("Checking installed FFmpeg version using path: {Path}", exe);

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = "-version",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(startInfo);
            if (process == null)
                return null;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

            var stdout = await process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            await process.WaitForExitAsync(timeoutCts.Token);

            if (process.ExitCode != 0)
                return null;

            var version = ParseVersionLine(stdout);
            _logger.LogInformation("Detected FFmpeg version {Version} at {Path}", version ?? "(unknown)", exe);
            return version;
        }
        catch (Exception ex)
        {
            _logger.LogDebug("FFmpeg not detected at {Path}: {Message}", exe, ex.Message);
            return null;
        }
    }

    /// <summary>Selects the best download URL from a GitHub release JSON response for the given platform and CPU architecture.</summary>
    public static (string? AssetName, string? DownloadUrl) SelectReleaseAsset(
        string releaseJson,
        OSPlatform platform,
        Architecture architecture)
    {
        using var doc = JsonDocument.Parse(releaseJson);
        if (!doc.RootElement.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return (null, null);

        var candidates = new List<(string Name, string Url)>();
        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
            var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
            if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(url))
                candidates.Add((name, url));
        }

        string[] preferredSuffixes;
        if (platform == OSPlatform.Windows)
        {
            preferredSuffixes = architecture == Architecture.Arm64
                ? ["winarm64-gpl.zip", "winarm64-lgpl.zip", "win64-gpl.zip"]
                : ["win64-gpl.zip", "win64-lgpl.zip"];
        }
        else if (platform == OSPlatform.Linux)
        {
            preferredSuffixes = architecture == Architecture.Arm64
                ? ["linuxarm64-gpl.tar.xz", "linuxarm64-lgpl.tar.xz"]
                : ["linux64-gpl.tar.xz", "linux64-lgpl.tar.xz"];
        }
        else if (platform == OSPlatform.OSX)
        {
            preferredSuffixes = architecture == Architecture.Arm64
                ? ["macos-arm64.zip", "osx-arm64.zip", "macos64.zip", "macos.zip"]
                : ["macos-x64.zip", "osx-x64.zip", "macos64.zip", "macos.zip"];
        }
        else
        {
            return (null, null);
        }

        foreach (var suffix in preferredSuffixes)
        {
            // Prefer non-shared static builds (exclude "-shared-" variants when a static build exists)
            var exact = candidates.FirstOrDefault(c =>
                c.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
                !c.Name.Contains("shared", StringComparison.OrdinalIgnoreCase));
            if (exact.Url != null)
                return exact;

            var fallback = candidates.FirstOrDefault(c =>
                c.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
            if (fallback.Url != null)
                return fallback;
        }

        return (null, null);
    }

    /// <summary>
    /// Extracts <c>ffmpeg</c> (and <c>ffprobe</c> if present) from a ZIP archive into <paramref name="destinationDirectory"/>.
    /// Returns the full path to the extracted ffmpeg executable, or null if not found.
    /// </summary>
    public static string? ExtractFFmpegFromZip(string zipPath, string destinationDirectory, bool isWindows)
    {
        Directory.CreateDirectory(destinationDirectory);
        var fullDestRoot = Path.GetFullPath(destinationDirectory);
        var targetFfmpegName = isWindows ? "ffmpeg.exe" : "ffmpeg";
        var targetFfprobeName = isWindows ? "ffprobe.exe" : "ffprobe";
        string? extractedFfmpeg = null;

        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
                continue;

            var entryFileName = Path.GetFileName(entry.FullName);
            if (!string.Equals(entryFileName, targetFfmpegName, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(entryFileName, targetFfprobeName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var destinationPath = Path.GetFullPath(Path.Combine(fullDestRoot, entryFileName));
            if (!destinationPath.StartsWith(fullDestRoot, StringComparison.OrdinalIgnoreCase))
                continue;

            entry.ExtractToFile(destinationPath, overwrite: true);
            if (string.Equals(entryFileName, targetFfmpegName, StringComparison.OrdinalIgnoreCase))
                extractedFfmpeg = destinationPath;
        }

        return extractedFfmpeg;
    }

    /// <summary>
    /// Downloads and installs the latest static FFmpeg build for the current OS into <paramref name="targetDirectory"/>.
    /// </summary>
    public async Task<FFmpegInstallResult> InstallOrUpdateAsync(
        string? targetDirectory = null,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var platform = OperatingSystem.IsWindows()
            ? OSPlatform.Windows
            : OperatingSystem.IsLinux()
                ? OSPlatform.Linux
                : OperatingSystem.IsMacOS()
                    ? OSPlatform.OSX
                    : OSPlatform.Create("UNKNOWN");
        var arch = RuntimeInformation.OSArchitecture;
        var installDir = string.IsNullOrWhiteSpace(targetDirectory) ? DefaultToolsDirectory : targetDirectory;

        _logger.LogInformation("Starting FFmpeg install/update for {Platform}/{Arch} into {Dir}", platform, arch, installDir);
        progress?.Report("Checking latest FFmpeg release…");

        string releaseJson;
        try
        {
            using var response = await _httpClient.GetAsync(LatestReleaseApiUrl, cancellationToken);
            response.EnsureSuccessStatusCode();
            releaseJson = await response.Content.ReadAsStringAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch FFmpeg release metadata");
            return new FFmpegInstallResult(false, null, null, $"Could not fetch FFmpeg releases: {ex.Message}");
        }

        var (assetName, downloadUrl) = SelectReleaseAsset(releaseJson, platform, arch);
        if (string.IsNullOrWhiteSpace(downloadUrl) || string.IsNullOrWhiteSpace(assetName))
        {
            var hint = OperatingSystem.IsMacOS()
                ? "Automatic FFmpeg download is not published for macOS in FFmpeg-Builds. Install via `brew install ffmpeg` and browse to its path."
                : $"No compatible FFmpeg build found for {platform} ({arch}).";
            _logger.LogWarning("No FFmpeg release asset matched {Platform}/{Arch}", platform, arch);
            return new FFmpegInstallResult(false, null, null, hint);
        }

        if (!IsTrustedAssetUrl(downloadUrl))
        {
            _logger.LogError("The FFmpeg release names an unexpected download address: {Url}", downloadUrl);
            return new FFmpegInstallResult(false, null, null, "FFmpeg installation failed: the release names an unexpected download address.");
        }

        var tempArchive = Path.Combine(Path.GetTempPath(), $"mio-ffmpeg-{Guid.NewGuid():N}-{assetName}");
        try
        {
            progress?.Report($"Downloading {assetName}…");
            _logger.LogInformation("Downloading FFmpeg asset {Asset} from {Url}", assetName, downloadUrl);

            using (var downloadResponse = await _httpClient.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                downloadResponse.EnsureSuccessStatusCode();
                await using var stream = await downloadResponse.Content.ReadAsStreamAsync(cancellationToken);
                await using var fileStream = File.Create(tempArchive);
                await stream.CopyToAsync(fileStream, cancellationToken);
            }

            var digest = DigestOf(releaseJson, assetName);
            string actual;
            await using (var file = File.OpenRead(tempArchive))
                actual = "sha256:" + Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(file, cancellationToken));
            if (!actual.Equals(digest, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogError("The FFmpeg download does not match its published checksum: Asset={Asset}, Expected={Expected}, Actual={Actual}",
                    assetName, digest ?? "(none)", actual);
                return new FFmpegInstallResult(false, null, null, "FFmpeg installation failed: the download does not match its published checksum.");
            }

            progress?.Report("Extracting FFmpeg…");
            string? ffmpegExecutable;
            if (assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                ffmpegExecutable = ExtractFFmpegFromZip(tempArchive, installDir, OperatingSystem.IsWindows());
            }
            else if (assetName.EndsWith(".tar.xz", StringComparison.OrdinalIgnoreCase))
            {
                ffmpegExecutable = await ExtractFFmpegFromTarXzAsync(tempArchive, installDir, cancellationToken);
            }
            else
            {
                return new FFmpegInstallResult(false, null, null, $"Unsupported FFmpeg archive format: {assetName}");
            }

            if (string.IsNullOrWhiteSpace(ffmpegExecutable) || !File.Exists(ffmpegExecutable))
            {
                return new FFmpegInstallResult(false, null, null, "Downloaded archive did not contain an ffmpeg executable.");
            }

            if (!OperatingSystem.IsWindows())
            {
                try
                {
                    foreach (var program in new[] { ffmpegExecutable, Path.Combine(installDir, "ffprobe") }.Where(File.Exists))
                    {
                        File.SetUnixFileMode(
                            program,
                            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                            UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("Could not set execute permission on {Path}: {Message}", ffmpegExecutable, ex.Message);
                }
            }

            var version = await GetInstalledVersionAsync(ffmpegExecutable, cancellationToken);
            var msg = string.IsNullOrWhiteSpace(version)
                ? $"Installed FFmpeg to {ffmpegExecutable}."
                : $"Installed FFmpeg {version}.";
            _logger.LogInformation("FFmpeg installation succeeded: Path={Path}, Version={Version}", ffmpegExecutable, version ?? "(unknown)");
            return new FFmpegInstallResult(true, ffmpegExecutable, version, msg);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("FFmpeg installation cancelled by user");
            return new FFmpegInstallResult(false, null, null, "FFmpeg installation was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error installing FFmpeg from {Asset}", assetName);
            return new FFmpegInstallResult(false, null, null, $"FFmpeg installation failed: {ex.Message}");
        }
        finally
        {
            try
            {
                if (File.Exists(tempArchive))
                    File.Delete(tempArchive);
            }
            catch
            {
                // Best-effort cleanup of temp archive
            }
        }
    }

    /// <summary>The "sha256:…" GitHub gives for a release file, or null.</summary>
    internal static string? DigestOf(string releaseJson, string assetName)
    {
        using var doc = JsonDocument.Parse(releaseJson);
        foreach (var asset in doc.RootElement.GetProperty("assets").EnumerateArray())
        {
            if (asset.TryGetProperty("name", out var name) && name.GetString() == assetName)
                return asset.TryGetProperty("digest", out var digest) ? digest.GetString() : null;
        }

        return null;
    }

    /// <summary>A release file on GitHub, over https.</summary>
    internal static bool IsTrustedAssetUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host == "github.com" &&
        uri.AbsolutePath.Contains("/FFmpeg-Builds/releases/download/", StringComparison.OrdinalIgnoreCase);

    private async Task<string?> ExtractFFmpegFromTarXzAsync(string archivePath, string destinationDirectory, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(destinationDirectory);
        var stagingDir = Path.Combine(Path.GetTempPath(), $"mio-ffmpeg-extract-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "tar",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-xJf");
            psi.ArgumentList.Add(archivePath);
            psi.ArgumentList.Add("-C");
            psi.ArgumentList.Add(stagingDir);

            using var process = Process.Start(psi);
            if (process == null)
                return null;

            // Both are read while it runs: tar would wait for ever on a full pipe
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var error = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            await output;
            if (process.ExitCode != 0)
            {
                _logger.LogError("tar could not unpack FFmpeg (exit code {ExitCode}): {Error}", process.ExitCode, await error);
                return null;
            }

            string? ffmpegPath = null;
            foreach (var file in Directory.EnumerateFiles(stagingDir, "*", SearchOption.AllDirectories))
            {
                var name = Path.GetFileName(file);
                if (string.Equals(name, "ffmpeg", StringComparison.Ordinal) ||
                    string.Equals(name, "ffprobe", StringComparison.Ordinal))
                {
                    var dest = Path.Combine(destinationDirectory, name);
                    File.Copy(file, dest, overwrite: true);
                    if (name == "ffmpeg")
                        ffmpegPath = dest;
                }
            }

            return ffmpegPath;
        }
        finally
        {
            try
            {
                if (Directory.Exists(stagingDir))
                    Directory.Delete(stagingDir, recursive: true);
            }
            catch
            {
                // Best-effort cleanup
            }
        }
    }
}
