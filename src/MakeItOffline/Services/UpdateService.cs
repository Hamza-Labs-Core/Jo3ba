using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.ViewModels;
using Serilog;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service for checking and applying updates to yt-dlp and the application
/// </summary>
public class UpdateService : IUpdateService
{
    private readonly AppSettings _settings;
    private readonly HttpClient _httpClient;
    private const string YtDlpReleasesApiUrl = "https://api.github.com/repos/yt-dlp/yt-dlp/releases/latest";
    private const string YoutubeDlReleasesApiUrl = "https://api.github.com/repos/ytdl-org/youtube-dl/releases/latest";

    public UpdateService(AppSettings settings)
        : this(settings, null)
    {
    }

    internal UpdateService(AppSettings settings, HttpClient? httpClient)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        if (!_httpClient.DefaultRequestHeaders.Contains("User-Agent"))
        {
            _httpClient.DefaultRequestHeaders.Add("User-Agent", $"Jo3ba/{GetAppVersion()}");
        }
    }

    /// <inheritdoc />
    public async Task<string?> GetInstalledYtDlpVersionAsync()
    {
        try
        {
            var ytDlpPath = _settings.YtDlpPath;
            if (string.IsNullOrWhiteSpace(ytDlpPath))
            {
                ytDlpPath = "yt-dlp";
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = ytDlpPath,
                Arguments = "--version",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(startInfo);
            if (process == null)
            {
                Log.Warning("Failed to start yt-dlp process for version check");
                return null;
            }

            string version;
            using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(60));
            try
            {
                version = await process.StandardOutput.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                Log.Warning("yt-dlp did not say its version within a minute; ended it");
                return null;
            }

            if (process.ExitCode != 0)
            {
                var error = await process.StandardError.ReadToEndAsync();
                Log.Warning("yt-dlp version check failed with exit code {ExitCode}: {Error}", process.ExitCode, error);
                return null;
            }

            var trimmedVersion = version.Trim();
            Log.Debug("Detected installed yt-dlp version: {Version}", trimmedVersion);
            return trimmedVersion;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Error getting yt-dlp version");
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<UpdateCheckResult> CheckYtDlpUpdateAsync()
    {
        try
        {
            // Get installed version
            var installedVersion = await GetInstalledYtDlpVersionAsync();
            if (string.IsNullOrEmpty(installedVersion))
            {
                return UpdateCheckResult.Failed(Loc.T("Update.CouldNotDetermineInstalledYt"));
            }

            // Update stored version
            _settings.Update.InstalledYtDlpVersion = installedVersion;

            // yt-dlc is no longer made: its last version is the newest. The releases of another fork are not known.
            var downloader = DownloaderChoice.Name(_settings.YtDlpPath);
            if (downloader is not ("yt-dlp" or "youtube-dl"))
                return UpdateCheckResult.NoUpdateAvailable(installedVersion);

            // Get latest version from GitHub
            var response = await _httpClient.GetAsync(downloader == "youtube-dl" ? YoutubeDlReleasesApiUrl : YtDlpReleasesApiUrl);
            if (!response.IsSuccessStatusCode)
            {
                Log.Warning("GitHub API returned status {StatusCode}", response.StatusCode);
                return UpdateCheckResult.Failed(Loc.F("Update.FailedToCheckForUpdates", response.StatusCode));
            }

            var json = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tagName = root.GetProperty("tag_name").GetString();
            var htmlUrl = root.GetProperty("html_url").GetString();
            var body = root.TryGetProperty("body", out var bodyProp) ? bodyProp.GetString() : null;
            var publishedAt = root.TryGetProperty("published_at", out var publishedProp)
                ? DateTime.Parse(publishedProp.GetString()!)
                : (DateTime?)null;

            // Store the latest version
            _settings.Update.LatestYtDlpVersion = tagName;
            _settings.Update.LastYtDlpUpdateCheck = DateTime.Now;

            // Compare versions
            var latestVersion = NormalizeVersion(tagName);
            var currentVersion = NormalizeVersion(installedVersion);

            var updateAvailable = CompareVersions(currentVersion, latestVersion) < 0;

            Log.Information("yt-dlp update check: Installed={InstalledVersion}, Latest={LatestVersion}, UpdateAvailable={UpdateAvailable}",
                installedVersion, tagName, updateAvailable);

            if (updateAvailable)
            {
                return UpdateCheckResult.Available(
                    installedVersion,
                    tagName!,
                    htmlUrl,
                    body,
                    publishedAt);
            }
            else
            {
                return UpdateCheckResult.NoUpdateAvailable(installedVersion);
            }
        }
        catch (HttpRequestException ex)
        {
            Log.Warning(ex, "Network error checking for yt-dlp updates");
            return UpdateCheckResult.Failed(Loc.T("Update.NetworkErrorCouldNotConnect"));
        }
        catch (JsonException ex)
        {
            Log.Warning(ex, "Error parsing GitHub API response");
            return UpdateCheckResult.Failed(Loc.T("Update.ErrorParsingUpdateInformation"));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Unexpected error checking for yt-dlp updates");
            return UpdateCheckResult.Failed(Loc.F("MainWindow.ErrorCheckingForUpdates", ex.Message));
        }
    }

    internal TerminalInstance? LastUpdateTerminal { get; private set; }

    public async Task<bool> UpdateYtDlpAsync(IProgress<double>? progress = null)
    {
        using var updating = YtDlpUpdateGate.Begin();
        var terminal = TerminalService.Instance.CreateStandaloneTerminal("yt-dlp update");
        LastUpdateTerminal = terminal;
        var success = false;
        try
        {
            success = await RunYtDlpUpdateAsync(progress, terminal);
            return success;
        }
        finally
        {
            var result = success ? Loc.T("Update.UpdateCompleted") : Loc.T("AppUpdate.UpdateFailed");
            terminal.AppendLine(result);
            terminal.Complete(success);
            OperationNotices.Raise(Loc.T("OperationNotices.YtDlpUpdate"), result);
        }
    }

    internal static void ShowUpdateFailure(INotificationService? notifications, IUpdateService updater, bool automatic = false)
    {
        if (updater is not UpdateService { LastUpdateTerminal: { } terminal })
        {
            if (automatic)
                notifications?.ShowWarning(Loc.T("Update.UpdateFailed"), Loc.T("Update.FailedToAutoUpdateYt"));
            else
                notifications?.ShowError(Loc.T("Update.UpdateFailed"), Loc.T("Update.FailedToUpdateYtDlp"));
            return;
        }

        notifications?.Show(new AppNotification
        {
            Type = NotificationType.Error,
            Title = "yt-dlp update failed",
            Message = Loc.T("AppUpdate.OpenTheUpdateOutputTo"),
            ActionText = Loc.T("AppUpdate.ViewUpdateOutput"),
            OnAction = () => Dispatcher.UIThread.Post(() =>
            {
                if (App.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime
                    { MainWindow.DataContext: MainWindowViewModel main })
                    main.ShowTerminal(terminal);
            })
        });
    }

    private async Task<bool> RunYtDlpUpdateAsync(IProgress<double>? progress, TerminalInstance terminal)
    {
        try
        {
            Log.Information("Starting yt-dlp update");
            progress?.Report(0);

            var ytDlpPath = _settings.YtDlpPath;
            if (string.IsNullOrWhiteSpace(ytDlpPath))
            {
                ytDlpPath = "yt-dlp";
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = ytDlpPath,
                Arguments = "-U",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(startInfo);
            if (process == null)
            {
                terminal.AppendLine("Could not start yt-dlp.");
                Log.Error("Failed to start yt-dlp update process");
                return false;
            }

            progress?.Report(25);

            // Read output for progress indication
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            using (var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromMinutes(10)))
            {
                try
                {
                    await process.WaitForExitAsync(timeout.Token);
                }
                catch (OperationCanceledException)
                {
                    process.Kill(entireProcessTree: true);
                    terminal.AppendLine("yt-dlp did not finish updating within 10 minutes and was stopped.");
                    Log.Error("yt-dlp update did not finish within 10 minutes; ended it");
                    return false;
                }
            }

            var output = await outputTask;
            var error = await errorTask;
            AppendOutput(terminal, output, error);

            progress?.Report(75);

            progress?.Report(100);

            if (process.ExitCode != 0)
            {
                if ((output + error).Contains("with pip", StringComparison.OrdinalIgnoreCase))
                {
                    return await UpdateWithPipAsync(ytDlpPath, terminal);
                }

                Log.Error("yt-dlp update failed with exit code {ExitCode}: {Error}", process.ExitCode, error);
                return false;
            }

            // Check for "up to date" message or successful update
            var combinedOutput = output + error;
            // youtube-dl ends with 0 also when it could not update, or leaves that to pip or the system's packages
            if (DownloaderChoice.IsYoutubeDl(ytDlpPath) &&
                (combinedOutput.Contains("with a package manager", StringComparison.OrdinalIgnoreCase) ||
                 combinedOutput.Contains("ERROR:", StringComparison.Ordinal)))
            {
                Log.Error("youtube-dl did not update itself: {Output}", combinedOutput);
                return false;
            }

            if (combinedOutput.Contains("is up to date", StringComparison.OrdinalIgnoreCase))
            {
                Log.Information("yt-dlp is already up to date");
                return true;
            }

            if (combinedOutput.Contains("Updated", StringComparison.OrdinalIgnoreCase) ||
                combinedOutput.Contains("Updating to", StringComparison.OrdinalIgnoreCase))
            {
                Log.Information("yt-dlp update completed successfully");

                // Update stored version
                var newVersion = await GetInstalledYtDlpVersionAsync();
                if (!string.IsNullOrEmpty(newVersion))
                {
                    _settings.Update.InstalledYtDlpVersion = newVersion;
                    _settings.Update.LatestYtDlpVersion = newVersion;
                }

                return true;
            }

            // If we can't determine the result, assume success if exit code was 0
            Log.Information("yt-dlp update completed (exit code 0). Output: {Output}", combinedOutput);
            return true;
        }
        catch (Exception ex)
        {
            terminal.AppendLine(ex.Message);
            Log.Error(ex, "Error updating yt-dlp");
            return false;
        }
    }

    /// <summary>
    /// yt-dlp refuses to replace itself when pip installed it.
    /// </summary>
    private static void AppendOutput(TerminalInstance terminal, string output, string error)
    {
        if (!string.IsNullOrWhiteSpace(output))
            terminal.AppendLine(output.TrimEnd());
        if (!string.IsNullOrWhiteSpace(error))
            terminal.AppendLine(error.TrimEnd());
    }

    private async Task<bool> UpdateWithPipAsync(string ytDlpPath, TerminalInstance terminal)
    {
        var python = FindPython(ytDlpPath);
        if (python == null)
        {
            terminal.AppendLine("Could not find the Python installation that owns yt-dlp.");
            Log.Error("yt-dlp was installed with pip, but its Python was not found: YtDlpPath={YtDlpPath}", ytDlpPath);
            return false;
        }

        Log.Information("Updating yt-dlp with pip: Python={Python}", python);
        terminal.AppendLine("Trying the update through pip.");
        var startInfo = new ProcessStartInfo(python)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[] { "-m", "pip", "install", "--upgrade", "--disable-pip-version-check", "yt-dlp[default]" })
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo);
        if (process == null)
        {
            terminal.AppendLine("Could not start pip.");
            Log.Error("Failed to start pip: Python={Python}", python);
            return false;
        }

        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        AppendOutput(terminal, await output, await error);
        if (process.ExitCode != 0)
        {
            Log.Error("pip failed to update yt-dlp with exit code {ExitCode}: {Error}", process.ExitCode, await error);
            return false;
        }

        Log.Information("pip updated yt-dlp: {Output}", await output);
        var version = await GetInstalledYtDlpVersionAsync();
        if (!string.IsNullOrEmpty(version))
        {
            _settings.Update.InstalledYtDlpVersion = version;
        }

        return true;
    }

    /// <summary>
    /// The Python that a yt-dlp installed by pip belongs to. Its programs are in a folder beside or below it.
    /// </summary>
    internal static string? FindPython(string ytDlpPath)
    {
        var name = OperatingSystem.IsWindows() && !Path.HasExtension(ytDlpPath) ? ytDlpPath + ".exe" : ytDlpPath;
        var folders = Path.IsPathRooted(name)
            ? [string.Empty]
            : (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        var program = folders.Select(f => Path.Combine(f, name)).FirstOrDefault(File.Exists);
        var folder = Path.GetDirectoryName(program);
        if (string.IsNullOrEmpty(folder))
        {
            return null;
        }

        string[] candidates = OperatingSystem.IsWindows()
            ? [Path.Combine(folder, "python.exe"), Path.Combine(folder, "..", "python.exe")]
            : [Path.Combine(folder, "python3"), Path.Combine(folder, "python")];
        return candidates.Select(Path.GetFullPath).FirstOrDefault(File.Exists);
    }

    /// <inheritdoc />
    public string GetAppVersion() => AppUpdateService.GetInformationalAppVersion();

    /// <summary>
    /// Normalizes a version string by removing common prefixes
    /// </summary>
    private static string NormalizeVersion(string? version)
    {
        if (string.IsNullOrEmpty(version))
            return "0";

        // Remove common prefixes like 'v', 'V', etc.
        return version.TrimStart('v', 'V').Trim();
    }

    /// <summary>
    /// Compares two version strings
    /// </summary>
    /// <returns>Negative if v1 &lt; v2, positive if v1 &gt; v2, zero if equal</returns>
    private static int CompareVersions(string v1, string v2)
    {
        // yt-dlp uses date-based versions like 2024.01.15 or 2024.01.15.1
        // Simple string comparison works for date-based versions
        return string.Compare(v1, v2, StringComparison.OrdinalIgnoreCase);
    }
}
