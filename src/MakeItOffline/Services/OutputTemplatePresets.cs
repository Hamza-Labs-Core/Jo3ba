using System.Collections.Generic;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// A named yt-dlp file-name template preset, as the file-name editors show it.
/// </summary>
public sealed record OutputTemplatePreset(string Label, string Template, string Description) : ShownRecord;

/// <summary>
/// Built-in yt-dlp file-name template presets and the sample name the editors show.
/// </summary>
public static class OutputTemplatePresets
{
    public const string DefaultTemplate = FileNameTemplate.Default;

    /// <summary>The presets, in the order the editors show them. "Title" is the default.</summary>
    public static IReadOnlyList<OutputTemplatePreset> All =>
    [
        new(Loc.T("FileNames.PresetTitle"), "%(title)s.%(ext)s", Loc.T("FileNames.PresetTitleHint")),
        new(Loc.T("FileNames.PresetDateTitle"), "%(upload_date)s - %(title)s.%(ext)s", Loc.T("FileNames.PresetDateTitleHint")),
        new(Loc.T("FileNames.PresetChannelTitle"), "%(channel)s - %(title)s.%(ext)s", Loc.T("FileNames.PresetChannelTitleHint")),
        new(Loc.T("FileNames.PresetIndexTitle"), "%(playlist_index)03d - %(title)s.%(ext)s", Loc.T("FileNames.PresetIndexTitleHint")),
        new(Loc.T("FileNames.PresetTitleId"), "%(title)s [%(id)s].%(ext)s", Loc.T("FileNames.PresetTitleIdHint")),
        new(Loc.T("FileNames.PresetDateTitleId"), "%(upload_date)s - %(title)s [%(id)s].%(ext)s", Loc.T("FileNames.PresetDateTitleIdHint")),
        new(Loc.T("FileNames.PresetTitleResolution"), "%(title)s (%(resolution)s).%(ext)s", Loc.T("FileNames.PresetTitleResolutionHint"))
    ];

    /// <summary>A sample file name for a template, without the character and length options.</summary>
    public static string RenderPreview(string? template, string? extension = "mp4") =>
        FileNameTemplate.Preview(new FileNameRules { Template = template }, extension);
}
