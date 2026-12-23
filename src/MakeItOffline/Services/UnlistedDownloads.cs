using System.Collections.Generic;
using System.Linq;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// "Don't add videos to the library", Tartube's <c>dl_no_db_flag</c>, of a channel, playlist or library folder: what it
/// downloads is saved in its folder and gets no library row. A check alone has nothing to do then and is left out, as
/// in Tartube. A download lists the source and queues what is neither in the library nor downloaded before
/// (<see cref="UnlistedDownload"/>). A video that was in the library before the switch was turned on keeps its row and
/// downloads as usual.
/// </summary>
internal static class UnlistedDownloads
{
    /// <summary>Whether a check with this trigger downloads what it finds.</summary>
    internal static bool Downloads(CheckTrigger trigger) =>
        trigger is CheckTrigger.UserDownload or CheckTrigger.Schedule or CheckTrigger.Startup;

    /// <summary>The found videos as downloads on this route, each address once; those without a library row say so.</summary>
    internal static List<PendingDownload> Pending(IEnumerable<Video> videos, string? route) => videos
        .Where(v => !string.IsNullOrEmpty(v.Url))
        .DistinctBy(v => v.Url)
        .Select(v => new PendingDownload(v.Url, route, null) { Unlisted = v.Unlisted, LiveStatus = v.LiveStatus })
        .ToList();
}
