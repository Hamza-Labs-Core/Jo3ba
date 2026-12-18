using System;
using System.Collections.Generic;
using System.Linq;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// One library folder of an export, on its own (Tartube's export of a folder): the folder and its subfolders, the
/// channels and playlists in them, and the videos the folder shows (filed in it, or of those channels and playlists).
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

        var channelUrls = new HashSet<string>(channels.Select(c => c.Url), StringComparer.Ordinal);
        var playlistVideoUrls = new HashSet<string>(playlists.SelectMany(p => p.VideoUrls), StringComparer.Ordinal);
        var videos = full.Videos
            .Where(v => InFolder(v.FolderPath)
                        || (v.ChannelUrl != null && channelUrls.Contains(v.ChannelUrl))
                        || playlistVideoUrls.Contains(v.Url))
            .ToList();
        foreach (var video in videos.Where(v => !InFolder(v.FolderPath)))
            video.FolderPath = null; // filed in another folder: that folder is not part of this export

        // The channels of these videos and playlists, so they keep their channel; outside the folder they have none
        var neededChannels = videos.Select(v => v.ChannelUrl).Concat(playlists.Select(p => p.ChannelUrl))
            .Where(url => url != null && !channelUrls.Contains(url))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var channel in full.Channels.Where(c => neededChannels.Contains(c.Url)))
        {
            channel.LibraryFolderPath = null;
            channels.Add(channel);
        }

        var videoUrls = new HashSet<string>(videos.Select(v => v.Url), StringComparer.Ordinal);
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
                Description = $"Library folder: {root}"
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
