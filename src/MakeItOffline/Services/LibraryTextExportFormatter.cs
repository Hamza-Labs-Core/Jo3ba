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
    public static string FormatCsv(LibraryExport export, CsvSeparator separator = CsvSeparator.Comma)
    {
        var between = CsvText.Character(separator);
        string EscapeCsv(string? value) => CsvText.Escape(value, between);

        var sb = new StringBuilder();
        sb.AppendLine(string.Join(between, "Title", "Uploader", "Url", "Status", "UploadDate", "Duration", "FileSizeBytes", "Format", "Quality",
            "IsFavorite", "IsArchived", "IsWatchLater", "IsBookmarked", "FolderPath", "Tags", "FilePath"));

        foreach (var v in export.Videos)
        {
            var row = new[]
            {
                EscapeCsv(v.Title),
                EscapeCsv(v.Uploader),
                EscapeCsv(v.Url),
                EscapeCsv(v.Status.ToString()),
                EscapeCsv(v.UploadDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                EscapeCsv(v.Duration?.ToString("c", CultureInfo.InvariantCulture)),
                EscapeCsv(v.FileSizeBytes?.ToString(CultureInfo.InvariantCulture)),
                EscapeCsv(v.Format),
                EscapeCsv(v.Quality),
                v.IsFavorite ? "true" : "false",
                v.IsArchived ? "true" : "false",
                v.IsWatchLater ? "true" : "false",
                v.IsBookmarked ? "true" : "false",
                EscapeCsv(v.FolderPath),
                EscapeCsv(v.TagNames.Count > 0 ? string.Join("; ", v.TagNames) : null),
                EscapeCsv(v.FilePath)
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
