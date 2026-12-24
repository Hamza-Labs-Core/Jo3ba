using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>One setting an import changes: its name (such as <c>Download.WriteThumbnail</c>) and both values as text.</summary>
public sealed record SettingsChange(string Name, string OldValue, string NewValue);

/// <summary>One setting in the file that an import leaves as it is, and why.</summary>
public sealed record SettingsSkip(string Name, string Reason);

/// <summary>What importing a settings file would do. Nothing is changed until it is applied.</summary>
public sealed class SettingsImportPreview
{
    internal SettingsImportPreview(JsonObject merged, int formatVersion, string? appVersion,
        IReadOnlyList<SettingsChange> changes, IReadOnlyList<SettingsSkip> skipped, IReadOnlyList<string> unknown)
    {
        Merged = merged;
        FormatVersion = formatVersion;
        AppVersion = appVersion;
        Changes = changes;
        Skipped = skipped;
        Unknown = unknown;
    }

    /// <summary>The current settings with the changes in them.</summary>
    internal JsonObject Merged { get; }

    public int FormatVersion { get; }

    /// <summary>The Jo3ba version that wrote the file, when it says.</summary>
    public string? AppVersion { get; }

    public IReadOnlyList<SettingsChange> Changes { get; }

    public IReadOnlyList<SettingsSkip> Skipped { get; }

    /// <summary>Settings this version of Jo3ba does not have; they are ignored.</summary>
    public IReadOnlyList<string> Unknown { get; }

    public bool HasChanges => Changes.Count > 0;
}

/// <summary>
/// Exports the app settings to a JSON file and imports them back, here or on another computer. Secrets
/// (passwords, keys, tokens, VPN servers) and what belongs to this computer only are never written; paths to
/// programs and folders are written, and an import only takes one when it exists on the computer importing.
/// Site logins and cookie files are not settings: they live in the secret store and are never part of this.
/// </summary>
public static class SettingsPortabilityService
{
    /// <summary>The <c>format</c> value of a settings file.</summary>
    public const string FormatName = "jo3ba-settings";

    /// <summary>The newest file format this version writes and reads.</summary>
    public const int CurrentFormatVersion = 1;

    /// <summary>How many backups of the settings an import keeps.</summary>
    public const int BackupsToKeep = 10;

    private static readonly ILoggerService Logger = LoggerService.ForContext(nameof(SettingsPortabilityService));

    // The same as SettingsService, so the names and values are those of settings.json
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private static readonly JsonNodeOptions NodeOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Passwords, keys, tokens and the VPN servers with their private keys: never exported or imported.</summary>
    public static IReadOnlyList<string> Secrets { get; } =
    [
        "Proxy.Username", "Proxy.Password", "Proxy.ProxyList", "Network.GeoVerificationProxy", "Splunk.Token", "Translation.DeepL.ApiKey", "ManagedVpnRoutes", "VpnGateways",
        "OtherLogins.ProtectedVideoPassword", "OtherLogins.ProtectedTwoFactorCode", "OtherLogins.ProtectedAdobePassPassword"
    ];

    /// <summary>Records of what happened on this computer, and starting with the system: never exported or imported.</summary>
    public static IReadOnlyList<string> ThisComputerOnly { get; } =
    [
        "HasShownWelcomeScreen", "Download.PendingUrls", "AutoDeleteLastRunUtc", "LibrarySystemViewsOpen", "LastDownloadSessionStartedAt", "Window.StartWithSystem",
        "Window.CloseToTrayDefaultApplied", "Window.TrayNoticeShown", "Update.LastYtDlpUpdateCheck",
        "Update.InstalledYtDlpVersion", "Update.LatestYtDlpVersion", "Update.LastAppUpdateCheck", "Update.LatestAppVersion"
    ];

    /// <summary>
    /// Programs Jo3ba starts, what it passes to them, and yt-dlp's config file, which can name programs too: exported for
    /// reading, but never imported. A settings file from someone else could otherwise run anything here.
    /// </summary>
    public static IReadOnlyList<string> ProgramPaths { get; } =
    [
        "YtDlpPath", "FFmpegPath", "Download.ExternalDownloader", "Download.ExternalDownloaderArgs", "Download.Aria2Path",
        "Download.StreamlinkPath", "JavaScriptRuntimePath", "ExternalPlayerPath", "ExternalPlayerArguments",
        "OtherLogins.YtDlpConfigFilePath"
    ];

