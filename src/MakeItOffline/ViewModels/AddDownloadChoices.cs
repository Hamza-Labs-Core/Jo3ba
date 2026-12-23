using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// One entry of Add Download's format list (DL29): a format yt-dlp offers, or "Profile's quality", which follows the
/// download profile or Settings.
/// </summary>
public sealed class FormatChoice : ShownItem
{
    public FormatChoice(VideoFormatEntry? format) => Format = format;

    /// <summary>The first entry: no format of its own, the profile decides.</summary>
    public static FormatChoice ProfileQuality { get; } = new(null);

    /// <summary>The format, or null for "Profile's quality".</summary>
    public VideoFormatEntry? Format { get; }

    public string Label => Format?.Summary ?? Loc.T("Download.ProfileQuality");

    public override string ToString() => Label;
}

/// <summary>One subtitle language in Add Download's list (DL29), ticked to save it with this download.</summary>
public sealed partial class SubtitleChoice : ShownObject
{
    public SubtitleChoice(SubtitleTrack track) => Track = track;

    public SubtitleTrack Track { get; }

    public string Label => Track.Label;

    /// <summary>The name screen readers and the command line use: "Subtitles: English (en)".</summary>
    public string AutomationName => Loc.F("Download.SubtitleChoiceName", Track.Label);

    [ObservableProperty]
    private bool _isSelected;
}
