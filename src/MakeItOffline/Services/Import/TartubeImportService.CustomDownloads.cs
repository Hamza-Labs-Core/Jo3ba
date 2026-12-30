using System;
using System.Collections.Generic;
using System.Linq;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Import;
using Microsoft.Extensions.Logging;

namespace MakeItOffline.Avalonia.Services.Import;

/// <summary>
/// Tartube's custom downloads (downloads.CustomDLManager) become custom downloads of Jo3ba. These are kept in Settings,
/// so the import only makes them; <see cref="TartubeImportCoordinator"/> saves them.
/// </summary>
public partial class TartubeImportService
{
    /// <summary>
    /// Makes those that are not in Settings yet, and puts what a schedule runs in the mapping. One that does nothing a
    /// usual download does not do is not made.
    /// </summary>
    private void ImportCustomDownloads(IReadOnlyList<TartubeCustomDownload> sources, IReadOnlyList<CustomDownload> known, ImportStatistics stats, TartubeIdMapping idMapping)
    {
        stats.TotalCustomDownloads = CustomDownloadsToImport(sources).Count();
        foreach (var source in sources)
        {
            var (set, leftOut) = ToCustomDownload(source);
            if (IsUsual(set))
            {
                idMapping.AddCustomDownload(source, null);
                if (leftOut.Count > 0)
                    WarnLeftOut();
                continue;
            }

            // One with this name was imported before, or is the user's own: it stays as it is
            if (known.Concat(stats.NewCustomDownloads).FirstOrDefault(c => string.Equals(c.Name, set.Name, StringComparison.OrdinalIgnoreCase)) is { } same)
            {
                idMapping.AddCustomDownload(source, same.Id);
                continue;
            }

            stats.NewCustomDownloads.Add(set);
            idMapping.AddCustomDownload(source, set.Id);
            if (leftOut.Count > 0)
                WarnLeftOut();
            _logger?.LogInformation("Tartube custom download {Name}: {Id}, left out {LeftOut}", set.Name, set.Id, leftOut);

            void WarnLeftOut() =>
                stats.Warnings.Add($"Custom download {set.Name}: left out {string.Join(", ", leftOut)}");
        }
    }

    private static IEnumerable<TartubeCustomDownload> CustomDownloadsToImport(IEnumerable<TartubeCustomDownload>? sources) =>
        (sources ?? []).Where(s => !IsUsual(ToCustomDownload(s).Set));

    private static bool IsUsual(CustomDownload set) =>
        set is { CheckFirst: true, FromMirror: false, SplitIntoClips: false, HasFilters: false } && set.MinWaitSeconds is not > 0;

    /// <summary>The custom download in Jo3ba's terms, and what it does without, in Tartube's words.</summary>
    internal static (CustomDownload Set, IReadOnlyList<string> LeftOut) ToCustomDownload(TartubeCustomDownload source)
    {
        var leftOut = new List<string>();
        var name = source.IsGeneral == true || string.IsNullOrWhiteSpace(source.Name) ? GeneralOptionsName : source.Name.Trim();
        var set = new CustomDownload { Name = Cut(name, 200) };

        // Hooktube and Tartube's Invidious server are gone, and a website of the user's own belongs in Settings → Network
        if (source.DivertMode is { } mode && mode != "default")
            leftOut.Add("divert");

        if (source.ByVideo != true)
        {
            // Tartube downloads the channels as usual and ignores the rest, except a wait after each whole channel
            if (source.Delay == true)
                leftOut.Add("delay");
            return (set, leftOut);
        }

        set.CheckFirst = source.CheckFirst == true;
        if (source.CheckFirst == true && source.OnlyWithSubtitles == true)
        {
            set.OnlyWithSubtitles = true;
            var languages = (source.SubtitleLanguages ?? []).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
            set.SubtitleLanguages = languages.Count == 0 ? null : string.Join(", ", CustomDownloads.Languages(string.Join(',', languages)));
        }

        set.SplitIntoClips = source.Split == true;
        if (source is { Slice: true, Split: not true })
            leftOut.Add("slices");

        set.Livestreams = source switch
        {
            { OnlyBroadcasting: true, OnlyFinished: true } => CustomDownloadLivestreams.Only,
            { OnlyBroadcasting: true } => CustomDownloadLivestreams.OnlyBroadcasting,
            { OnlyFinished: true } => CustomDownloadLivestreams.OnlyFinished,
            { SkipBroadcasting: true, SkipFinished: true } => CustomDownloadLivestreams.Skip,
            { SkipBroadcasting: true } => CustomDownloadLivestreams.SkipBroadcasting,
            { SkipFinished: true } => CustomDownloadLivestreams.SkipFinished,
            _ => CustomDownloadLivestreams.All
        };

        if (source.Delay == true && source.DelayMax > 0)
        {
            // Minutes in Tartube: a random time between the two, or always the greatest when there is no least
            var longest = Seconds(source.DelayMax.Value);
            set.MinWaitSeconds = source.DelayMin > 0 ? Math.Min(Seconds(source.DelayMin.Value), longest) : longest;
            set.MaxWaitSeconds = longest;
        }

        return (set, leftOut);

        static int Seconds(double minutes) => (int)Math.Clamp(Math.Round(minutes * 60), 1, CustomDownload.LongestWaitSeconds);
    }
}
