using System;
using System.IO;
using System.Text.Json;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The saved settings logging needs before the application has started: the log detail and Splunk.
/// They are read from the same settings file Settings saves.
/// </summary>
public static class StartupSettings
{
    public const string LogLevelVariable = "MAKEITOFFLINE_LOG_LEVEL";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    /// <summary>The settings file Settings saves.</summary>
    public static string SettingsPath => Path.Combine(AppPaths.RoamingRoot, "Make-It-Offline", "settings.json");

    /// <summary>An older place Splunk settings were read from; still read when there is nothing in Settings.</summary>
    public static string LegacySettingsPath => Path.Combine(AppPaths.LocalRoot, "Make-It-Offline", "appsettings.json");

    /// <summary>Read a settings file, or null when it is missing or cannot be read.</summary>
    public static AppSettings? Read(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), JsonOptions) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Logging is not set up yet
            Console.WriteLine($"Warning: could not read settings from {path}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// How much to log: the environment variable when it is set (for troubleshooting a single run), otherwise the
    /// "Log detail" setting, otherwise Information.
    /// </summary>
    public static string LogLevel(string? environmentValue, AppSettings? saved)
    {
        if (!string.IsNullOrWhiteSpace(environmentValue))
        {
            return environmentValue.Trim();
        }

        return string.IsNullOrWhiteSpace(saved?.LogLevel) ? "Information" : saved.LogLevel;
    }

    /// <summary>
    /// Splunk as set in Settings when it is turned on there, otherwise from the older settings file.
    /// </summary>
    public static SplunkSettings? Splunk(AppSettings? saved, AppSettings? legacy)
    {
        if (saved?.Splunk is { Enabled: true } fromSettings)
        {
            return fromSettings;
        }

        return legacy?.Splunk;
    }

    /// <summary>
    /// Splunk from the MAKEITOFFLINE_SPLUNK_* environment variables, or null unless MAKEITOFFLINE_SPLUNK_ENABLED is
    /// "true". Unset values take <see cref="SplunkSettings"/>' defaults: the address is the HTTP Event Collector's
    /// (port 8088), never Splunk's management port (8089), which does not accept events.
    /// </summary>
    public static SplunkSettings? SplunkFromEnvironment(Func<string, string?> getVariable)
    {
        if (!string.Equals(getVariable("MAKEITOFFLINE_SPLUNK_ENABLED"), "true", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var defaults = new SplunkSettings();
        string Value(string name, string fallback) =>
            getVariable(name) is { Length: > 0 } value ? value : fallback;

        return new SplunkSettings
        {
            Enabled = true,
            Host = Value("MAKEITOFFLINE_SPLUNK_HOST", defaults.Host),
            Token = Value("MAKEITOFFLINE_SPLUNK_TOKEN", string.Empty),
            Index = Value("MAKEITOFFLINE_SPLUNK_INDEX", "main"),
            Source = Value("MAKEITOFFLINE_SPLUNK_SOURCE", "makeitoffline"),
            SourceType = Value("MAKEITOFFLINE_SPLUNK_SOURCETYPE", "_json"),
            SkipCertificateValidation = string.Equals(
                getVariable("MAKEITOFFLINE_SPLUNK_SKIP_CERT_VALIDATION"), "true", StringComparison.OrdinalIgnoreCase)
        };
    }
}
