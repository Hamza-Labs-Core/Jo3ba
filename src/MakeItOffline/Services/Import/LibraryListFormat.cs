using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using MakeItOffline.Avalonia.Models;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Avalonia.Services.Import;

/// <summary>Reads the CSV spreadsheet and the list of addresses <see cref="LibraryTextExportFormatter"/> writes.</summary>
internal static class LibraryListFormat
{
    public static LibraryExport? TryRead(string text)
    {
        var start = text.TrimStart();
        if (TryReadCsv(start) is { } csv)
            return csv;

        return start.StartsWith("# Channels", StringComparison.Ordinal) || start.StartsWith("# Playlists", StringComparison.Ordinal)
               || start.StartsWith("# Videos", StringComparison.Ordinal) ? ReadAddresses(start) : null;
    }

    /// <summary>The CSV spreadsheet of Jo3ba, or null when it is something else.</summary>
    public static LibraryExport? TryReadCsv(string text)
    {
        var start = text.TrimStart();
        // The two separators of its export
        foreach (var separator in ",|")
        {
            if (start.StartsWith($"Title{separator}Uploader{separator}Url{separator}", StringComparison.OrdinalIgnoreCase))
                return ReadCsv(start, separator);
        }

        return null;
    }

    private static LibraryExport Create(string kind) => new()
    {
        Metadata = new ExportMetadata { Version = kind, ExportedAt = default, Source = "Jo3ba" },
        NamesOnly = true
    };

    private static LibraryExport ReadAddresses(string text)
    {
        var export = Create("text");
        var section = "";
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            if (line[0] == '#')
                section = line.TrimStart('#', ' ');
            else if (section == "Channels")
                export.Channels.Add(new ExportChannel { Url = line, Name = line, IsSubscribed = true, CreatedAt = DateTime.UtcNow });
            else if (section == "Playlists")
                export.Playlists.Add(new ExportPlaylist { Url = line, Name = line, IsSubscribed = true, CreatedAt = DateTime.UtcNow });
            else
                export.Videos.Add(new ExportVideo { Url = line, Title = line, Status = DownloadStatus.Queued, CreatedAt = DateTime.UtcNow });
        }

        export.CountItems();
        return export;
    }

    private static LibraryExport ReadCsv(string text, char separator)
    {
        var export = Create("CSV");
        var rows = ReadRows(text, separator);
        // Of a column that is there twice, the first counts
        var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (index, name) in rows[0].Index())
            columns.TryAdd(name, index);
        var places = new List<(string Playlist, int Position, string Video)>();
        foreach (var row in rows.Skip(1))
        {
            string? Cell(string column) => columns.TryGetValue(column, out var i) && i < row.Count && row[i].Length > 0 ? row[i] : null;
            bool Mark(string column) => string.Equals(Cell(column), "true", StringComparison.OrdinalIgnoreCase);

            var url = Cell("Url") ?? "";
            switch (Cell("Type"))
            {
                case LibraryTextExportFormatter.FolderType:
                    if (Cell("FolderPath") is { } path)
                        export.Folders.Add(new ExportFolder { Path = path, Name = Cell("Title") ?? path, CreatedAt = DateTime.UtcNow });
                    continue;
                case LibraryTextExportFormatter.ChannelType:
                    if (url.Length > 0)
                        export.Channels.Add(new ExportChannel
                        {
                            Url = url,
                            Name = Cell("Title") ?? url,
                            IsSubscribed = Cell("Status") == LibraryTextExportFormatter.Subscribed,
                            LibraryFolderPath = Cell("FolderPath"),
                            CreatedAt = DateTime.UtcNow
                        });
                    continue;
                case LibraryTextExportFormatter.PlaylistType:
                    if (url.Length > 0)
                        export.Playlists.Add(new ExportPlaylist
                        {
                            Url = url,
                            Name = Cell("Title") ?? url,
                            IsSubscribed = Cell("Status") == LibraryTextExportFormatter.Subscribed,
                            LibraryFolderPath = Cell("FolderPath"),
                            ChannelUrl = Cell("ChannelUrl"),
                            CreatedAt = DateTime.UtcNow
                        });
                    continue;
            }

            if (url.Length == 0 && Cell("FilePath") == null)
            {
                export.VideosWithoutAddress++;
                continue;
            }

            var video = new ExportVideo
            {
                Url = url,
                Title = Cell("Title") ?? url,
                Uploader = Cell("Uploader"),
                Status = Enum.TryParse<DownloadStatus>(Cell("Status"), true, out var status) ? status : DownloadStatus.Queued,
                UploadDate = DateTime.TryParseExact(Cell("UploadDate"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null,
                Duration = TimeSpan.TryParse(Cell("Duration"), CultureInfo.InvariantCulture, out var duration) ? duration : null,
                FileSizeBytes = long.TryParse(Cell("FileSizeBytes"), NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : null,
                Format = Cell("Format"),
                Quality = Cell("Quality"),
                IsFavorite = Mark("IsFavorite"),
                IsArchived = Mark("IsArchived"),
                IsWatchLater = Mark("IsWatchLater"),
                IsBookmarked = Mark("IsBookmarked"),
                FolderPath = Cell("FolderPath"),
                TagNames = Cell("Tags")?.Split(LibraryTextExportFormatter.ListSeparator, StringSplitOptions.RemoveEmptyEntries).ToList() ?? [],
                FilePath = Cell("FilePath"),
                ChannelUrl = Cell("ChannelUrl"),
                CreatedAt = DateTime.UtcNow
            };
            export.Videos.Add(video);
            var positions = Cell("PlaylistPositions")?.Split(LibraryTextExportFormatter.ListSeparator) ?? [];
            foreach (var (index, playlist) in (Cell("PlaylistUrls")?.Split(LibraryTextExportFormatter.ListSeparator) ?? []).Index())
                places.Add((playlist, index < positions.Length && int.TryParse(positions[index], out var position) ? position : int.MaxValue, video.Reference));
        }

        var videosOf = places.ToLookup(p => p.Playlist);
        foreach (var playlist in export.Playlists)
            playlist.VideoUrls = videosOf[playlist.Url].OrderBy(p => p.Position).Select(p => p.Video).Distinct().ToList();

        export.CountItems();
        return export;
    }

    /// <summary>The rows of a CSV text; a quoted cell may hold separators, quotes (doubled) and line breaks.</summary>
    private static List<List<string>> ReadRows(string text, char separator)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted && c == '"' && i + 1 < text.Length && text[i + 1] == '"')
            {
                cell.Append('"');
                i++;
            }
            else if (c == '"')
                quoted = !quoted;
            else if (!quoted && (c == separator || c == '\n'))
            {
                row.Add(cell.ToString());
                cell.Clear();
                if (c == '\n')
                {
                    rows.Add(row);
                    row = [];
                }
            }
            else if (quoted || c != '\r')
                cell.Append(c);
        }

        if (cell.Length > 0 || row.Count > 0)
        {
            row.Add(cell.ToString());
            rows.Add(row);
        }

        return rows.Where(r => r.Count > 1).ToList();
    }
}
