using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>What stops an FFmpeg option set from being used or saved, in plain words.</summary>
public static partial class FFmpegOptionProblems
{
    /// <summary>The highest limit in Mbit/s, and the longest buffer in seconds.</summary>
    public const int MaxLimit = 1000;

    /// <summary>The first problem of the set, or null.</summary>
    public static string? Of(FFmpegOptionSet set)
    {
        if (!string.IsNullOrWhiteSpace(set.FileType) && !Extension().IsMatch(set.FileType.Trim()))
            return Loc.T("ConvertVideoDialog.FileTypeNotValid");
        if (!set.NamePatternIsValid())
            return Loc.T("ConvertVideoDialog.NameMatchesNotValid");
        if (set is { TwoPass: true, Output: FFmpegOutput.Media, OnlyAdditionalArgs: false } &&
            !string.IsNullOrEmpty(set.VideoCodec) && string.IsNullOrEmpty(set.VideoBitrate))
            return Loc.T("ConvertVideoDialog.TargetBitrateNeeded");
        return set.LimitMbps is < 0 or > MaxLimit || set.LimitBufferSeconds is < 0 or > MaxLimit
            ? Loc.F("ConvertVideoDialog.LimitNotValid", MaxLimit)
            : null;
    }

    [GeneratedRegex(@"\A\.?[A-Za-z0-9]{1,16}\z")]
    private static partial Regex Extension();
}
