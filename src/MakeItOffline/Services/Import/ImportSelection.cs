using System;
using System.Collections.Generic;
using System.Linq;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services.Import;

public enum ImportItemKind
{
    Folder,
    Channel,
    Playlist,

    /// <summary>The videos that are in no folder, channel or playlist of the file.</summary>
    OtherVideos
}

/// <summary>
/// A library folder, channel or playlist of an import file, to choose from as in Tartube's import window.
/// <see cref="VideoCount"/> counts the videos directly in it.
/// </summary>
public sealed record ImportItem(ImportItemKind Kind, string Key, string Name, int VideoCount, IReadOnlyList<ImportItem> Children);

/// <summary>What to import of a file: the keys of the chosen <see cref="ImportItem"/>s, and whether their videos come too.</summary>
public sealed record ImportSelection(IReadOnlySet<string> Keys, bool Videos)
{
    private const string OtherVideosKey = "videos";

    private static string FolderKey(string path) => "folder:" + path.Trim('/').ToUpperInvariant();

    private static string ChannelKey(string url) => "channel:" + url;

    private static string PlaylistKey(string url) => "playlist:" + url;

    private static IEnumerable<string> ParentPaths(string path)
    {
        for (var end = path.Length; end > 0; end = path.LastIndexOf('/', end - 1))
            yield return path[..end];
    }

