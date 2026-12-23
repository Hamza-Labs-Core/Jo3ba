using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MakeItOffline.Avalonia.Services;

/// <summary>What installing Streamlink did.</summary>
public sealed record StreamlinkInstallResult(bool Success, string? ExecutablePath, string Message);

/// <summary>
/// Downloads Streamlink's official portable Windows build into the app's tools folder (DL61). As in Tartube, only
/// Windows is offered: elsewhere Streamlink comes from the system's packages or pip.
/// </summary>
public sealed class StreamlinkInstallerService
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/streamlink/windows-builds/releases/latest";

    private readonly HttpClient _httpClient;
    private readonly ILoggerService _logger;

    public StreamlinkInstallerService(HttpClient? httpClient = null, ILoggerService? logger = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        if (!_httpClient.DefaultRequestHeaders.Contains("User-Agent"))
            _httpClient.DefaultRequestHeaders.Add("User-Agent", "Jo3ba");
        _logger = logger ?? LoggerService.ForContext<StreamlinkInstallerService>();
    }

    /// <summary>Overrideable in unit tests, to make a move fail.</summary>
    internal Action<string, string> MoveFolder { get; set; } = Directory.Move;

    /// <summary>The folder Streamlink is installed in; the program is <c>bin/streamlink.exe</c> in it.</summary>
    public static string DefaultToolsDirectory => Path.Combine(AppPaths.LocalDataFolder, "tools", "streamlink");

    /// <summary>
    /// The portable build in a GitHub release for a processor, or null. There is one build, for 64-bit Windows, which
    /// Windows on Arm runs too.
    /// </summary>
    public static (string Name, string Url)? SelectReleaseAsset(string releaseJson, Architecture architecture)
    {
        if (architecture is not (Architecture.X64 or Architecture.Arm64))
            return null;

        using var doc = JsonDocument.Parse(releaseJson);
        if (!doc.RootElement.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
            var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
            if (name != null && url != null &&
                name.StartsWith("streamlink-", StringComparison.OrdinalIgnoreCase) &&
                name.EndsWith("-x86_64.zip", StringComparison.OrdinalIgnoreCase))
                return (name, url);
        }

        return null;
    }

    /// <summary>A release file of Streamlink's Windows builds on GitHub, over https.</summary>
    internal static bool IsTrustedAssetUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host == "github.com" &&
        uri.AbsolutePath.StartsWith("/streamlink/windows-builds/releases/download/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Installs the latest Streamlink, or replaces the one installed here before.</summary>
    public Task<StreamlinkInstallResult> InstallOrUpdateAsync(CancellationToken cancellationToken = default) =>
        InstallOrUpdateAsync(OperatingSystem.IsWindows(), RuntimeInformation.OSArchitecture, DefaultToolsDirectory, cancellationToken);

    internal async Task<StreamlinkInstallResult> InstallOrUpdateAsync(
        bool isWindows, Architecture architecture, string folder, CancellationToken cancellationToken)
    {
        if (!isWindows)
            return new StreamlinkInstallResult(false, null, Loc.T("Settings.Tools.StreamlinkInstallYourself"));

        // Everything is prepared beside the installed copy, which is replaced only when the new one is complete
        var work = $"{folder}.{Guid.NewGuid():N}";
        var archive = Path.Combine(work, "streamlink.zip");
        var previous = Path.Combine(work, "previous");
        try
        {
            if (IsRunning(folder))
                return Running();

            _logger.LogInformation("Installing Streamlink into {Folder}", folder);
            var releaseJson = await _httpClient.GetStringAsync(LatestReleaseApiUrl, cancellationToken);
            if (SelectReleaseAsset(releaseJson, architecture) is not { } asset)
            {
                _logger.LogWarning("No Streamlink build for Windows/{Arch} in the latest release", architecture);
                return Failed(Loc.F("Settings.Tools.StreamlinkNoBuild", architecture));
            }

            if (!IsTrustedAssetUrl(asset.Url))
            {
                _logger.LogError("The Streamlink release names an unexpected download address: {Url}", asset.Url);
                return Failed(Loc.T("Settings.Tools.StreamlinkUnexpectedAddress"));
            }

            Directory.CreateDirectory(work);
            _logger.LogInformation("Downloading Streamlink from {Url}", asset.Url);
            using (var response = await _httpClient.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                response.EnsureSuccessStatusCode();
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var file = File.Create(archive);
                await stream.CopyToAsync(file, cancellationToken);
            }

            var expected = FFmpegInstallerService.DigestOf(releaseJson, asset.Name);
            string actual;
            await using (var file = File.OpenRead(archive))
                actual = "sha256:" + Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken));
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogError("The Streamlink download does not match its published checksum: Asset={Asset}, Expected={Expected}, Actual={Actual}",
                    asset.Name, expected ?? "(none)", actual);
                return Failed(Loc.T("Settings.Tools.StreamlinkChecksumMismatch"));
            }

            var unpacked = Path.Combine(work, "unpacked");
            await Task.Run(() => UpdateArchiveExtractor.Extract(archive, unpacked), cancellationToken);
            // The archive holds one folder named after the version
            var root = Directory.GetDirectories(unpacked).FirstOrDefault(d => File.Exists(ProgramIn(d)));
            if (root == null)
            {
                _logger.LogError("The Streamlink archive {Asset} has no bin/streamlink.exe", asset.Name);
                return Failed(Loc.T("Settings.Tools.StreamlinkNoProgram"));
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (IsRunning(folder))
                return Running();
            await ReplaceAsync(root, folder, previous);
            RemoveLeftovers(folder, work);
            var program = ProgramIn(folder);
            _logger.LogInformation("Streamlink installed: {Asset} at {Path}", asset.Name, program);
            return new StreamlinkInstallResult(true, program, Loc.F("Settings.Tools.StreamlinkInstalled", program));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogInformation("Streamlink install cancelled");
            return Failed(Loc.T("Welcome.InstallCancelled"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not install Streamlink");
            return Failed(Loc.F("Settings.Tools.StreamlinkInstallFailed", ex.Message));
        }
        finally
        {
            // When the old copy could not be moved back, the only one left is in the work folder
            if (Directory.Exists(previous) && !Directory.Exists(folder))
                _logger.LogError("The installed Streamlink could not be put back; it is kept in {Folder}", previous);
            else
                RemoveFolder(work);
        }

        static StreamlinkInstallResult Failed(string message) => new(false, null, message);

        StreamlinkInstallResult Running()
        {
            _logger.LogWarning("Streamlink not updated: the one in {Folder} is running", folder);
            return Failed(Loc.T("Settings.Tools.StreamlinkRunning"));
        }
    }

    /// <summary>
    /// Whether the Streamlink in <paramref name="folder"/>, or the Python it brings, is running: Windows lets a running
    /// program's folder be moved, but its file cannot be opened for writing.
    /// </summary>
    private static bool IsRunning(string folder) =>
        new[] { "bin", "Python" }
            .Select(part => Path.Combine(folder, part))
            .Where(Directory.Exists)
            .SelectMany(part => Directory.EnumerateFiles(part, "*.exe"))
            .Any(program =>
            {
                try
                {
                    using var file = File.Open(program, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    return false;
                }
                catch (IOException)
                {
                    return true;
                }
                catch (UnauthorizedAccessException)
                {
                    return false;
                }
            });

    /// <summary>Removes the work folders that earlier installs could not remove, now that a complete copy is in place.</summary>
    private void RemoveLeftovers(string folder, string work)
    {
        var name = Path.GetFileName(folder) + ".";
        foreach (var left in Directory.GetDirectories(Path.GetDirectoryName(folder)!))
        {
            var own = Path.GetFileName(left);
            if (left != work && own.StartsWith(name, StringComparison.OrdinalIgnoreCase) &&
                Guid.TryParseExact(own[name.Length..], "N", out _) && !IsRunning(Path.Combine(left, "previous")))
                RemoveFolder(left);
        }
    }

    private void RemoveFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Could not remove the temporary folder {Folder}: {Error}", folder, ex.Message);
        }
    }

    private static string ProgramIn(string folder) => Path.Combine(folder, "bin", "streamlink.exe");

    /// <summary>Puts <paramref name="source"/> in the place of <paramref name="folder"/>; the old copy comes back when that fails.</summary>
    private async Task ReplaceAsync(string source, string folder, string previous)
    {
        var hadPrevious = Directory.Exists(folder);
        if (hadPrevious)
            await MoveAsync(folder, previous);
        try
        {
            await MoveAsync(source, folder);
        }
        catch when (hadPrevious)
        {
            await MoveAsync(previous, folder);
            throw;
        }
    }

    /// <summary>A virus scanner can hold freshly written files for a moment, so a refused move is tried again.</summary>
    private async Task MoveAsync(string from, string to)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                MoveFolder(from, to);
                return;
            }
            catch (Exception ex) when (attempt < 5 && ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(300);
            }
        }
    }
}
