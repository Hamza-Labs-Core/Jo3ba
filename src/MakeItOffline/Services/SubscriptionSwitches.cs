using System.Collections.Generic;
using System.Linq;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The "Don't check" and "Don't download" switches of a channel or playlist, as Tartube has them.
/// "Don't check" keeps it out of every check that runs for many subscriptions or by itself (Check All, ticked rows,
/// background checks, schedules); only its own Check runs it. "Don't download" lets checks add its new videos to the
/// library, but nothing queues them by itself (auto-download, rules, schedules, livestream recording, "Download all
/// pending"). Both keep it subscribed. "Always simulate" turns its downloads into checks (<see cref="AlwaysSimulate"/>).
/// "Don't add videos to the library" saves its downloads to disk only (<see cref="UnlistedDownloads"/>).
/// </summary>
public static class SubscriptionSwitches
{
    public static string DontCheckLabel => Loc.T("Subscriptions.DontCheck");
    public static string DontDownloadLabel => Loc.T("Subscriptions.DontDownload");

    public static string DontCheckTip => Loc.T("Subscriptions.DontCheckTip");

    public static string DontDownloadTip => Loc.T("Subscriptions.DontDownloadTip");

    /// <summary>The menu item that turns "Don't check" on, or off again.</summary>
    public static string DontCheckMenuHeader(bool on) => on ? Loc.T("Subscriptions.AllowChecks") : DontCheckLabel;

    /// <summary>The menu item that turns "Don't download" on, or off again.</summary>
    public static string DontDownloadMenuHeader(bool on) => on ? Loc.T("Subscriptions.AllowDownloads") : DontDownloadLabel;

    /// <summary>The menu item that turns "Always simulate" on, or off again.</summary>
    public static string AlwaysSimulateMenuHeader(bool on) =>
        Loc.T(on ? "Subscriptions.StopSimulating" : "Subscriptions.AlwaysSimulate");

    /// <summary>The menu item that turns "Don't add videos to the library" on, or off again.</summary>
    public static string DontAddVideosMenuHeader(bool on) =>
        Loc.T(on ? "Subscriptions.AddVideosAgain" : "Subscriptions.DontAddVideos");

    /// <summary>The channels a check of many runs on: those with "Don't check" are left out and logged.</summary>
    public static List<Channel> Checkable(IEnumerable<Channel> channels, string check, ILoggerService logger, IReadOnlySet<int>? blocked = null)
    {
        bool Skip(Channel row) => row.DontCheck || (row.LibraryFolderId is int id && blocked?.Contains(id) == true);
        var list = channels.ToList();
        foreach (var skipped in list.Where(Skip))
        {
            logger.LogInformation("{Check} skips channel {Name} (Id={Id}): Don't check is on", check, skipped.Name, skipped.Id);
        }

        return list.Where(c => !Skip(c)).ToList();
    }

    /// <summary>The playlists a check of many runs on: those with "Don't check" are left out and logged.</summary>
    public static List<Playlist> Checkable(IEnumerable<Playlist> playlists, string check, ILoggerService logger, IReadOnlySet<int>? blocked = null)
    {
        bool Skip(Playlist row) => row.DontCheck || (row.LibraryFolderId is int id && blocked?.Contains(id) == true);
        var list = playlists.ToList();
        foreach (var skipped in list.Where(Skip))
        {
            logger.LogInformation("{Check} skips playlist {Name} (Id={Id}): Don't check is on", check, skipped.Name, skipped.Id);
        }

        return list.Where(p => !Skip(p)).ToList();
    }
}