    /// <summary>Files and folders the user made: imported when they exist here.</summary>
    public static IReadOnlyList<string> OwnFiles { get; } = ["OtherLogins.NetrcLocation"];

    /// <summary>Folders and files Jo3ba creates: imported when they or the folder they go in exist here.</summary>
    public static IReadOnlyList<string> CreatedPaths { get; } = ["DownloadFolder", "Download.DownloadArchivePath"];

    /// <summary>The settings file: the settings without secrets, with the format, the app version and the date.</summary>
    public static string Export(AppSettings settings, string appVersion, DateTime? exportedUtc = null)
    {
        var values = ToNode(settings);
        foreach (var name in Secrets.Concat(ThisComputerOnly))
            Remove(values, name);

        var file = new JsonObject
        {
            ["format"] = FormatName,
            ["formatVersion"] = CurrentFormatVersion,
            ["appVersion"] = appVersion,
            ["exportedAtUtc"] = (exportedUtc ?? DateTime.UtcNow).ToString("O"),
            ["pathsFromThisComputer"] = new JsonArray(ProgramPaths.Concat(OwnFiles).Concat(CreatedPaths).Select(n => (JsonNode?)JsonValue.Create(n)).ToArray()),
            ["settings"] = values
        };
        Logger.LogInformation("Settings exported: Format={Format}, Version={Version}, Left out={LeftOut}",
            FormatName, CurrentFormatVersion, string.Join(",", Secrets.Concat(ThisComputerOnly)));
        return file.ToJsonString(JsonOptions);
    }

