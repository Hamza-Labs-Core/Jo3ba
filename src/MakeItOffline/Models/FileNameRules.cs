using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// How downloaded files are named: a yt-dlp file-name template and the options that change the characters and
/// length of the name. Set in Settings → Downloads, in a download profile and for a channel or playlist; the most
/// specific one that sets anything is used as a whole (subscription, then profile, then Settings), see
/// <see cref="Services.FileNameTemplate.Resolve"/>.
/// </summary>
/// <remarks>
/// A template is a file name only (no folders): the video's folder always comes from the channel, the playlist or
/// Settings. Only <see cref="TypeFolders"/> holds folders, for the files saved with a video; they are mapped with
/// <see cref="Services.AppPaths.MapLegacy"/> when read.
/// </remarks>
public sealed class FileNameRules
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>The yt-dlp output template (-o), e.g. "%(upload_date)s - %(title)s.%(ext)s". Empty uses "%(title)s.%(ext)s".</summary>
    public string? Template { get; set; }

    /// <summary>Optional yt-dlp templates keyed by output type. Empty entries use the default.</summary>
    public Dictionary<string, string>? TypeTemplates { get; set; }

    /// <summary>
    /// Optional folders keyed by output type, or "temp" for unfinished downloads: a sub-folder of the video's folder, or
    /// a full path. Empty entries stay in the video's folder.
    /// </summary>
    public Dictionary<string, string>? TypeFolders { get; set; }

    /// <summary>
    /// The names in <see cref="TypeTemplates"/> are the whole file name. Otherwise the video's name comes first.
    /// </summary>
    public bool ExactTypeNames { get; set; }

    public Dictionary<string, string>? NormalizedTemplates() => WithoutBlanks(TypeTemplates);

    public Dictionary<string, string>? NormalizedFolders() => WithoutBlanks(TypeFolders);

    private static Dictionary<string, string>? WithoutBlanks(Dictionary<string, string>? texts)
    {
        var values = texts?.Where(kv => !string.IsNullOrWhiteSpace(kv.Value))
            .ToDictionary(kv => kv.Key, kv => kv.Value.Trim());
        return values?.Count > 0 ? values : null;
    }

    /// <summary>Folders inside the data folders the app had under its old name are read as being in the new ones.</summary>
    internal static Dictionary<string, string>? MapFolders(Dictionary<string, string>? folders) =>
        folders?.ToDictionary(kv => kv.Key, kv => Services.AppPaths.MapLegacy(kv.Value) ?? string.Empty);

    internal static Dictionary<string, string>? ReadTemplates(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(json); }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// A profile from another computer: its sub-folders are kept, its full paths are not (an import cannot name a place
    /// on this disk). <paramref name="removed"/> says whether any was left out.
    /// </summary>
    internal static string? ImportedFolders(string? json, out bool removed)
    {
        var folders = WithoutBlanks(ReadTemplates(json));
        var kept = folders?.Where(kv => Services.FileTypeNames.IsSubFolder(kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value);
        removed = folders?.Count > (kept?.Count ?? 0);
        return kept?.Count > 0 ? JsonSerializer.Serialize(kept) : null;
    }

    /// <summary>ASCII letters, digits, '-' and '_' only, spaces become '_' (--restrict-filenames).</summary>
    public bool RestrictToAscii { get; set; }

    /// <summary>Names Windows accepts, also when saved on Linux or macOS (--windows-filenames).</summary>
    public bool WindowsSafe { get; set; }

    /// <summary>The most characters a name has before its extension (--trim-filenames); null has no limit.</summary>
    public int? MaxLength { get; set; }

    /// <summary>Characters replaced in the title and the other text fields of the name (--replace-in-metadata).</summary>
    public string? ReplaceCharacters { get; set; }

    /// <summary>What <see cref="ReplaceCharacters"/> become; empty removes them.</summary>
    public string ReplaceWith { get; set; } = "_";

    /// <summary>True when anything is set, so this level decides how files are named.</summary>
    [JsonIgnore]
    public bool HasAny =>
        TypeTemplates?.Values.Any(t => !string.IsNullOrWhiteSpace(t)) == true ||
        TypeFolders?.Values.Any(t => !string.IsNullOrWhiteSpace(t)) == true ||
        !string.IsNullOrWhiteSpace(Template) || RestrictToAscii || WindowsSafe || MaxLength is > 0 ||
        !string.IsNullOrEmpty(ReplaceCharacters);

    /// <summary>The template that is used: the one set, or "%(title)s.%(ext)s".</summary>
    [JsonIgnore]
    public string EffectiveTemplate => string.IsNullOrWhiteSpace(Template) ? Services.FileNameTemplate.Default : Template.Trim();

    public FileNameRules Clone() => new()
    {
        Template = Template,
        TypeTemplates = TypeTemplates == null ? null : new(TypeTemplates),
        TypeFolders = TypeFolders == null ? null : new(TypeFolders),
        ExactTypeNames = ExactTypeNames,
        RestrictToAscii = RestrictToAscii,
        WindowsSafe = WindowsSafe,
        MaxLength = MaxLength,
        ReplaceCharacters = ReplaceCharacters,
        ReplaceWith = ReplaceWith
    };

    /// <summary>The rules as saved for a channel or playlist; null when nothing is set.</summary>
    public string? ToJson() => HasAny ? JsonSerializer.Serialize(Normalized(), JsonOptions) : null;

    /// <summary>Rules saved by <see cref="ToJson"/>; null when there are none or the text cannot be read.</summary>
    public static FileNameRules? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            var rules = JsonSerializer.Deserialize<FileNameRules>(json, JsonOptions);
            if (rules is not { HasAny: true })
                return null;
            rules.TypeFolders = MapFolders(rules.TypeFolders);
            return rules;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A copy with blank text cleared and a limit of 0 read as no limit.</summary>
    public FileNameRules Normalized() => new()
    {
        TypeTemplates = NormalizedTemplates(),
        TypeFolders = NormalizedFolders(),
        ExactTypeNames = ExactTypeNames && NormalizedTemplates() != null,
        Template = string.IsNullOrWhiteSpace(Template) ? null : Template.Trim(),
        RestrictToAscii = RestrictToAscii,
        WindowsSafe = WindowsSafe,
        MaxLength = MaxLength is > 0 ? MaxLength : null,
        ReplaceCharacters = string.IsNullOrEmpty(ReplaceCharacters) ? null : ReplaceCharacters,
        ReplaceWith = ReplaceWith ?? string.Empty
    };

    public override string ToString() =>
        $"Template={EffectiveTemplate}, TypeTemplates={Describe(TypeTemplates)}, ExactTypeNames={ExactTypeNames}, " +
        $"TypeFolders={Describe(TypeFolders)}, RestrictToAscii={RestrictToAscii}, WindowsSafe={WindowsSafe}, " +
        $"MaxLength={MaxLength?.ToString() ?? "none"}, Replace={(string.IsNullOrEmpty(ReplaceCharacters) ? "none" : $"'{ReplaceCharacters}' -> '{ReplaceWith}'")}";

    private static string Describe(Dictionary<string, string>? values) =>
        WithoutBlanks(values) is { } set ? string.Join("; ", set.Select(kv => $"{kv.Key}:{kv.Value}")) : "none";
}
