using System;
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
/// A template is a file name only (no folders), so nothing here is a path: the folder always comes from the
/// channel, the playlist or Settings.
/// </remarks>
public sealed class FileNameRules
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>The yt-dlp output template (-o), e.g. "%(upload_date)s - %(title)s.%(ext)s". Empty uses "%(title)s.%(ext)s".</summary>
    public string? Template { get; set; }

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
        !string.IsNullOrWhiteSpace(Template) || RestrictToAscii || WindowsSafe || MaxLength is > 0 ||
        !string.IsNullOrEmpty(ReplaceCharacters);

    /// <summary>The template that is used: the one set, or "%(title)s.%(ext)s".</summary>
    [JsonIgnore]
    public string EffectiveTemplate => string.IsNullOrWhiteSpace(Template) ? Services.FileNameTemplate.Default : Template.Trim();

    public FileNameRules Clone() => new()
    {
        Template = Template,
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
            return rules is { HasAny: true } ? rules : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A copy with blank text cleared and a limit of 0 read as no limit.</summary>
    public FileNameRules Normalized() => new()
    {
        Template = string.IsNullOrWhiteSpace(Template) ? null : Template.Trim(),
        RestrictToAscii = RestrictToAscii,
        WindowsSafe = WindowsSafe,
        MaxLength = MaxLength is > 0 ? MaxLength : null,
        ReplaceCharacters = string.IsNullOrEmpty(ReplaceCharacters) ? null : ReplaceCharacters,
        ReplaceWith = ReplaceWith ?? string.Empty
    };

    public override string ToString() =>
        $"Template={EffectiveTemplate}, RestrictToAscii={RestrictToAscii}, WindowsSafe={WindowsSafe}, " +
        $"MaxLength={MaxLength?.ToString() ?? "none"}, Replace={(string.IsNullOrEmpty(ReplaceCharacters) ? "none" : $"'{ReplaceCharacters}' -> '{ReplaceWith}'")}";
}