    /// <summary>Writes <see cref="Export"/> to a file.</summary>
    public static async Task ExportToFileAsync(AppSettings settings, string path, string appVersion)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(path, Export(settings, appVersion));
        Logger.LogInformation("Settings file written: {Path}", path);
    }

    /// <summary>
    /// What importing <paramref name="json"/> into <paramref name="current"/> would change. Settings this version
    /// does not have are ignored; values of the wrong kind, secrets and missing paths are skipped.
    /// </summary>
    /// <exception cref="InvalidDataException">Not a Jo3ba settings file, or one from a newer version.</exception>
    public static SettingsImportPreview Preview(AppSettings current, string json)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json ?? string.Empty, NodeOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(Loc.F("Settings.Transfer.NotValidJson", ex.Message), ex);
        }

        if (root is not JsonObject file || !string.Equals(Text(file["format"]), FormatName, StringComparison.Ordinal))
            throw new InvalidDataException(Loc.T("Settings.Transfer.NotASettingsFile"));

        if (file["formatVersion"] is not JsonValue versionValue || !versionValue.TryGetValue<int>(out var version) || version < 1)
            throw new InvalidDataException(Loc.T("Settings.Transfer.NoFormatVersion"));

        if (version > CurrentFormatVersion)
            throw new InvalidDataException(Loc.F("Settings.Transfer.FromNewerVersion", version));

        if (file["settings"] is not JsonObject incoming)
            throw new InvalidDataException(Loc.T("Settings.Transfer.NoSettingsInFile"));

        var merged = ToNode(current);
        var changes = new List<SettingsChange>();
        var skipped = new List<SettingsSkip>();
        var unknown = new List<string>();
        Compare(merged, incoming, string.Empty, changes, skipped, unknown);

        Logger.LogInformation(
            "Settings file read: Format={Version}, App={App}, Changes={Changes}, Skipped={Skipped}, Unknown={Unknown}, Names={Names}",
            version, Text(file["appVersion"]) ?? "(not given)", changes.Count, skipped.Count, unknown.Count,
            string.Join(",", changes.Select(c => c.Name)));
        return new SettingsImportPreview(merged, version, Text(file["appVersion"]), changes, skipped, unknown);
    }

    /// <summary>Reads a settings file and says what importing it would change.</summary>
    public static async Task<SettingsImportPreview> PreviewFileAsync(AppSettings current, string path) =>
        Preview(current, await File.ReadAllTextAsync(path));

    /// <summary>
    /// Puts the changes of <paramref name="preview"/> into <paramref name="target"/>, the application's own settings
    /// object. Only the changed values are set, in the objects that hold them now, so everyone who holds or watches
    /// one of them (the tray watches <see cref="AppSettings.Window"/>) sees the new values.
    /// </summary>
    public static void Apply(AppSettings target, SettingsImportPreview preview)
    {
        var incoming = JsonSerializer.Deserialize<AppSettings>(preview.Merged.ToJsonString(), JsonOptions)
                       ?? throw new InvalidDataException(Loc.T("Settings.Transfer.CouldNotRead"));
        foreach (var change in preview.Changes)
            SetValue(target, incoming, change.Name.Split('.'));
        if (target.Bandwidth?.UpgradeLegacySchedule() == true)
            Logger.LogInformation("Imported speed limit between certain hours moved to the timed limits: {Bandwidth}", target.Bandwidth.GetDescription());

        Logger.LogInformation("Settings imported: Changed={Names}", string.Join(",", preview.Changes.Select(c => c.Name)));
    }

    /// <summary>Copies the value at <paramref name="path"/> from <paramref name="source"/> to <paramref name="target"/>.</summary>
    private static void SetValue(object target, object source, IReadOnlyList<string> path)
    {
        var property = target.GetType().GetProperty(path[0]);
        if (property is not { CanRead: true, CanWrite: true })
        {
            Logger.LogWarning("Imported setting not applied, no such property: {Name}", string.Join(".", path));
            return;
        }

        var value = property.GetValue(source);
        if (path.Count > 1 && property.GetValue(target) is { } inner && value != null)
        {
            SetValue(inner, value, path.Skip(1).ToList());
            return;
        }

        property.SetValue(target, value);
    }

    /// <summary>
    /// Saves a copy of the settings as they are now, before an import changes them, in <paramref name="folder"/>.
    /// Keeps the newest <see cref="BackupsToKeep"/> copies. The copy stays on this computer, so it keeps everything.
    /// </summary>
    /// <returns>The path of the copy.</returns>
    public static async Task<string> BackUpAsync(AppSettings current, string folder, DateTime? nowLocal = null)
    {
        Directory.CreateDirectory(folder);
        var when = nowLocal ?? DateTime.Now;
        var path = Path.Combine(folder, FormattableString.Invariant($"settings-before-import-{when:yyyyMMdd-HHmmss}.json"));
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(current, JsonOptions));
        foreach (var old in Directory.GetFiles(folder, "settings-before-import-*.json")
                     // Not by name: older versions wrote the year of the computer's calendar, such as 2569
                     .Where(f => Path.GetFileName(f) != Path.GetFileName(path))
                     .OrderByDescending(File.GetLastWriteTimeUtc)
                     .ThenByDescending(f => Path.GetFileName(f), StringComparer.Ordinal)
                     .Skip(BackupsToKeep - 1))
        {
            try
            {
                File.Delete(old);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logger.LogWarning("Old settings backup not deleted: {Path}: {Error}", old, ex.Message);
            }
        }

        Logger.LogInformation("Settings backed up before import: {Path}", path);
        return path;
    }

    private static void Compare(JsonObject merged, JsonObject incoming, string prefix,
        List<SettingsChange> changes, List<SettingsSkip> skipped, List<string> unknown)
    {
        foreach (var (key, value) in incoming.ToList())
        {
            var existing = merged.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));
            if (existing.Key == null)
            {
                unknown.Add(prefix + key);
                continue;
            }

            var name = prefix + existing.Key;
            var currentValue = existing.Value;
            if (Secrets.Contains(name) || ThisComputerOnly.Contains(name))
            {
                skipped.Add(new SettingsSkip(name, Loc.T("Settings.Transfer.KeptBelongsToThisComputer")));
                continue;
            }

            if (currentValue is JsonObject currentObject && value is JsonObject incomingObject)
            {
                Compare(currentObject, incomingObject, name + ".", changes, skipped, unknown);
                continue;
            }

            if (!SameKind(currentValue, value))
            {
                skipped.Add(new SettingsSkip(name, Loc.T("Settings.Transfer.SkippedEmptyOrWrongForm")));
                continue;
            }

            if (JsonNode.DeepEquals(currentValue, value))
                continue;

            if (ProgramPaths.Contains(name))
            {
                skipped.Add(new SettingsSkip(name, Loc.T("Settings.Transfer.KeptProgram")));
                continue;
            }

            if (name == nameof(AppSettings.FFmpegOptionSets) && SavedOptionFiles.ProblemOf(value) is { } setsProblem)
            {
                skipped.Add(new SettingsSkip(name, setsProblem));
                continue;
            }

            if (Text(value) is { } path && !PathIsHere(name, path))
            {
                skipped.Add(new SettingsSkip(name, Loc.F("Settings.Transfer.KeptPathNotOnThisComputer", path)));
                continue;
            }

            merged[existing.Key] = value?.DeepClone();
            if (!CanRead(merged))
            {
                merged[existing.Key] = currentValue?.DeepClone();
                skipped.Add(new SettingsSkip(name, Loc.T("Settings.Transfer.SkippedNotValid")));
                continue;
            }

            changes.Add(new SettingsChange(name, Show(currentValue), Show(value)));
        }
    }

    /// <summary>Whether the settings with this value in them still read as settings.</summary>
    private static bool CanRead(JsonObject node)
    {
        var root = node;
        while (root.Parent is JsonObject parent)
            root = parent;
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(root.ToJsonString(), JsonOptions) != null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException or FormatException)
        {
            return false;
        }
    }

    /// <summary>The folders by file type: a sub-folder name is no place on this computer, a full path is.</summary>
    private const string TypeFolderPrefix = "Download.FileNames.TypeFolders.";

    private static bool PathIsHere(string name, string value)
    {
        if (value.Length == 0)
            return true;

        if (OwnFiles.Contains(name))
            return File.Exists(value) || Directory.Exists(value);

        if (CreatedPaths.Contains(name) ||
            (name.StartsWith(TypeFolderPrefix, StringComparison.Ordinal) && !FileTypeNames.IsSubFolder(value)))
        {
            var parent = Path.GetDirectoryName(value.TrimEnd('/', '\\'));
            return Directory.Exists(value) || File.Exists(value) || (!string.IsNullOrEmpty(parent) && Directory.Exists(parent));
        }

        return true;
    }

    private static string Kind(JsonNode? node) => node switch
    {
        null => "null",
        JsonObject => "object",
        JsonArray => "array",
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.True or JsonValueKind.False => "bool",
            JsonValueKind.Number => "number",
            JsonValueKind.String => "string",
            _ => "other"
        },
        _ => "other"
    };

    /// <summary>
    /// Whether a value from the file can take the place of the current one. A setting that is empty now takes any
    /// simple value (whether it fits is checked when it is read); an empty value never replaces one that is set.
    /// </summary>
    private static bool SameKind(JsonNode? current, JsonNode? incoming)
    {
        var now = Kind(current);
        var then = Kind(incoming);
        return now == then || (now == "null" && then is "string" or "number" or "bool");
    }

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>A value as the confirmation shows it.</summary>
    private static string Show(JsonNode? node)
    {
        var text = node switch
        {
            null => "(empty)",
            JsonArray array when array.All(i => i is JsonValue) => array.Count == 0
                ? "(none)"
                : string.Join(", ", array.Select(i => Text(i) ?? i?.ToJsonString() ?? "")),
            JsonArray array => array.Count == 1 ? Loc.T("Settings.Transfer.OneItem") : Loc.F("Settings.Transfer.Items", array.Count),
            JsonValue value when Text(value) is { } s => s.Length == 0 ? "(empty)" : s,
            JsonValue value when value.GetValueKind() is JsonValueKind.True => "on",
            JsonValue value when value.GetValueKind() is JsonValueKind.False => "off",
            _ => node.ToJsonString()
        };
        return text.Length > 80 ? text[..77] + "…" : text;
    }

    private static JsonObject ToNode(AppSettings settings) =>
        (JsonObject)JsonNode.Parse(JsonSerializer.Serialize(settings, JsonOptions), NodeOptions)!;

    private static void Remove(JsonObject root, string name)
    {
        var parts = name.Split('.');
        var node = root;
        foreach (var part in parts[..^1])
        {
            if (node[part] is not JsonObject child)
                return;
            node = child;
        }

        node.Remove(parts[^1]);
    }
}
