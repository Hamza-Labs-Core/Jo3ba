using System.Collections.Generic;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Why a download only checks its video: the video's own switch, or that of <paramref name="Parent"/>.</summary>
/// <param name="VideoId">The video in the library.</param>
/// <param name="Parent">The channel, playlist or library folder whose switch is on; null for the video's own.</param>
/// <param name="AddsToLibrary">
/// Not a switch: Add Download asked to put the video in the library without downloading it. <paramref name="VideoId"/>
/// is 0 when it is not there yet; it is added once the site gave its details.
/// </param>
public sealed record SimulatedDownload(int VideoId, string? Parent, bool AddsToLibrary = false)
{
    /// <summary>What the queue tells the user.</summary>
    public string Reason => AddsToLibrary ? Loc.T("Queue.CheckedOnlyAdded") : Parent == null ? Loc.T("Queue.CheckedOnlyVideo") : Loc.F("Queue.CheckedOnlyParent", Parent);
}

/// <summary>
/// "Always simulate", Tartube's <c>dl_sim_flag</c>: every download of the video, also one asked for by hand, only
/// fetches its details. It counts for the video itself and for everything in a channel, playlist or library folder,
/// and is looked up when the download starts, never written to the videos.
/// </summary>
internal static class AlwaysSimulate
{
    /// <summary>
    /// Whether the switch counts for this download. As in Tartube it does not for a download outside the library
    /// (Classic mode), a temporary download (its copy is not in the channel), a clip, or a stream that is recorded while
    /// it is live.
    /// </summary>
    internal static bool AppliesTo(DownloadItem item) =>
        !item.SkipLibrary && !item.IsTemporary && !item.IsLiveRecording && string.IsNullOrWhiteSpace(item.DownloadSections);

    /// <summary>The name of the first folder with the switch on, from one of <paramref name="starts"/> up to the top.</summary>
    internal static string? FolderAbove(
        IReadOnlyDictionary<int, (int? Parent, string Name, bool On)> folders, IEnumerable<int?> starts)
    {
        var seen = new HashSet<int>();
        foreach (var start in starts)
        {
            for (var current = start; current is int id && seen.Add(id) && folders.TryGetValue(id, out var folder); current = folder.Parent)
            {
                if (folder.On)
                    return folder.Name;
            }
        }

        return null;
    }
}
