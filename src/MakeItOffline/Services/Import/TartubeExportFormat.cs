using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Models;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Avalonia.Services.Import;

/// <summary>
/// Reads the files Tartube's "Export from database" writes (JSON, CSV or plain text) into a
/// <see cref="LibraryExport"/>. They hold names, addresses and the folder tree, and nothing about downloads.
/// </summary>
internal static partial class TartubeExportFormat
{
    /// <summary>A video, channel, playlist or folder of the file with what is in it.</summary>
    private sealed record Item(string Type, string Name, string? Address, List<Item> Children);

    [GeneratedRegex(@"^(video|channel|playlist|folder)([^\p{L}\p{Nd}\s""])", RegexOptions.CultureInvariant)]
    private static partial Regex CsvStart();

    /// <summary>A JSON export of Tartube, or null when it is something else.</summary>
    public static LibraryExport? TryReadJson(JsonElement root)
    {
        if (!root.TryGetProperty("file_type", out var type) || type.ValueKind != JsonValueKind.String || type.GetString() != "db_export"
            || !root.TryGetProperty("db_dict", out var data) || data.ValueKind != JsonValueKind.Object)
            return null;

        var made = DateTime.TryParseExact($"{Text(root, "save_date")} {Text(root, "save_time")}", "dd MMM yyyy HH:mm:ss",
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal, out var date) ? date : default;
        return Build(ReadItems(data), "JSON", made, Text(root, "script_version"));
    }

    private static List<Item> ReadItems(JsonElement data) =>
        data.EnumerateObject().Select(p => p.Value).Where(v => v.ValueKind == JsonValueKind.Object)
            .Select(v => new Item(Text(v, "type") ?? "", Text(v, "name") ?? "", Text(v, "source"),
                v.TryGetProperty("db_dict", out var children) && children.ValueKind == JsonValueKind.Object ? ReadItems(children) : []))
            .ToList();

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>
    /// A CSV or plain text export of Tartube, or null when it is something else. CSV lines are
    /// <c>type|name|url|container|video ID|file</c> with the separator chosen in Tartube; plain text has the same on
    /// lines of their own, starting with <c>@type</c>.
    /// </summary>
    public static LibraryExport? TryReadText(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var first = lines.FirstOrDefault(l => l.Trim().Length > 0) ?? "";
        if (IsTextType(first))
            return Build(Nest(ReadTextGroups(lines)), "text", default, null);
        return CsvStart().Match(first) is { Success: true } start && first.Count(c => c == start.Groups[2].Value[0]) >= 5
            ? Build(Nest(ReadCsvLines(lines, start.Groups[2].Value[0])), "CSV", default, null)
            : null;
    }

    private static bool IsTextType(string line) => line is "@video" or "@channel" or "@playlist" or "@folder";

    private static IEnumerable<(Item Item, string Container)> ReadTextGroups(string[] lines)
    {
        // A group that is cut short or has no name is passed over; the next one starts at the next @type
        for (var i = 0; i + 3 < lines.Length; i++)
        {
            if (!IsTextType(lines[i]) || lines[i + 1].Length == 0)
                continue;
            yield return (new Item(lines[i][1..], lines[i + 1], lines[i + 2], []), lines[i + 3]);
            i += lines[i] == "@video" ? 5 : 3;
        }
    }

    private static IEnumerable<(Item Item, string Container)> ReadCsvLines(string[] lines, char separator)
    {
        foreach (var line in lines)
        {
            // Names are not quoted, so one may hold the separator: the address and the ends tell the fields apart
            var fields = line.Split(separator);
            if (fields.Length < 6 || fields[0] is not ("video" or "channel" or "playlist" or "folder"))
                continue;
            var address = Array.FindIndex(fields, 2, IsAddress);
            if (address < 0 || address > fields.Length - 4)
                address = fields.Length - 4;
            var name = string.Join(separator, fields[1..address]);
            if (name.Length > 0)
                yield return (new Item(fields[0], name, fields[address], []), string.Join(separator, fields[(address + 1)..^2]));
        }
    }

    /// <summary>Puts each item in the container it names, which is listed before it.</summary>
    private static List<Item> Nest(IEnumerable<(Item Item, string Container)> items)
    {
        var top = new List<Item>();
        var containers = new Dictionary<string, Item>(StringComparer.Ordinal);
        foreach (var (item, container) in items)
        {
            (containers.TryGetValue(container, out var parent) ? parent.Children : top).Add(item);
            if (item.Type != "video")
                containers[item.Name] = item;
        }

        return top;
    }

    private static bool IsAddress(string? text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static LibraryExport? Build(List<Item> items, string kind, DateTime made, string? version)
    {
        var export = new LibraryExport
        {
            Metadata = new ExportMetadata { Version = kind, ExportedAt = made, ApplicationVersion = version, Source = "Tartube" },
            NamesOnly = true
        };
        var videos = new Dictionary<string, ExportVideo>(StringComparer.Ordinal);
        Add(items, null, null, null);
        export.Videos = [.. videos.Values];
        export.CountItems();
        return export.Videos.Count + export.Channels.Count + export.Playlists.Count + export.Folders.Count + export.VideosWithoutAddress == 0 ? null : export;

        void Add(List<Item> children, string? folder, ExportChannel? channel, ExportPlaylist? playlist)
        {
            foreach (var item in children.Where(i => i.Name.Length > 0))
            {
                var address = IsAddress(item.Address) ? item.Address!.Trim() : null;
                switch (item.Type)
                {
                    case "video" when address == null:
                        export.VideosWithoutAddress++;
                        break;
                    case "video":
                        if (!videos.TryGetValue(address, out var video))
                            videos[address] = video = new ExportVideo { Url = address, Title = item.Name, Status = DownloadStatus.Queued, CreatedAt = DateTime.UtcNow };
                        // One video in several places: its channel, its folder and every playlist
                        video.ChannelUrl ??= channel?.Url;
                        if (channel == null && playlist == null)
                            video.FolderPath ??= folder;
                        if (playlist != null && !playlist.VideoUrls.Contains(address))
                            playlist.VideoUrls.Add(address);
                        break;
                    case "channel" when address != null:
                        var known = export.Channels.FirstOrDefault(c => c.Url == address);
                        if (known == null)
                            export.Channels.Add(known = new ExportChannel { Url = address, Name = item.Name, IsSubscribed = true, CreatedAt = DateTime.UtcNow, LibraryFolderPath = folder });
                        Add(item.Children, folder, known, null);
                        break;
                    case "playlist" when address != null:
                        var list = export.Playlists.FirstOrDefault(p => p.Url == address);
                        if (list == null)
                            export.Playlists.Add(list = new ExportPlaylist { Url = address, Name = item.Name, IsSubscribed = true, CreatedAt = DateTime.UtcNow, LibraryFolderPath = folder });
                        Add(item.Children, folder, null, list);
                        break;
                    case "channel" or "playlist" or "folder": // a channel whose address is not known keeps its videos together
                        if (item.Children.Count == 0 && (item.Name is "Unsorted Videos" or "Video Clips"))
                            break; // Tartube's own, in every export
                        var name = item.Name.Replace('/', '-');
                        var path = folder == null ? name : $"{folder}/{name}";
                        if (!export.Folders.Any(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase)))
                            export.Folders.Add(new ExportFolder { Path = path, Name = name, CreatedAt = DateTime.UtcNow });
                        Add(item.Children, path, null, null);
                        break;
                }
            }
        }
    }
}
