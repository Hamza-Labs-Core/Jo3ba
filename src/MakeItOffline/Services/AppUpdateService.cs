using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.ViewModels;
using Serilog;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Checks GitHub Releases, downloads and verifies platform archives, stages them safely,
/// and invokes the out-of-process self-updater with full tracing and rollback support.
/// </summary>
public class AppUpdateService : IAppUpdateService
{
    public const string DefaultReleasesApiUrl = "https://api.github.com/repos/Hamza-Labs-Core/Jo3ba/releases?per_page=20";
    public const string ReleasesApiOverrideVariable = "MAKEITOFFLINE_APP_UPDATE_URL";
    public const string ResultMarkerFileName = "update-result.json";
    public const string ChecksumsAssetName = "SHA256SUMS.txt";

    private static readonly string[] TrustedGitHubHosts =
    [
        "github.com",
        "api.github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "github-releases.githubusercontent.com"
    ];

    private readonly AppSettings _settings;
    private readonly HttpClient _httpClient;
    private readonly Func<string> _currentVersionProvider;
    private readonly Func<string?> _assetNameProvider;
    private readonly Func<string> _executableNameProvider;
    private readonly Func<string> _installDirectoryProvider;
    private readonly Func<string> _updatesRootProvider;
    private readonly Func<string> _releasesApiUrlProvider;
    private readonly Func<ProcessStartInfo, Process?> _processStarter;
    private readonly bool _allowCustomTestUrls;
    private readonly SemaphoreSlim _downloadGate = new(1, 1);
    private int _applyLaunched;

    public StagedAppUpdate? StagedUpdate { get; private set; }
    public string? LastErrorMessage { get; private set; }
    public TerminalInstance? LastUpdateTerminal { get; private set; }

    public AppUpdateService(AppSettings settings)
        : this(settings, httpClient: null)
    {
    }

    internal AppUpdateService(
        AppSettings settings,
        HttpClient? httpClient = null,
        Func<string>? currentVersionProvider = null,
        Func<string?>? assetNameProvider = null,
        Func<string>? executableNameProvider = null,
        Func<string>? installDirectoryProvider = null,
        Func<string>? updatesRootProvider = null,
        Func<string>? releasesApiUrlProvider = null,
        Func<ProcessStartInfo, Process?>? processStarter = null,
        bool? allowCustomTestUrls = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _currentVersionProvider = currentVersionProvider ?? GetInformationalAppVersion;
        _assetNameProvider = assetNameProvider ?? GetPlatformAssetName;
        _executableNameProvider = executableNameProvider ?? GetExecutableName;
        _installDirectoryProvider = installDirectoryProvider ?? (() => AppContext.BaseDirectory);
        _updatesRootProvider = updatesRootProvider ?? (() => Path.Combine(AppPaths.LocalDataFolder, "updates"));
        _releasesApiUrlProvider = releasesApiUrlProvider ?? GetReleasesApiUrl;
        _processStarter = processStarter ?? (psi => Process.Start(psi));
        _allowCustomTestUrls = allowCustomTestUrls ?? (httpClient != null);

        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        if (!_httpClient.DefaultRequestHeaders.Contains("User-Agent"))
        {
            _httpClient.DefaultRequestHeaders.Add("User-Agent", $"Jo3ba/{GetCurrentVersion()}");
        }
    }

    public string GetCurrentVersion() => _currentVersionProvider();