    /// <summary>What a file holds, as a tree: folders with their folders, channels and playlists; a channel's playlists below it.</summary>
    public static IReadOnlyList<ImportItem> ItemsOf(LibraryExport export)
    {
        var folders = export.Folders.Select(f => f.Path)
            .Concat(export.Channels.Select(c => c.LibraryFolderPath)).Concat(export.Playlists.Select(p => p.LibraryFolderPath))
            .Concat(export.Videos.Select(v => v.FolderPath))
            .Select(p => p?.Trim('/')).Where(p => !string.IsNullOrWhiteSpace(p))
            .SelectMany(p => ParentPaths(p!)).Distinct(StringComparer.OrdinalIgnoreCase)
            .ToLookup(p => p.LastIndexOf('/') is var cut and >= 0 ? FolderKey(p[..cut]) : "");
        var channelUrls = export.Channels.Select(c => c.Url).ToHashSet(StringComparer.Ordinal);
        var channels = export.Channels.DistinctBy(c => c.Url).ToLookup(c => Parent(c.LibraryFolderPath));
        var playlists = export.Playlists.DistinctBy(p => p.Url).ToLookup(p =>
            string.IsNullOrWhiteSpace(p.LibraryFolderPath) && p.ChannelUrl != null && channelUrls.Contains(p.ChannelUrl)
                ? ChannelKey(p.ChannelUrl) : Parent(p.LibraryFolderPath));

        var places = new Places(export);
        var counts = export.Videos.SelectMany(places.Of).GroupBy(k => k).ToDictionary(g => g.Key, g => g.Count());
        var items = Below("");
        if (counts.ContainsKey(OtherVideosKey))
            items.Add(Item(ImportItemKind.OtherVideos, OtherVideosKey, "", []));
        return items;

        static string Parent(string? path) => string.IsNullOrWhiteSpace(path) ? "" : FolderKey(path);

        ImportItem Item(ImportItemKind kind, string key, string name, IReadOnlyList<ImportItem> children) =>
            new(kind, key, name, counts.GetValueOrDefault(key), children);

        List<ImportItem> Below(string parent) =>
        [
            .. ByName(folders[parent].Select(p => Item(ImportItemKind.Folder, FolderKey(p), p[(p.LastIndexOf('/') + 1)..], Below(FolderKey(p))))),
            .. ByName(channels[parent].Select(c => Item(ImportItemKind.Channel, ChannelKey(c.Url), c.Name, Below(ChannelKey(c.Url))))),
            .. ByName(playlists[parent].Select(p => Item(ImportItemKind.Playlist, PlaylistKey(p.Url), p.Name, [])))
        ];

        static IEnumerable<ImportItem> ByName(IEnumerable<ImportItem> items) => items.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase);
    }

    /// <summary>Where the videos of a file are: their folder, channel and playlists, or none of them.</summary>
    private sealed class Places
    {
        private readonly HashSet<string> _channels;
        private readonly ILookup<string, string> _playlists;

        public Places(LibraryExport export)
        {
            _channels = export.Channels.Select(c => c.Url).ToHashSet(StringComparer.Ordinal);
            _playlists = export.Playlists.SelectMany(p => p.VideoUrls.Distinct().Select(v => (Video: v, Key: PlaylistKey(p.Url)))).Distinct()
                .ToLookup(p => p.Video, p => p.Key);
        }

        public IEnumerable<string> Of(ExportVideo video)
        {
            var places = _playlists[video.Reference].ToList();
            if (!string.IsNullOrWhiteSpace(video.FolderPath))
                places.Add(FolderKey(video.FolderPath));
            if (video.ChannelUrl != null && _channels.Contains(video.ChannelUrl))
                places.Add(ChannelKey(video.ChannelUrl));
            return places.Count > 0 ? places : [OtherVideosKey];
        }
    }

    /// <summary>
    /// Takes what was not chosen out of <paramref name="export"/>. A video stays when one of the places it is in was
    /// chosen. Tags, download profiles and rules belong to no place and stay.
    /// </summary>
    public void ApplyTo(LibraryExport export)
    {
        export.IsPart = true;
        var places = new Places(export);
        bool HasFolder(string? path) => string.IsNullOrWhiteSpace(path) || Keys.Contains(FolderKey(path));

        export.Videos = Videos ? export.Videos.Where(v => places.Of(v).Any(Keys.Contains)).ToList() : [];
        export.Folders = export.Folders.Where(f => HasFolder(f.Path)).ToList();
        export.Channels = export.Channels.Where(c => Keys.Contains(ChannelKey(c.Url))).ToList();
        export.Playlists = export.Playlists.Where(p => Keys.Contains(PlaylistKey(p.Url))).ToList();
        foreach (var video in export.Videos.Where(v => !HasFolder(v.FolderPath)))
            video.FolderPath = null;
        foreach (var channel in export.Channels.Where(c => !HasFolder(c.LibraryFolderPath)))
            channel.LibraryFolderPath = null;
        foreach (var playlist in export.Playlists.Where(p => !HasFolder(p.LibraryFolderPath)))
            playlist.LibraryFolderPath = null;

        var videos = export.Videos.Select(v => v.Reference).ToHashSet(StringComparer.Ordinal);
        foreach (var playlist in export.Playlists)
            playlist.VideoUrls = playlist.VideoUrls.Where(videos.Contains).ToList();
        export.Collections = export.Collections.Where(c => c.VideoUrls.Count == 0 || c.VideoUrls.Any(videos.Contains)).ToList();
        foreach (var collection in export.Collections)
            collection.VideoUrls = collection.VideoUrls.Where(videos.Contains).ToList();

        // A schedule keeps the targets that were chosen; one that had only others is left out
        export.ScheduledDownloads = export.ScheduledDownloads.Where(schedule =>
        {
            var had = schedule.TargetChannelUrls.Count + schedule.TargetPlaylistUrls.Count + schedule.TargetFolderPaths.Count;
            schedule.TargetChannelUrls = schedule.TargetChannelUrls.Where(u => Keys.Contains(ChannelKey(u))).ToList();
            schedule.TargetPlaylistUrls = schedule.TargetPlaylistUrls.Where(u => Keys.Contains(PlaylistKey(u))).ToList();
            schedule.TargetFolderPaths = schedule.TargetFolderPaths.Where(HasFolder).ToList();
            var has = schedule.TargetChannelUrls.Count + schedule.TargetPlaylistUrls.Count + schedule.TargetFolderPaths.Count;
            return (had == 0 || has > 0) && (string.IsNullOrWhiteSpace(schedule.ChannelUrl) || Keys.Contains(ChannelKey(schedule.ChannelUrl)));
        }).ToList();
        export.CountItems();
    }
}
