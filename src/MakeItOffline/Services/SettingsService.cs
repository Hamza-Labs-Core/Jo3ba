using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service for persisting application settings to JSON file
/// </summary>
public class SettingsService : ISettingsService
{
    private readonly string _settingsPath;
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly ILoggerService _logger;

    // Settings, the VPN manager, theme changes and update checks can save at the same moment
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    /// <summary>
    /// Gets the current application settings instance
    /// </summary>
    public AppSettings Settings { get; private set; }

    public SettingsService()
        : this(null)
    {
    }

    public SettingsService(string? customSettingsPath)
    {
        _logger = LoggerService.ForContext<SettingsService>();
        if (string.IsNullOrWhiteSpace(customSettingsPath))
        {
            var appFolder = AppPaths.RoamingDataFolder;
            Directory.CreateDirectory(appFolder);
            _settingsPath = Path.Combine(appFolder, "settings.json");
        }
        else
        {
            var directory = Path.GetDirectoryName(customSettingsPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            _settingsPath = customSettingsPath;
        }

        _jsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        // Load settings on construction
        Settings = LoadSettings();
    }

    /// <summary>
    /// Load settings from file synchronously, or return defaults if file doesn't exist.
    /// Use this for startup when async is not possible.
    /// </summary>
    public AppSettings LoadSettings()
    {
        try
        {
            if (!File.Exists(_settingsPath))
                return SettingsDefaults.NewInstallation();
            var json = File.ReadAllText(_settingsPath);
            return Migrate(JsonSerializer.Deserialize<AppSettings>(json, _jsonOptions) ?? new AppSettings(), json);
        }
        catch (Exception ex)
        {
            // Log error but return defaults
            _logger.LogError(ex, "Error loading settings from: {SettingsPath}", _settingsPath);
        }

        return new AppSettings();
    }

    /// <summary>
    /// Load settings from file, or return defaults if file doesn't exist
    /// </summary>
    public async Task<AppSettings> LoadSettingsAsync()
    {
        try
        {
            if (!File.Exists(_settingsPath))
                return SettingsDefaults.NewInstallation();
            var json = await File.ReadAllTextAsync(_settingsPath);
            return Migrate(JsonSerializer.Deserialize<AppSettings>(json, _jsonOptions) ?? new AppSettings(), json);
        }
        catch (Exception ex)
        {
            // Log error but return defaults
            _logger.LogError(ex, "Error loading settings from: {SettingsPath}", _settingsPath);
        }

        return new AppSettings();
    }

    /// <summary>
    /// Save settings to file synchronously.
    /// Use this when immediate save is needed (e.g., theme changes).
    /// </summary>
    public void SaveSettings()
    {
        _writeGate.Wait();
        try
        {
            Settings.Window.CloseToTrayDefaultApplied = true;
            Settings.CopySubtitleChoiceToOldSwitch();
            Settings.Download.SubtitleListingArguments ??= string.Empty;
            WriteFile(JsonSerializer.Serialize(Settings, _jsonOptions));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving settings to: {SettingsPath}", _settingsPath);
            throw;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>
    /// Save settings to file
    /// </summary>
    public async Task SaveSettingsAsync(AppSettings settings)
    {
        await _writeGate.WaitAsync();
        try
        {
            settings.Window.CloseToTrayDefaultApplied = true;
            // The old subtitle switch is written as a copy of the new one, for older builds
            settings.CopySubtitleChoiceToOldSwitch();
            settings.Download.SubtitleListingArguments ??= string.Empty;
            WriteFile(JsonSerializer.Serialize(settings, _jsonOptions));

            // Keep the same object: other services hold on to it
            if (!ReferenceEquals(Settings, settings))
            {
                Settings.CopyFrom(settings);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving settings to: {SettingsPath}", _settingsPath);
            throw;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>
    /// Write the whole file next to the old one and then swap them, so that a crash or a reader at the same
    /// moment never sees half a file.
    /// </summary>
    private void WriteFile(string json)
    {
        var directory = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporary = _settingsPath + ".tmp";
        File.WriteAllText(temporary, json);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temporary, _settingsPath, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < MoveAttempts)
            {
                // Another program (a backup tool, an editor) is reading the file this moment
                Thread.Sleep(50 * attempt);
            }
        }
    }

    private const int MoveAttempts = 5;

    /// <summary>
    /// Reset settings to defaults
    /// </summary>
    public async Task ResetToDefaultsAsync()
    {
        var defaults = SettingsDefaults.NewInstallation();
        await SaveSettingsAsync(defaults);
    }

    /// <summary>
    /// Settings read from an older file, with their old choices moved to where they are kept now.
    /// </summary>
    private AppSettings Migrate(AppSettings settings, string json)
    {
        // A downloader with an unknown name got every option before the switch came: a renamed yt-dlp keeps them
        if (DownloaderChoice.WasYtDlpBefore(settings.YtDlpPath) && !HasSetting(json, nameof(AppSettings.FilterYtDlpOptions)))
        {
            settings.FilterYtDlpOptions = false;
            _logger.LogInformation("yt-dlp's own options stay on for the downloader {Program}, as before they could be left out",
                DownloaderChoice.Name(settings.YtDlpPath));
        }

        var wasSaving = settings.Download?.WriteSubtitles;
        if (settings.MigrateSubtitleChoices())
        {
            _logger.LogInformation("Subtitle settings moved to Settings → Subtitles: Save={Save}, AllLanguages={All}, Languages={Languages}, OldSaveAll={OldSaveAll}",
                settings.Subtitle.AutoDownload, settings.Subtitle.DownloadAllLanguages,
                string.Join(",", settings.Subtitle.PreferredLanguages), wasSaving ?? false);
        }

        // Older files, or no choice at all: a file without the sort was read with the new default already
        if (!HasSetting(json, nameof(AppSettings.LibrarySortDefaultApplied)) && HasSetting(json, nameof(AppSettings.LibrarySort)) &&
            settings.MigrateLibrarySort())
            _logger.LogInformation("The Library opens by upload date now, instead of by download date");

        // One box was used for both lists before subtitles got their own
        if (settings.Download is { SubtitleListingArguments: null } download)
            download.SubtitleListingArguments = download.FormatListingArguments ?? string.Empty;

        if (!settings.Window.CloseToTrayDefaultApplied)
        {
            if (settings.Window.ShowTrayIcon && !settings.Window.CloseToTray && !settings.Window.TrayNoticeShown)
            {
                settings.Window.CloseToTray = true;
                _logger.LogInformation("Migrated CloseToTray default to enabled for existing settings");
            }

            settings.Window.CloseToTrayDefaultApplied = true;
        }

        if (settings.Bandwidth?.UpgradeLegacySchedule() == true)
            _logger.LogInformation("Speed limit between certain hours moved to the timed limits: {Bandwidth}", settings.Bandwidth.GetDescription());

        if (settings.MapLegacyPaths(AppPaths.MapLegacy))
            _logger.LogInformation("Paths in the settings that name the Make-It-Offline data folder are used in the Jo3ba folder");

        return settings;
    }

    private static bool HasSetting(string json, string name)
    {
        using var file = JsonDocument.Parse(json);
        return file.RootElement.ValueKind == JsonValueKind.Object &&
               file.RootElement.EnumerateObject().Any(setting => setting.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Get the path to the settings file
    /// </summary>
    public string GetSettingsPath() => _settingsPath;
}
