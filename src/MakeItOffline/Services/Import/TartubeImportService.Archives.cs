using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Import;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MakeItOffline.Avalonia.Services.Import;

/// <summary>
/// The lists yt-dlp kept for Tartube of what it downloaded (<see cref="DownloadArchive"/>), so that videos the user deleted
/// since are not downloaded again. The import only reads them; <see cref="TartubeImportCoordinator"/> puts them to use.
/// </summary>
public partial class TartubeImportService
{
    /// <summary>
    /// What the lists name, without the videos that are in the library and have no file: the list would keep those from
    /// being downloaded.
    /// </summary>
    private async Task ReadArchivesAsync(TartubeExportData data, ImportOptions options, ImportStatistics stats)
    {
        try
        {
            var entries = await Task.Run(() => ArchiveEntries(data, options));
            stats.TotalArchiveEntries = entries.Count;
            if (entries.Count == 0)
                return;

            var withoutFile = await _dbContext.Videos.AsNoTracking()
                .Where(v => v.Status != Models.Data.DownloadStatus.Complete || v.FilePath == null || v.FilePath == "")
                .Select(v => v.Url).ToListAsync();
            var wanted = withoutFile.SelectMany(PartsOfAddress).ToHashSet(StringComparer.Ordinal);
            stats.NewArchiveEntries.AddRange(entries.Where(e => !wanted.Contains(e[(e.IndexOf(' ', StringComparison.Ordinal) + 1)..])));
            _logger?.LogInformation("Tartube's download archives name {Count} videos, {Left} of them are in the library without a file",
                entries.Count, entries.Count - stats.NewArchiveEntries.Count);
        }
        catch (Exception ex)
        {
            stats.Errors.Add(string.Format(CultureInfo.InvariantCulture, "Failed to use Tartube's lists of downloaded videos: {0}", ex.Message));
            _logger?.LogError(ex, "Failed to read Tartube's download archives");
        }
    }

    /// <summary>The entries of every archive in Tartube's downloads folder and in the folders its channels have elsewhere.</summary>
    private static HashSet<string> ArchiveEntries(TartubeExportData data, ImportOptions options)
    {
        var folders = new List<string?> { options.TartubeDownloadsPath };
        AddExternal(data.Export.DbDict);
        return DownloadArchive.FindBesideVideos(folders.Where(Directory.Exists).OfType<string>().Distinct(StringComparer.Ordinal))
            .SelectMany(DownloadArchive.Read).ToHashSet(StringComparer.Ordinal);

        void AddExternal(Dictionary<string, TartubeMediaObject>? items)
        {
            foreach (var item in items?.Values ?? Enumerable.Empty<TartubeMediaObject>())
            {
                if (!string.IsNullOrWhiteSpace(item.ExternalDir))
                    folders.Add(item.ExternalDir.Trim());
                AddExternal(item.DbDict);
            }
        }
    }

    /// <summary>What can be the ID of a video in its address; the sites put it in different places.</summary>
    private static IEnumerable<string> PartsOfAddress(string url) => AddressPart().Matches(url).Select(m => m.Value);

    [GeneratedRegex("[A-Za-z0-9_-]+", RegexOptions.CultureInvariant)]
    private static partial Regex AddressPart();
}
