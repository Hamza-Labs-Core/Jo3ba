using System;
using System.Collections.Generic;
using System.Linq;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// One part of an export, on its own (Tartube's export of a folder, channel or playlist). A library folder brings its
/// subfolders, the channels and playlists in them, and the videos the folder shows (filed in it, or of those channels
/// and playlists). A channel brings its videos and its playlists (with their videos); a playlist brings its videos.
/// The channels those videos and playlists belong to come too, without a library folder, so the videos keep their
/// channel. Tags, collections and download profiles come as far as these use them; rules, schedules and settings do
/// not. It is a file of the usual format, so Import Data reads it.
/// </summary>
public static class LibraryFolderExport
{
    /// <summary>
    /// The part of <paramref name="full"/> that belongs to the library folder at <paramref name="folderPath"/>
    /// ("Talks/2024"). <paramref name="full"/> is a whole-library export made for this: its items are reused.
    /// </summary>
    public static LibraryExport ForFolder(LibraryExport full, string folderPath)
    {
        var root = folderPath.Trim('/');
        bool InFolder(string? path)
        {
            var p = path?.Trim('/');
            return !string.IsNullOrEmpty(p) && (string.Equals(p, root, StringComparison.OrdinalIgnoreCase)
                                                || p.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase));
        }

        var folders = full.Folders.Where(f => InFolder(f.Path)).ToList();
        var channels = full.Channels.Where(c => InFolder(c.LibraryFolderPath)).ToList();
        var playlists = full.Playlists.Where(p => InFolder(p.LibraryFolderPath)).ToList();
        return Build(full, folders, channels, playlists, v => InFolder(v.FolderPath), InFolder, $"Library folder: {root}");
    }

    /// <summary>
    /// The channel at <paramref name="channelUrl"/> on its own: its videos and its playlists (with their videos). No
    /// library folders: the channel, its playlists and its videos come without one. Null when the channel is not in
    /// <paramref name="full"/>, a whole-library export made for this whose items are reused.
    /// </summary>
    public static LibraryExport? ForChannel(LibraryExport full, string channelUrl)
    {
        var channel = full.Channels.FirstOrDefault(c => string.Equals(c.Url, channelUrl, StringComparison.Ordinal));
        if (channel == null)
            return null;

        var playlists = full.Playlists.Where(p => string.Equals(p.ChannelUrl, channelUrl, StringComparison.Ordinal)).ToList();
        return Build(full, [], [channel], playlists, _ => false, _ => false, $"Channel: {channel.Name}");
    }

    /// <summary>
    /// The playlist at <paramref name="playlistUrl"/> on its own: its videos, and the channels of the playlist and of
    /// its videos. No library folders. Null when the playlist is not in <paramref name="full"/>, a whole-library export
    /// made for this whose items are reused.
    /// </summary>
    public static LibraryExport? ForPlaylist(LibraryExport full, string playlistUrl)
    {
        var playlist = full.Playlists.FirstOrDefault(p => string.Equals(p.Url, playlistUrl, StringComparison.Ordinal));
        if (playlist == null)
            return null;

        return Build(full, [], [], [playlist], _ => false, _ => false, $"Playlist: {playlist.Name}");
    }

    /// <summary>
    /// Several library folders, channels and playlists together, as Tartube exports the items chosen in its Video Index:
    /// what each brings on its own (see <see cref="ForFolder"/>, <see cref="ForChannel"/>, <see cref="ForPlaylist"/>),
    /// once each. Folders, channels or playlists that are not in <paramref name="full"/> are left out; null when none
    /// is there.
    /// </summary>
    public static LibraryExport? ForSelection(LibraryExport full, IEnumerable<string> folderPaths, IEnumerable<string> channelUrls,
        IEnumerable<string> playlistUrls)
    {
        var roots = folderPaths.Select(p => p.Trim('/')).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        bool InFolder(string? path)
        {
            var p = path?.Trim('/');
            return !string.IsNullOrEmpty(p) && roots.Any(root => string.Equals(p, root, StringComparison.OrdinalIgnoreCase)
                                                                 || p.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase));
        }

        var chosenChannels = new HashSet<string>(channelUrls, StringComparer.Ordinal);
        var chosenPlaylists = new HashSet<string>(playlistUrls, StringComparer.Ordinal);
        var folders = full.Folders.Where(f => InFolder(f.Path)).ToList();
        var channels = full.Channels.Where(c => chosenChannels.Contains(c.Url) || InFolder(c.LibraryFolderPath)).ToList();
        var channelSet = new HashSet<string>(channels.Select(c => c.Url), StringComparer.Ordinal);
        var playlists = full.Playlists.Where(p => chosenPlaylists.Contains(p.Url) || InFolder(p.LibraryFolderPath)
                                                  || (p.ChannelUrl != null && chosenChannels.Contains(p.ChannelUrl) && channelSet.Contains(p.ChannelUrl)))
            .ToList();
        if (folders.Count == 0 && channels.Count == 0 && playlists.Count == 0)
            return null;

        var parts = new List<string>();
        if (roots.Count > 0)
            parts.Add($"{roots.Count} library folder(s)");
        if (chosenChannels.Count > 0)
            parts.Add($"{full.Channels.Count(c => chosenChannels.Contains(c.Url))} channel(s)");
        if (chosenPlaylists.Count > 0)
            parts.Add($"{full.Playlists.Count(p => chosenPlaylists.Contains(p.Url))} playlist(s)");
        return Build(full, folders, channels, playlists, v => InFolder(v.FolderPath), InFolder, "Chosen: " + string.Join(", ", parts));
    }

    /// <summary>The videos at <paramref name="videoUrls"/> with their channels, without library folders: what a system view shows.</summary>
    public static LibraryExport ForVideos(LibraryExport full, IEnumerable<string> videoUrls, string name)
    {
        var chosen = new HashSet<string>(videoUrls, StringComparer.Ordinal);
        return Build(full, [], [], [], v => chosen.Contains(v.Url), _ => false, $"View: {name}");
    }

    /// <summary>
    /// The export of <paramref name="folders"/>, <paramref name="channels"/> and <paramref name="playlists"/>: their
    /// videos and the videos <paramref name="filedHere"/> takes, and what these use. Library folder paths that
    /// <paramref name="keepFolderPath"/> refuses are cleared, as those folders are not part of the export.
    /// </summary>
    private static LibraryExport Build(LibraryExport full, List<ExportFolder> folders, List<ExportChannel> channels,
        List<ExportPlaylist> playlists, Func<ExportVideo, bool> filedHere, Func<string?, bool> keepFolderPath, string description)
    {
        var channelUrls = new HashSet<string>(channels.Select(c => c.Url), StringComparer.Ordinal);
        var playlistVideoUrls = new HashSet<string>(playlists.SelectMany(p => p.VideoUrls), StringComparer.Ordinal);
        var videos = full.Videos
            .Where(v => filedHere(v)
                        || (v.ChannelUrl != null && channelUrls.Contains(v.ChannelUrl))
                        || playlistVideoUrls.Contains(v.Reference))
            .ToList();
        foreach (var video in videos.Where(v => !keepFolderPath(v.FolderPath)))
            video.FolderPath = null; // filed in another folder: that folder is not part of this export
        foreach (var channel in channels.Where(c => !keepFolderPath(c.LibraryFolderPath)))
            channel.LibraryFolderPath = null;
        foreach (var playlist in playlists.Where(p => !keepFolderPath(p.LibraryFolderPath)))
            playlist.LibraryFolderPath = null;

        // The channels of these videos and playlists, so they keep their channel; outside the export they have no folder
        var neededChannels = videos.Select(v => v.ChannelUrl).Concat(playlists.Select(p => p.ChannelUrl))
            .Where(url => url != null && !channelUrls.Contains(url))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var channel in full.Channels.Where(c => neededChannels.Contains(c.Url)))
        {
            channel.LibraryFolderPath = null;
            channels.Add(channel);
        }

        var videoUrls = new HashSet<string>(videos.Select(v => v.Reference), StringComparer.Ordinal);
        var tagNames = new HashSet<string>(videos.SelectMany(v => v.TagNames), StringComparer.OrdinalIgnoreCase);
        var collections = full.Collections
            .Where(c => c.VideoUrls.Any(videoUrls.Contains))
            .ToList();
        foreach (var collection in collections)
            collection.VideoUrls = collection.VideoUrls.Where(videoUrls.Contains).ToList();
        var profileNames = videos.Select(v => v.DownloadProfileName)
            .Concat(channels.Select(c => c.DownloadProfileName))
            .Concat(playlists.Select(p => p.DownloadProfileName))
            .Where(n => !string.IsNullOrEmpty(n))
            .ToHashSet(StringComparer.Ordinal);

        var export = new LibraryExport
        {
            Metadata = new ExportMetadata
            {
                Version = full.Metadata.Version,
                ExportedAt = full.Metadata.ExportedAt,
                ApplicationVersion = full.Metadata.ApplicationVersion,
                Description = description
            },
            Settings = null,
            Videos = videos,
            Channels = channels,
            Playlists = playlists,
            Tags = full.Tags.Where(t => tagNames.Contains(t.Name)).ToList(),
            Collections = collections,
            DownloadProfiles = full.DownloadProfiles.Where(p => profileNames.Contains(p.Name)).ToList(),
            Folders = folders,
            DownloadRules = [],
            ScheduledDownloads = []
        };
        export.Metadata.VideoCount = export.Videos.Count;
        export.Metadata.ChannelCount = export.Channels.Count;
        export.Metadata.PlaylistCount = export.Playlists.Count;
        export.Metadata.TagCount = export.Tags.Count;
        export.Metadata.CollectionCount = export.Collections.Count;
        export.Metadata.FolderCount = export.Folders.Count;
        return export;
    }
}