    public static string GetInformationalAppVersion()
    {
        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            var infoVersion = assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
                .InformationalVersion;

            if (!string.IsNullOrWhiteSpace(infoVersion))
            {
                var plusIndex = infoVersion.IndexOf('+');
                return plusIndex > 0 ? infoVersion[..plusIndex] : infoVersion;
            }

            return assembly.GetName().Version?.ToString() ?? "0.1.0";
        }
        catch
        {
            return "0.1.0";
        }
    }

    /// <summary>The start of the release archive names, as in Jo3ba-Windows-x64.zip.</summary>
    public const string AssetPrefix = "Jo3ba-";

    /// <summary>
    /// The start of the archive names before the rename (MakeItOffline-Windows-x64.zip). Releases publish both
    /// names for a while, so versions from before the rename can still update; this version uses them only when a
    /// release has no Jo3ba archive.
    /// </summary>
    public const string LegacyAssetPrefix = "MakeItOffline-";

    /// <summary>The program's name before the rename, without .exe.</summary>
    public const string LegacyExecutableBaseName = "MakeItOffline.Avalonia";

    public static string? GetPlatformAssetName()
    {
        if (OperatingSystem.IsWindows())
            return RuntimeInformation.ProcessArchitecture == Architecture.X64 ? AssetPrefix + "Windows-x64.zip" : null;

        if (OperatingSystem.IsLinux())
            return RuntimeInformation.ProcessArchitecture == Architecture.X64 ? AssetPrefix + "Linux-x64.tar.gz" : null;

        // Macs with Apple Silicon only: Intel Macs are no longer built
        if (OperatingSystem.IsMacOS())
            return RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? AssetPrefix + "macOS-arm64.tar.gz" : null;

        return null;
    }

    /// <summary>The archive name before the rename for an archive name, or null when it has no other name.</summary>
    internal static string? LegacyAssetName(string? assetName) =>
        assetName != null && assetName.StartsWith(AssetPrefix, StringComparison.Ordinal)
            ? LegacyAssetPrefix + assetName[AssetPrefix.Length..]
            : null;

    public static string GetExecutableName() =>
        OperatingSystem.IsWindows() ? "Jo3ba.exe" : "Jo3ba";

    /// <summary>The program's file name before the rename: MakeItOffline.Avalonia(.exe).</summary>
    public static string GetLegacyExecutableName() =>
        OperatingSystem.IsWindows() ? LegacyExecutableBaseName + ".exe" : LegacyExecutableBaseName;

    /// <summary>
    /// Is <paramref name="path"/> (a file name or a full path) the program from before the rename:
    /// <c>MakeItOffline.Avalonia</c> (Linux, macOS) or <c>MakeItOffline.Avalonia.exe</c> (Windows)? The whole file name
    /// is compared and only a real <c>.exe</c> is taken off: <see cref="Path.GetFileNameWithoutExtension(string)"/>
    /// would take <c>.Avalonia</c> off the Linux and macOS name.
    /// </summary>
    public static bool IsLegacyExecutable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        var name = Path.GetFileName(path);
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name = name[..^".exe".Length];
        return name.Equals(LegacyExecutableBaseName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The program's file name before the rename for a program name, keeping its .exe or not.</summary>
    internal static string LegacyExecutableNameFor(string executableName) =>
        executableName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? LegacyExecutableBaseName + ".exe"
            : LegacyExecutableBaseName;

    /// <summary>
    /// Validates that a URL is safe to open in the user's browser (strictly HTTPS, or loopback when explicitly overridden).
    /// </summary>
    public static bool IsSafeReleaseUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;

        if (uri.Scheme == Uri.UriSchemeHttps && IsTrustedGitHubHost(uri.Host))
            return true;

        if (IsLoopbackOverrideActive() && uri.IsLoopback && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            return true;

        return false;
    }

    internal static bool IsTrustedDownloadUrl(string? url, bool allowTestHost = false)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;

        if (uri.Scheme == Uri.UriSchemeHttps && (IsTrustedGitHubHost(uri.Host) || allowTestHost))
            return true;

        if (IsLoopbackOverrideActive() && uri.IsLoopback && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            return true;

        return false;
    }

    private static bool IsTrustedGitHubHost(string host)
    {
        foreach (var trusted in TrustedGitHubHosts)
        {
            if (string.Equals(host, trusted, StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith("." + trusted, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsLoopbackOverrideActive()
    {
        var overrideUrl = Environment.GetEnvironmentVariable(ReleasesApiOverrideVariable);
        return !string.IsNullOrWhiteSpace(overrideUrl) &&
               Uri.TryCreate(overrideUrl.Trim(), UriKind.Absolute, out var uri) &&
               uri.IsLoopback;
    }

    private static string GetReleasesApiUrl()
    {
        var overrideUrl = Environment.GetEnvironmentVariable(ReleasesApiOverrideVariable);
        if (string.IsNullOrWhiteSpace(overrideUrl))
            return DefaultReleasesApiUrl;

        var trimmed = overrideUrl.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
            (uri.IsLoopback || (uri.Scheme == Uri.UriSchemeHttps && IsTrustedGitHubHost(uri.Host))))
        {
            return trimmed;
        }

        Log.Warning("Ignoring untrusted {EnvVar} value: {Url}", ReleasesApiOverrideVariable, trimmed);
        return DefaultReleasesApiUrl;
    }

    public async Task<AppUpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        var currentVersionStr = GetCurrentVersion();
        var includePrereleases = _settings.Update.IncludePrereleases;
        var apiUrl = _releasesApiUrlProvider();

        Log.Information("Event: {Event}, Data: {@Data}", LogEvents.AppUpdateCheckStarted,
            new { CurrentVersion = currentVersionStr, IncludePrereleases = includePrereleases, ApiUrl = apiUrl });

        if (!SemanticVersion.TryParse(currentVersionStr, out var currentSemVer) || currentSemVer == null)
        {
            var err = $"Could not parse current application version '{currentVersionStr}'.";
            Log.Warning("Event: {Event}, Error: {Error}", LogEvents.AppUpdateCheckFailed, err);
            return AppUpdateCheckResult.Failed(err, currentVersionStr);
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");

            using var response = await _httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var err = $"Failed to check for app updates: HTTP {(int)response.StatusCode} ({response.StatusCode})";
                Log.Warning("Event: {Event}, StatusCode: {StatusCode}", LogEvents.AppUpdateCheckFailed, response.StatusCode);
                return AppUpdateCheckResult.Failed(err, currentVersionStr);
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            var candidate = SelectLatestRelease(json, includePrereleases, _assetNameProvider());

            _settings.Update.LastAppUpdateCheck = DateTime.Now;

            if (candidate == null)
            {
                _settings.Update.LatestAppVersion = currentVersionStr;
                Log.Information("Event: {Event}, Data: {@Data}", LogEvents.AppUpdateCheckCompleted,
                    new { CurrentVersion = currentVersionStr, UpdateAvailable = false, Reason = "NoMatchingReleases" });
                return AppUpdateCheckResult.NoUpdateAvailable(currentVersionStr);
            }

            _settings.Update.LatestAppVersion = candidate.Version.ToString();

            if (candidate.Version > currentSemVer)
            {
                var safeReleasePageUrl = IsSafeReleaseUrl(candidate.HtmlUrl) || (_allowCustomTestUrls && Uri.TryCreate(candidate.HtmlUrl, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps)
                    ? candidate.HtmlUrl
                    : null;

                Log.Information("Event: {Event}, Data: {@Data}", LogEvents.AppUpdateCheckCompleted,
                    new
                    {
                        CurrentVersion = currentVersionStr,
                        LatestVersion = candidate.Version.ToString(),
                        TagName = candidate.TagName,
                        AssetName = candidate.AssetName,
                        UpdateAvailable = true
                    });

                return AppUpdateCheckResult.Available(
                    currentVersion: currentVersionStr,
                    latestVersion: candidate.Version.ToString(),
                    tagName: candidate.TagName,
                    assetName: candidate.AssetName,
                    downloadUrl: candidate.DownloadUrl,
                    checksumUrl: candidate.ChecksumUrl,
                    expectedSha256: candidate.AssetDigestSha256,
                    releasePageUrl: safeReleasePageUrl,
                    releaseNotes: candidate.Body,
                    releaseDate: candidate.PublishedAt,
                    isPrerelease: candidate.IsPrerelease,
                    assetSizeBytes: candidate.AssetSizeBytes);
            }

            Log.Information("Event: {Event}, Data: {@Data}", LogEvents.AppUpdateCheckCompleted,
                new { CurrentVersion = currentVersionStr, LatestVersion = candidate.Version.ToString(), UpdateAvailable = false });

            return AppUpdateCheckResult.NoUpdateAvailable(currentVersionStr, candidate.Version.ToString());
        }
        catch (OperationCanceledException)
        {
            Log.Information("Event: {Event}, Reason: Cancelled", LogEvents.AppUpdateCheckFailed);
            return AppUpdateCheckResult.Failed(Loc.T("AppUpdate.UpdateCheckWasCancelled"), currentVersionStr);
        }
        catch (HttpRequestException ex)
        {
            Log.Warning(ex, "Event: {Event}, Reason: NetworkError", LogEvents.AppUpdateCheckFailed);
            return AppUpdateCheckResult.Failed(Loc.T("AppUpdate.NetworkErrorCouldNotConnect"), currentVersionStr);
        }
        catch (JsonException ex)
        {
            Log.Warning(ex, "Event: {Event}, Reason: JsonParseError", LogEvents.AppUpdateCheckFailed);
            return AppUpdateCheckResult.Failed(Loc.T("AppUpdate.ErrorParsingReleaseInformationFrom"), currentVersionStr);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Event: {Event}, Reason: UnexpectedError", LogEvents.AppUpdateCheckFailed);
            return AppUpdateCheckResult.Failed(Loc.F("AppUpdate.ErrorCheckingForAppUpdates", ex.Message), currentVersionStr);
        }
    }

    public async Task<StagedAppUpdate?> DownloadAndStageUpdateAsync(
        AppUpdateCheckResult checkResult,
        IProgress<AppUpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(checkResult);

        if (!await _downloadGate.WaitAsync(0, cancellationToken))
        {
            LastErrorMessage = Loc.T("AppUpdate.AnApplicationUpdateDownloadIs");
            Log.Warning("Concurrent DownloadAndStageUpdateAsync call rejected.");
            return null;
        }

        LastErrorMessage = null;
        var terminal = TerminalService.Instance.CreateStandaloneTerminal("Jo3ba update");
        LastUpdateTerminal = terminal;
        var success = false;
        string? stagingDir = null;

        try
        {
            if (!checkResult.CanDownloadInApp || string.IsNullOrWhiteSpace(checkResult.DownloadUrl) || string.IsNullOrWhiteSpace(checkResult.AssetName))
            {
                return Fail(Loc.T("AppUpdate.ThisReleaseDoesNotInclude"), terminal);
            }

            if (!IsTrustedDownloadUrl(checkResult.DownloadUrl, _allowCustomTestUrls))
            {
                return Fail($"Refusing to download update from untrusted URL: {checkResult.DownloadUrl}", terminal);
            }

            var safeAssetName = Path.GetFileName(checkResult.AssetName);
            if (!string.Equals(safeAssetName, checkResult.AssetName, StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(safeAssetName))
            {
                return Fail($"Invalid release asset name: '{checkResult.AssetName}'.", terminal);
            }

            var targetVersion = checkResult.LatestVersion ?? checkResult.TagName ?? "unknown";
            stagingDir = Path.Combine(_updatesRootProvider(), $"staging-{SanitizePathSegment(targetVersion)}-{Guid.NewGuid():N}");
            var extractedDir = Path.Combine(stagingDir, "extracted");
            Directory.CreateDirectory(stagingDir);
            var archivePath = Path.Combine(stagingDir, safeAssetName);

            terminal.AppendLine($"Updating Jo3ba from {GetCurrentVersion()} to {targetVersion}");
            terminal.AppendLine($"Asset: {safeAssetName}");
            Log.Information("Event: {Event}, Data: {@Data}", LogEvents.AppUpdateDownloadStarted,
                new { From = GetCurrentVersion(), To = targetVersion, Asset = safeAssetName, Url = checkResult.DownloadUrl });

            progress?.Report(new AppUpdateDownloadProgress(0, 0, checkResult.AssetSizeBytes, Loc.T("AppUpdate.PreparingDownload")));

            // Step 1: Resolve expected SHA-256 checksum (fail closed when missing)
            string? expectedSha256 = NormalizeSha256(checkResult.ExpectedSha256);
            if (string.IsNullOrEmpty(expectedSha256) && !string.IsNullOrWhiteSpace(checkResult.ChecksumUrl))
            {
                if (!IsTrustedDownloadUrl(checkResult.ChecksumUrl, _allowCustomTestUrls))
                {
                    return Fail($"Refusing to download checksums from untrusted URL: {checkResult.ChecksumUrl}", terminal);
                }

                terminal.AppendLine($"Fetching {ChecksumsAssetName}...");
                using var checksumResp = await _httpClient.GetAsync(checkResult.ChecksumUrl, cancellationToken);
                if (!checksumResp.IsSuccessStatusCode)
                {
                    return Fail($"Failed to download {ChecksumsAssetName}: HTTP {(int)checksumResp.StatusCode}.", terminal);
                }

                var checksumText = await checksumResp.Content.ReadAsStringAsync(cancellationToken);
                expectedSha256 = ParseChecksumForAsset(checksumText, safeAssetName);
                if (string.IsNullOrEmpty(expectedSha256))
                {
                    return Fail($"{ChecksumsAssetName} did not contain a SHA-256 entry for {safeAssetName}.", terminal);
                }

                terminal.AppendLine($"Expected SHA-256: {expectedSha256}");
            }

            if (string.IsNullOrEmpty(expectedSha256))
            {
                Log.Error("Event: {Event}, Reason: MissingChecksum, Version: {Version}, Asset: {Asset}",
                    LogEvents.AppUpdateVerificationFailed, targetVersion, safeAssetName);
                return Fail($"Release {targetVersion} did not provide a SHA-256 checksum for {safeAssetName}. Download manually from GitHub.", terminal);
            }

            // Step 2: Stream archive to disk (0% -> 80%)
            terminal.AppendLine($"Downloading {checkResult.DownloadUrl}...");
            using (var response = await _httpClient.GetAsync(checkResult.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                if (!response.IsSuccessStatusCode)
                {
                    return Fail($"Failed to download update archive: HTTP {(int)response.StatusCode} ({response.StatusCode}).", terminal);
                }

                if (response.RequestMessage?.RequestUri is { } finalUri &&
                    !IsTrustedDownloadUrl(finalUri.AbsoluteUri, _allowCustomTestUrls))
                {
                    return Fail($"Update download redirected to an untrusted URL: {finalUri.AbsoluteUri}", terminal);
                }

                var totalBytes = response.Content.Headers.ContentLength ?? checkResult.AssetSizeBytes;
                await using var networkStream = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var fileStream = new FileStream(archivePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

                var buffer = new byte[81920];
                long received = 0;
                int bytesRead;
                var lastReportedPercent = -1.0;

                while ((bytesRead = await networkStream.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                    received += bytesRead;

                    var pct = totalBytes is > 0
                        ? Math.Min(80.0, (double)received / totalBytes.Value * 80.0)
                        : 40.0;

                    if (pct - lastReportedPercent >= 1.0 || received == totalBytes)
                    {
                        lastReportedPercent = pct;
                        progress?.Report(new AppUpdateDownloadProgress(pct, received, totalBytes, Loc.T("AppUpdate.DownloadingUpdate")));
                    }
                }

                terminal.AppendLine(FormattableString.Invariant($"Downloaded {received:N0} bytes."));
                Log.Information("Event: {Event}, Data: {@Data}", LogEvents.AppUpdateDownloadCompleted,
                    new { Version = targetVersion, Bytes = received, ArchivePath = archivePath });
            }

            // Step 3: Verify SHA-256 integrity (80% -> 85%)
            progress?.Report(new AppUpdateDownloadProgress(82, 0, null, Loc.T("AppUpdate.VerifyingIntegrity")));
            var actualSha256 = await ComputeFileSha256Async(archivePath, cancellationToken);
            terminal.AppendLine($"Computed SHA-256: {actualSha256}");

            if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                Log.Error("Event: {Event}, Data: {@Data}", LogEvents.AppUpdateVerificationFailed,
                    new { Expected = expectedSha256, Actual = actualSha256, Asset = safeAssetName });
                return Fail($"Download checksum verification failed (expected {expectedSha256}, got {actualSha256}).", terminal);
            }

            terminal.AppendLine("SHA-256 checksum verified.");
            Log.Information("Event: {Event}, Data: {@Data}", LogEvents.AppUpdateVerified,
                new { Version = targetVersion, Sha256 = actualSha256 });

            // Step 4: Extract archive safely (85% -> 98%)
            progress?.Report(new AppUpdateDownloadProgress(88, 0, null, Loc.T("AppUpdate.ExtractingUpdate")));
            terminal.AppendLine($"Extracting archive to {extractedDir}...");
            await Task.Run(() => UpdateArchiveExtractor.Extract(archivePath, extractedDir), cancellationToken);

            var exeName = _executableNameProvider();
            var stagedExePath = Path.Combine(extractedDir, exeName);
            if (!File.Exists(stagedExePath))
            {
                // A release from before the rename holds only the old program name
                var legacyName = LegacyExecutableNameFor(exeName);
                if (File.Exists(Path.Combine(extractedDir, legacyName)))
                {
                    terminal.AppendLine($"The archive has the program under its old name, {legacyName}.");
                    exeName = legacyName;
                    stagedExePath = Path.Combine(extractedDir, exeName);
                }
                else
                {
                    return Fail($"Extracted release archive did not contain expected executable '{exeName}'.", terminal);
                }
            }

            UpdateArchiveExtractor.EnsureExecutablePermissions(stagedExePath);

            var staged = new StagedAppUpdate
            {
                Version = targetVersion,
                FromVersion = GetCurrentVersion(),
                StagingDirectory = stagingDir,
                ExtractedDirectory = extractedDir,
                ExecutableName = exeName,
                StagedExecutablePath = stagedExePath,
                ReleasePageUrl = checkResult.ReleasePageUrl,
                VerifiedSha256 = actualSha256
            };

            StagedUpdate = staged;
            progress?.Report(new AppUpdateDownloadProgress(100, 0, null, Loc.T("AppUpdate.ReadyToRestartAndUpdate")));
            terminal.AppendLine(Loc.F("AppUpdate.UpdateVerifiedAndStagedClick", targetVersion));
            Log.Information("Event: {Event}, Data: {@Data}", LogEvents.AppUpdateStaged,
                new { Version = targetVersion, StagedExecutable = stagedExePath });

            success = true;
            return staged;
        }
        catch (OperationCanceledException)
        {
            return Fail(Loc.T("AppUpdate.UpdateDownloadWasCancelled"), terminal);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Event: {Event}", LogEvents.AppUpdateDownloadFailed);
            return Fail(Loc.F("MainWindow.UpdateFailed", ex.Message), terminal);
        }
        finally
        {
            if (!success)
                TryDeleteDirectory(stagingDir);

            terminal.AppendLine(success ? "Staging completed." : Loc.T("AppUpdate.UpdateFailed"));
            terminal.Complete(success);
            _downloadGate.Release();
        }
    }

    public bool CanWriteToInstallDirectory(out string? reason)
    {
        var installDir = _installDirectoryProvider();
        try
        {
            if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir))
            {
                reason = Loc.T("AppUpdate.InstallationDirectoryCouldNotBe");
                return false;
            }

            var probePath = Path.Combine(installDir, $".mio-update-probe-{Guid.NewGuid():N}");
            File.WriteAllText(probePath, "probe");
            File.Delete(probePath);
            reason = null;
            return true;
        }
        catch (Exception ex)
        {
            reason = Loc.F("AppUpdate.CannotUpdateInPlaceBecause", installDir, ex.Message);
            return false;
        }
    }

    public bool LaunchUpdateAndShutdown(StagedAppUpdate stagedUpdate, Action requestShutdown, out string? errorMessage)
    {
        ArgumentNullException.ThrowIfNull(stagedUpdate);
        ArgumentNullException.ThrowIfNull(requestShutdown);

        if (Interlocked.CompareExchange(ref _applyLaunched, 1, 0) != 0)
        {
            errorMessage = Loc.T("AppUpdate.UpdateInstallationIsAlreadyIn");
            return false;
        }

        try
        {
            if (!File.Exists(stagedUpdate.StagedExecutablePath))
            {
                errorMessage = Loc.T("AppUpdate.StagedUpdateExecutableIsNo");
                LastErrorMessage = errorMessage;
                Log.Error("Event: {Event}, Error: {Error}", LogEvents.AppUpdateApplyFailed, errorMessage);
                Interlocked.Exchange(ref _applyLaunched, 0);
                return false;
            }

            if (!CanWriteToInstallDirectory(out var writeReason))
            {
                errorMessage = writeReason;
                LastErrorMessage = errorMessage;
                Log.Warning("Event: {Event}, Error: {Error}", LogEvents.AppUpdateApplyFailed, errorMessage);
                Interlocked.Exchange(ref _applyLaunched, 0);
                return false;
            }

            var installDir = _installDirectoryProvider();
            var updatesRoot = _updatesRootProvider();
            var logsDir = AppLog.Folder;
            var resultFile = Path.Combine(updatesRoot, ResultMarkerFileName);
            var updaterLogFile = Path.Combine(logsDir, "updater.log");

            var applyOptions = new AppUpdateApplyOptions
            {
                ParentPid = Environment.ProcessId,
                SourceDirectory = stagedUpdate.ExtractedDirectory,
                TargetDirectory = installDir,
                ExecutableName = stagedUpdate.ExecutableName,
                TargetVersion = stagedUpdate.Version,
                FromVersion = stagedUpdate.FromVersion,
                ResultFilePath = resultFile,
                LogFilePath = updaterLogFile,
                NoRelaunch = false
            };

            var psi = new ProcessStartInfo
            {
                FileName = stagedUpdate.StagedExecutablePath,
                WorkingDirectory = stagedUpdate.StagingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            foreach (var arg in applyOptions.ToArguments())
                psi.ArgumentList.Add(arg);

            Log.Information("Event: {Event}, Data: {@Data}", LogEvents.AppUpdateApplyStarted,
                new { stagedUpdate.Version, stagedUpdate.FromVersion, InstallDir = installDir, UpdaterLog = updaterLogFile });

            var process = _processStarter(psi);
            if (process == null)
            {
                errorMessage = Loc.T("AppUpdate.CouldNotStartTheStaged");
                LastErrorMessage = errorMessage;
                Log.Error("Event: {Event}, Error: {Error}", LogEvents.AppUpdateApplyFailed, errorMessage);
                Interlocked.Exchange(ref _applyLaunched, 0);
                return false;
            }

            errorMessage = null;
            requestShutdown();
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = Loc.F("AppUpdate.FailedToLaunchUpdater", ex.Message);
            LastErrorMessage = errorMessage;
            Log.Error(ex, "Event: {Event}", LogEvents.AppUpdateApplyFailed);
            Interlocked.Exchange(ref _applyLaunched, 0);
            return false;
        }
    }

    public AppUpdateApplyResult? ConsumePendingUpdateResult() => ConsumePendingUpdateResult(UpdateHealth.UpdatePending);

    /// <summary>
    /// Reads and removes the updater's result, and removes the staging folders. With <paramref name="updatePending"/>
    /// (this Jo3ba was started by the updater, or an updater still runs) the staging folders stay: the updater runs
    /// from one and keeps the previous version's files there for a rollback until the update is finished.
    /// </summary>
    internal AppUpdateApplyResult? ConsumePendingUpdateResult(bool updatePending)
    {
        var updatesRoot = _updatesRootProvider();
        var markerPath = Path.Combine(updatesRoot, ResultMarkerFileName);
        AppUpdateApplyResult? result = null;

        try
        {
            if (File.Exists(markerPath))
            {
                try
                {
                    var json = File.ReadAllText(markerPath);
                    result = JsonSerializer.Deserialize<AppUpdateApplyResult>(json);
                }
                finally
                {
                    TryDeleteFile(markerPath);
                }

                if (result != null && !IsForThisVersion(result))
                {
                    // Left from an earlier update: reporting it would name a version that does not run now
                    Log.Information("Update result for another version removed without a notification: {@Data}", result);
                    result = null;
                }

                if (result != null)
                {
                    Log.Information("Event: {Event}, Data: {@Data}",
                        result.Success ? LogEvents.AppUpdateApplySucceeded : LogEvents.AppUpdateRolledBack,
                        result);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to parse update result marker at {MarkerPath}; marker was removed.", markerPath);
        }

        if (updatePending)
            Log.Information("An update is being finished: its staging folders stay until a later start");
        else
            CleanupOldStagingDirectories(updatesRoot);
        return result;
    }

    /// <summary>
    /// Is this result about the version that runs now: a success names it as the target, a failure (rolled back)
    /// names it as the version the update started from. A result without that version counts as this one's.
    /// </summary>
    private bool IsForThisVersion(AppUpdateApplyResult result)
    {
        var expected = result.Success ? result.TargetVersion : result.FromVersion;
        return string.IsNullOrWhiteSpace(expected) || SameVersion(expected, GetCurrentVersion());
    }

    internal static bool SameVersion(string a, string b) =>
        SemanticVersion.TryParse(a, out var left) && SemanticVersion.TryParse(b, out var right)
            ? left!.Equals(right)
            : string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    internal static void ShowAppUpdateFailure(INotificationService? notifications, IAppUpdateService updater, string? message = null)
    {
        var terminal = updater.LastUpdateTerminal;
        var detail = string.IsNullOrWhiteSpace(message)
            ? updater.LastErrorMessage ?? Loc.T("AppUpdate.OpenTheUpdateOutputTo")
            : message;

        if (terminal == null)
        {
            notifications?.ShowError(Loc.T("AppUpdate.AppUpdateFailed"), detail);
            return;
        }

        notifications?.Show(new AppNotification
        {
            Type = NotificationType.Error,
            Title = Loc.T("AppUpdate.AppUpdateFailed"),
            Message = Loc.Shown(detail),
            ActionText = Loc.T("AppUpdate.ViewUpdateOutput"),
            OnAction = () => Dispatcher.UIThread.Post(() =>
            {
                if (App.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime
                    { MainWindow.DataContext: MainWindowViewModel main })
                {
                    main.ShowTerminal(terminal);
                }
            })
        });
    }

    internal static string? ParseChecksumForAsset(string checksumsContent, string assetName)
    {
        if (string.IsNullOrWhiteSpace(checksumsContent) || string.IsNullOrWhiteSpace(assetName))
            return null;

        var lines = checksumsContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;

            var parts = line.Split([' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2)
                continue;

            var hash = NormalizeSha256(parts[0]);
            var fileName = parts[1].Trim().TrimStart('*');
            fileName = Path.GetFileName(fileName);

            if (!string.IsNullOrEmpty(hash) && string.Equals(fileName, assetName, StringComparison.OrdinalIgnoreCase))
                return hash;
        }

        return null;
    }

    private static string? NormalizeSha256(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var value = raw.Trim();
        if (value.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            value = value["sha256:".Length..].Trim();

        if (value.Length != 64)
            return null;

        foreach (var ch in value)
        {
            if (!Uri.IsHexDigit(ch))
                return null;
        }

        return value.ToLowerInvariant();
    }

    private static string? TryGetString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
    }

    private static ReleaseCandidate? SelectLatestRelease(string json, bool includePrereleases, string? targetAssetName)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        IEnumerable<JsonElement> elements = root.ValueKind == JsonValueKind.Array
            ? root.EnumerateArray()
            : root.ValueKind == JsonValueKind.Object ? [root] : [];

        ReleaseCandidate? best = null;

        foreach (var release in elements)
        {
            if (release.ValueKind != JsonValueKind.Object)
                continue;

            if (release.TryGetProperty("draft", out var draftProp) && draftProp.ValueKind == JsonValueKind.True)
                continue;

            var tagName = TryGetString(release, "tag_name");
            if (!SemanticVersion.TryParse(tagName, out var semVer) || semVer == null)
                continue;

            var isPrerelease = (release.TryGetProperty("prerelease", out var preProp) && preProp.ValueKind == JsonValueKind.True)
                || semVer.IsPrerelease;
            if (isPrerelease && !includePrereleases)
                continue;

            if (best != null && semVer <= best.Version)
                continue;

            string? assetName = null;
            string? downloadUrl = null;
            string? assetDigest = null;
            long? assetSize = null;
            string? checksumUrl = null;
            var legacyAssetName = LegacyAssetName(targetAssetName);
            var foundTarget = false;

            if (release.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsProp.EnumerateArray())
                {
                    if (asset.ValueKind != JsonValueKind.Object)
                        continue;

                    var name = TryGetString(asset, "name");
                    var url = TryGetString(asset, "browser_download_url");
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
                        continue;

                    if (string.Equals(name, ChecksumsAssetName, StringComparison.OrdinalIgnoreCase))
                    {
                        checksumUrl = url;
                    }

                    // The Jo3ba archive wins; the archive with the name from before the rename is taken when it is the only one
                    var isTarget = !string.IsNullOrWhiteSpace(targetAssetName) &&
                                   string.Equals(name, targetAssetName, StringComparison.OrdinalIgnoreCase);
                    var isLegacy = legacyAssetName != null &&
                                   string.Equals(name, legacyAssetName, StringComparison.OrdinalIgnoreCase);
                    if (isTarget || (isLegacy && !foundTarget))
                    {
                        foundTarget |= isTarget;
                        assetName = name;
                        downloadUrl = url;
                        assetSize = null;
                        if (asset.TryGetProperty("size", out var sizeProp) && sizeProp.ValueKind == JsonValueKind.Number && sizeProp.TryGetInt64(out var parsedSize))
                            assetSize = parsedSize;
                        assetDigest = NormalizeSha256(TryGetString(asset, "digest"));
                    }
                }
            }

            var htmlUrl = TryGetString(release, "html_url");
            var body = TryGetString(release, "body");
            DateTime? publishedAt = null;
            if (TryGetString(release, "published_at") is { } pubStr &&
                DateTime.TryParse(pubStr, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
            {
                publishedAt = parsedDate;
            }

            best = new ReleaseCandidate(
                semVer,
                tagName!,
                assetName,
                downloadUrl,
                checksumUrl,
                assetDigest,
                htmlUrl,
                body,
                publishedAt,
                isPrerelease,
                assetSize);
        }

        return best;
    }

    private static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(filePath);
        var hashBytes = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }

    private StagedAppUpdate? Fail(string message, TerminalInstance terminal)
    {
        LastErrorMessage = message;
        terminal.AppendLine(message);
        return null;
    }

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch { }
    }

    private static void TryDeleteDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch { }
    }

    private static void CleanupOldStagingDirectories(string updatesRoot)
    {
        try
        {
            if (!Directory.Exists(updatesRoot))
                return;

            foreach (var dir in Directory.GetDirectories(updatesRoot, "staging-*"))
            {
                try
                {
                    Directory.Delete(dir, recursive: true);
                }
                catch
                {
                    // Staged process may still be exiting; next startup will remove it
                }
            }
        }
        catch { }
    }

    private static string SanitizePathSegment(string segment)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(segment.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    private sealed record ReleaseCandidate(
        SemanticVersion Version,
        string TagName,
        string? AssetName,
        string? DownloadUrl,
        string? ChecksumUrl,
        string? AssetDigestSha256,
        string? HtmlUrl,
        string? Body,
        DateTime? PublishedAt,
        bool IsPrerelease,
        long? AssetSizeBytes);
}
