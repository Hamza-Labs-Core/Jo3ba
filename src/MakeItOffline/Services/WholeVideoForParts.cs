using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using MakeItOffline.Avalonia.Exceptions;
using MakeItOffline.Avalonia.Models;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// A download of a part of a video, in a folder of its own: yt-dlp gives every part of a video the same file name and would
/// take one that is there for another. yt-dlp has FFmpeg fetch the part. FFmpeg does not use a VPN route or a SOCKS proxy;
/// there the whole video is downloaded instead, and the part is cut from the file. The folder has the same name in every
/// attempt, so a later one continues it; no file outside it is ever taken for the video.
/// </summary>
internal sealed class WholeVideoForParts
{
    /// <summary>Options whose times or files are those of the whole video, each with the shortest start of its name yt-dlp takes for it.</summary>
    private static readonly (string Name, string Shortest)[] ForWholeVideos =
        [("--sponsorblock-remove", "--sponsorblock-r"), ("--remove-chapters", "--remove-c"), ("--split-chapters", "--split-")];

    /// <param name="parts">The parts to cut out of the whole video; null when yt-dlp fetches the parts itself.</param>
    /// <param name="output">The output template of the finished file.</param>
    /// <param name="key">What makes this download another one than others in the same folder.</param>
    /// <param name="temporaryFolder">The folder set for unfinished files, or null.</param>
    /// <param name="several">Whether yt-dlp may fetch more than one part: each gets a folder of its own.</param>
    public WholeVideoForParts(IReadOnlyList<(TimeSpan Start, TimeSpan? End)>? parts, string output, string key, string? temporaryFolder, bool several = false)
    {
        Parts = parts ?? [];
        IsCut = parts != null;
        HasPartFolders = !IsCut && several;
        // Never the same folder for both: a whole video there would be taken for the part
        if (!IsCut)
            key += "\nfetched as parts";
        var (home, rest) = FileTypeNames.SplitForPaths(Path.GetDirectoryName(output) ?? string.Empty);
        FinalFolder = home;
        // In an output "%" and "$" start fields and variables
        var place = temporaryFolder == null || temporaryFolder.IndexOfAny(['%', '$']) >= 0 ? home : temporaryFolder;
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..12].ToLowerInvariant();
        Folder = Path.Combine(place, $".{name}{VideoCutService.WorkFolderMarker}");
        Output = Path.Combine(Folder, HasPartFolders ? "%(section_start)s-%(section_end)s" : string.Empty, rest, Path.GetFileName(output));
    }

    /// <summary>Whether the whole video is downloaded and the parts are cut out of it; else yt-dlp fetches the parts.</summary>
    public bool IsCut { get; }

    /// <summary>Whether <see cref="Folder"/> has a folder for each part.</summary>
    public bool HasPartFolders { get; }

    /// <summary>What <see cref="Folder"/> holds, for messages.</summary>
    public string Content => IsCut ? "the whole video" : "the part";

    public IReadOnlyList<(TimeSpan Start, TimeSpan? End)> Parts { get; }

    /// <summary>The folder the whole video is downloaded into. Everything in it is this download's.</summary>
    public string Folder { get; }

    /// <summary>Where what <see cref="Folder"/> holds belongs.</summary>
    public string FinalFolder { get; }

    /// <summary>The output template in <see cref="Folder"/>.</summary>
    public string Output { get; }

    public bool Contains(string? path) => path != null && FolderOf(path) is { } folder && AppPaths.SamePath(folder, Folder);

    /// <summary>The folder of a whole video that a file is in, or null.</summary>
    public static string? FolderOf(string path)
    {
        for (var folder = Path.GetDirectoryName(path); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
        {
            var name = Path.GetFileName(folder);
            if (name.Length == 13 + VideoCutService.WorkFolderMarker.Length && name[0] == '.' && name[1..13].All(char.IsAsciiHexDigitLower) &&
                name.EndsWith(VideoCutService.WorkFolderMarker, StringComparison.Ordinal))
                return folder;
        }

        return null;
    }

    /// <summary>Deletes the folder with all it holds. Returns why it is still there, or null.</summary>
    public static string? Delete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    /// <summary>All files of the whole video that <paramref name="partial"/> is one of, for a video that leaves the library.</summary>
    public static IReadOnlyList<string> FilesWith(string? partial)
    {
        if (partial == null || FolderOf(partial) is not { } folder || !Directory.Exists(folder))
            return [];
        try
        {
            return Directory.GetFiles(folder, "*", SearchOption.AllDirectories);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Deletes the folder of the whole video once its files are gone.</summary>
    public static void DeleteEmpty(string? partial)
    {
        if (partial != null && FolderOf(partial) is { } folder && Directory.Exists(folder) && FilesWith(partial).Count == 0)
            Delete(folder);
    }

    /// <summary>Leaves out what does not fit a video that a part is cut from. Returns the options left out.</summary>
    public static IReadOnlyList<string> LeaveOutOptions(OptionSet options)
    {
        var leftOut = new List<string>();
        options.CustomOptions = (options.CustomOptions ?? []).Where(option =>
        {
            var name = ForWholeVideos.FirstOrDefault(o => option.OptionStrings.Any(flag => VpnRouteArguments.Means(flag, o.Name, o.Shortest))).Name;
            if (name != null)
                leftOut.Add(name);
            return name == null;
        }).ToArray();
        if (!string.IsNullOrWhiteSpace(options.SponsorblockRemove))
            leftOut.Add("--sponsorblock-remove");
        if (options.RemoveChapters != null)
            leftOut.Add("--remove-chapters");
        if (options.SplitChapters)
            leftOut.Add("--split-chapters");
        (options.SponsorblockRemove, options.RemoveChapters, options.SplitChapters) = (null, null, false);
        return leftOut.Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>Whether the cut is to be exact (--force-keyframes-at-cuts), which encodes the video again.</summary>
    public static bool CutsExactly(OptionSet options)
    {
        var exact = options.ForceKeyframesAtCuts;
        foreach (var flag in (options.CustomOptions ?? []).SelectMany(o => o.OptionStrings))
        {
            if (VpnRouteArguments.Means(flag, "--force-keyframes-at-cuts", "--force-k"))
                exact = true;
            else if (VpnRouteArguments.Means(flag, "--no-force-keyframes-at-cuts", "--no-force-k"))
                exact = false;
        }

        return exact;
    }

    /// <summary>The --download-sections of the options, a profile's own among them.</summary>
    public static IReadOnlyList<string> SectionsOf(OptionSet options) =>
        (options.CustomOptions ?? []).Where(IsSections).OfType<Option<string>>().Select(o => o.Value ?? string.Empty).Where(v => v.Length > 0).ToList();

    public static void LeaveOutSections(OptionSet options) => options.CustomOptions = (options.CustomOptions ?? []).Where(o => !IsSections(o)).ToArray();

    private static bool IsSections(IOption option) => option.OptionStrings.Any(flag => VpnRouteArguments.Means(flag, "--download-sections", "--download-s"));

    /// <summary>The download is not started: the part could only be fetched past the route or proxy.</summary>
    /// <param name="through">"VPN route Proton 1" or "proxy socks5://host:1080".</param>
    public static DownloadException Refused(string sections, string through, string why)
    {
        var message = $"Not downloaded: only a part of the video is wanted ({sections}). Through the {through} the whole video is downloaded and " +
                      $"the part is cut from it, and {why}";
        return new DownloadException(message, message, string.Empty, DownloadErrorType.OptionLeavesRoute, isRetryable: false);
    }

    /// <summary>The whole video is there, but the part could not be cut from it.</summary>
    public static DownloadException NotCut(string part, string why)
    {
        var message = $"The part {part} could not be cut out of the video: {why}";
        return new DownloadException(message, message, string.Empty, DownloadErrorType.PartNotCut, isRetryable: false);
    }

    /// <summary>"0:10-0:20", or "1:00-end".</summary>
    public static string Describe((TimeSpan Start, TimeSpan? End) part) =>
        $"{VideoTimestamps.FormatTime(part.Start)}-{(part.End is { } end ? VideoTimestamps.FormatTime(end) : "end")}";
}
