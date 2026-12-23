using System;
using System.Collections.Generic;
using System.Linq;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// What else stops a check besides the number of known videos. The profile's --break-on-existing and --break-on-reject
/// act here: yt-dlp would never see the end of the list, since every video is downloaded in a run of its own.
/// </summary>
/// <param name="OnDownloaded">Stop at the first video that is already downloaded.</param>
/// <param name="OnLeftOut">Stop at the first video a rule leaves out.</param>
/// <param name="CountLeftOut">Videos a rule leaves out count as known, also when the check just found them.</param>
/// <param name="LeftOut">Whether a rule leaves a video out, given the day the list has for it; null when no rule can.</param>
internal sealed record CheckStops(bool OnDownloaded = false, bool OnLeftOut = false, bool CountLeftOut = false, Func<Video, DateTime?, bool>? LeftOut = null)
{
    public static CheckStops None { get; } = new();

    /// <summary>Whether <paramref name="rules"/> leave a found video out: the first rule that matches skips it.</summary>
    public static Func<Video, DateTime?, bool>? LeftOutBy(IEnumerable<DownloadRule> rules, RuleContext context)
    {
        var all = rules.ToList();
        return all.Exists(r => r.GetActions().Effect == RuleEffect.Skip)
            ? (video, listedDate) => all.Find(r => RuleEvaluator.Evaluate(r, video, context with { ListedDate = listedDate }).Matches)?.GetActions().Effect == RuleEffect.Skip
            : null;
    }
}
