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

    /// <summary>
    /// The parts "Add to name" offers, like Tartube's "Add to template" lists: what each is called, and its field. Dates
    /// and lengths have a format, because yt-dlp gives them as 20261210 and as seconds.
    /// </summary>
    public static IReadOnlyList<(string Label, string Field)> Parts =>
    [
        (Loc.T("Library.Title"), "%(title)s"),
        (Loc.T("VideoInfo.VideoId"), "%(id)s"),
        (Loc.T("ChannelDetailsPanel.ChannelName"), "%(channel)s"),
        (Loc.T("Common.Uploader"), "%(uploader)s"),
        (Loc.T("FileNames.PartPlaylist"), "%(playlist)s"),
        (Loc.T("FileNames.PartIndex"), "%(playlist_index)03d"),
        (Loc.T("FileNames.PartUploadDate"), "%(upload_date>%Y-%m-%d)s"),
        (Loc.T("FileNames.PartReleaseDate"), "%(release_date>%Y-%m-%d)s"),
        (Loc.T("Library.Duration"), "%(duration>%H-%M-%S)s"),
        (Loc.T("Common.Quality"), "%(height)sp"),
        (Loc.T("FileNames.PartResolution"), "%(resolution)s"),
        (Loc.T("FileNames.PartFps"), "%(fps)s"),
        (Loc.T("DownloadRules.Views"), "%(view_count)s"),
        (Loc.T("FileNames.PartLikes"), "%(like_count)s"),
        (Loc.T("FileNames.PartLanguage"), "%(language)s"),
        (Loc.T("FileNames.PartWebsite"), "%(extractor_key)s")
    ];

    /// <summary>The template with one more part at its end, before the extension.</summary>
    public static string AddPart(string? template, string field)
    {
        const string extension = ".%(ext)s";
        var current = string.IsNullOrWhiteSpace(template) ? DefaultTemplate : template.TrimEnd();
        var name = current.EndsWith(extension, System.StringComparison.Ordinal) ? current[..^extension.Length] : current;
        return (name.Length == 0 ? field : $"{name} - {field}") + extension;
    }

    /// <summary>A sample file name for a template, without the character and length options.</summary>
    public static string RenderPreview(string? template, string? extension = "mp4") =>
        FileNameTemplate.Preview(new FileNameRules { Template = template }, extension);
}
