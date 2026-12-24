using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Formats a <see cref="LibraryExport"/> into RFC-4180 CSV (spreadsheet; the separator is a setting) or plain-text URL lists
/// (directly re-importable via Batch Import or drag-and-drop).
/// </summary>
public static class LibraryTextExportFormatter
{
    /// <summary>What a row of the spreadsheet is, in its Type column.</summary>
    internal const string FolderType = "folder", ChannelType = "channel", PlaylistType = "playlist", VideoType = "video";

    /// <summary>The Status of a channel or playlist that is subscribed to.</summary>
    internal const string Subscribed = "Subscribed";

    /// <summary>Between the tags, the playlists and the positions of one video.</summary>
    internal const string ListSeparator = "; ";

    /// <summary>
    /// The library folders, channels, playlists and videos, one row each and what holds others first (as in Tartube's
    /// CSV). A video names its channel and its playlists, with its place in each.
    /// </summary>
    public static string FormatCsv(LibraryExport export, CsvSeparator separator = CsvSeparator.Comma)
    {
        var between = CsvText.Character(separator);
        string EscapeCsv(string? value) => CsvText.Escape(value, between);

        var sb = new StringBuilder();
        sb.AppendLine(string.Join(between, "Title", "Uploader", "Url", "Status", "UploadDate", "Duration", "FileSizeBytes", "Format", "Quality",
            "IsFavorite", "IsArchived", "IsWatchLater", "IsBookmarked", "FolderPath", "Tags", "FilePath",
            "Type", "ChannelUrl", "PlaylistUrls", "PlaylistPositions"));

        void AppendSource(string type, string name, string? url, bool subscribed, string? folderPath, string? channelUrl) =>
            sb.AppendLine(string.Join(between, EscapeCsv(name), "", EscapeCsv(url), subscribed ? Subscribed : "", "", "", "", "", "",
                "", "", "", "", EscapeCsv(folderPath), "", "", type, EscapeCsv(channelUrl), "", ""));

        foreach (var folder in export.Folders)
            AppendSource(FolderType, folder.Name, null, false, folder.Path, null);
        foreach (var channel in export.Channels)
            AppendSource(ChannelType, channel.Name, channel.Url, channel.IsSubscribed, channel.LibraryFolderPath, null);
        foreach (var playlist in export.Playlists)
            AppendSource(PlaylistType, playlist.Name, playlist.Url, playlist.IsSubscribed, playlist.LibraryFolderPath, playlist.ChannelUrl);

        var places = export.Playlists
            .SelectMany(p => p.VideoUrls.Select((reference, index) => (Reference: reference, p.Url, Position: index + 1)))
            .ToLookup(p => p.Reference, StringComparer.Ordinal);

        foreach (var v in export.Videos)
        {
            var playlists = places[v.Reference].ToList();
            var row = new[]
            {
                EscapeCsv(v.Title),
                EscapeCsv(v.Uploader),
                EscapeCsv(v.Url),
                EscapeCsv(v.Status.ToString()),
                EscapeCsv((v.UploadDateFromFile ? null : v.UploadDate)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                EscapeCsv(v.Duration?.ToString("c", CultureInfo.InvariantCulture)),
                EscapeCsv(v.FileSizeBytes?.ToString(CultureInfo.InvariantCulture)),
                EscapeCsv(v.Format),
                EscapeCsv(v.Quality),
                v.IsFavorite ? "true" : "false",
                v.IsArchived ? "true" : "false",
                v.IsWatchLater ? "true" : "false",
                v.IsBookmarked ? "true" : "false",
                EscapeCsv(v.FolderPath),
                EscapeCsv(v.TagNames.Count > 0 ? string.Join(ListSeparator, v.TagNames) : null),
                EscapeCsv(v.FilePath),
                VideoType,
                EscapeCsv(v.ChannelUrl),
                EscapeCsv(string.Join(ListSeparator, playlists.Select(p => p.Url))),
                EscapeCsv(string.Join(ListSeparator, playlists.Select(p => p.Position)))
            };
            sb.AppendLine(string.Join(between, row));
        }

        return sb.ToString();
    }

    public static (string Content, int UrlCount) FormatPlainTextUrls(LibraryExport export)
    {
        var sb = new StringBuilder();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AppendSection(string header, IEnumerable<string?> urls)
        {
            var list = urls
                .Where(u => !string.IsNullOrWhiteSpace(u))
                .Select(u => u!.Trim())
                .Where(seen.Add)
                .ToList();
            if (list.Count == 0)
                return;

            if (sb.Length > 0)
                sb.AppendLine();
            sb.AppendLine($"# {header}");
            foreach (var url in list)
                sb.AppendLine(url);
        }

        AppendSection("Channels", export.Channels.Select(c => c.Url));
        AppendSection("Playlists", export.Playlists.Select(p => p.Url));
        AppendSection("Videos", export.Videos.Select(v => v.Url));

        return (sb.ToString(), seen.Count);
    }
}
