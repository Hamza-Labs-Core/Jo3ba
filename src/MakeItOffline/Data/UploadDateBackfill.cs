using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Data;

/// <summary>
/// Fills in the upload date of videos that have none from their .info.json (the recorded one, or the one next to the
/// file), so that sort by upload date can place them. Videos without an info file get their date on their channel's
/// next check. Runs in the background after start; a stored date is only replaced when it is that of the file.
/// </summary>
public sealed class UploadDateBackfill
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly ILoggerService _logger = LoggerService.ForContext<UploadDateBackfill>();

    public UploadDateBackfill(IDbContextFactory<MakeItOfflineDbContext> contextFactory)
    {
        _contextFactory = contextFactory;
    }

    /// <summary>At most this many info files are read on one start, so that a large library does not read for long.</summary>
    public int Limit { get; init; } = 5000;

    /// <summary>How many videos are read from the database at a time.</summary>
    private const int BatchSize = 5000;

    /// <summary>The info files in a folder. Internal so that tests can count how often a folder is read.</summary>
    internal Func<string, IEnumerable<string>> InfoFilesIn { get; init; } = folder => Directory.EnumerateFiles(folder, "*" + InfoFileEnd);

    private const string InfoFileEnd = ".info.json";

    /// <summary>Returns how many videos got an upload date.</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        var watch = Stopwatch.StartNew();
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        // A folder is read once: asking a slow drive for the info file of each video takes minutes when there are none.
        // Videos without one stay candidates, so all of them are gone through, or the first ones would hide the others.
        var infoFiles = new Dictionary<string, HashSet<string>>(FileNames);
        var filled = 0;
        var read = 0;
        var looked = 0;
        var after = 0;
        while (read < Limit)
        {
            var batch = await ReadBatchAsync(context, after, cancellationToken).ConfigureAwait(false);
            if (batch.Count == 0)
                break;
            after = batch[^1].Id;
            foreach (var video in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                looked++;
                if (FindInfoFile(video.InfoJsonPath, video.FilePath, infoFiles) is not { } path)
                    continue;

                read++;
                var bytes = await VideoComments.ReadInfoFileAsync(path, cancellationToken).ConfigureAwait(false);
                if (bytes != null && VideoComments.ReadUploadDate(bytes) is { } date)
                {
                    filled += await context.Videos
                        .Where(v => v.Id == video.Id && (v.UploadDate == null || v.UploadDateFromFile))
                        .ExecuteUpdateAsync(s => s.SetProperty(v => v.UploadDate, (DateTime?)date).SetProperty(v => v.UploadDateFromFile, false), cancellationToken)
                        .ConfigureAwait(false);
                }

                if (read >= Limit)
                    break;
            }
        }

        _logger.LogInformation("Upload date backfill: {Filled} of {Candidates} videos without a date got one from {Read} info files in {Folders} folders in {Elapsed} ms",
            filled, looked, read, infoFiles.Count, watch.ElapsedMilliseconds);
        return filled;
    }

    private sealed record Candidate(int Id, string? InfoJsonPath, string? FilePath);

    // Paths are compared on disk after loading (they go through the path mapping), never in SQL
    private static Task<List<Candidate>> ReadBatchAsync(MakeItOfflineDbContext context, int after, CancellationToken cancellationToken) =>
        context.Videos
            .AsNoTracking()
            .Where(v => v.Id > after)
            .Where(v => ((v.UploadDate == null || v.UploadDateFromFile) && v.InfoJsonPath != null && v.InfoJsonPath != "") ||
                        (v.UploadDate == null && v.FilePath != null && v.FilePath != ""))
            .OrderBy(v => v.Id)
            .Select(v => new Candidate(v.Id, v.InfoJsonPath, v.FilePath))
            .Take(BatchSize)
            .ToListAsync(cancellationToken);

    private static readonly StringComparer FileNames = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>The recorded info file, or else the one next to the video, as <see cref="VideoComments.FindInfoFile(string?, string?)"/> finds it.</summary>
    private string? FindInfoFile(string? infoJsonPath, string? filePath, Dictionary<string, HashSet<string>> infoFiles)
    {
        if (!string.IsNullOrEmpty(infoJsonPath) && IsThere(infoJsonPath))
            return infoJsonPath;
        return !string.IsNullOrEmpty(filePath) && VideoComments.InfoFileNextTo(filePath) is var nextTo && IsThere(nextTo) ? nextTo : null;

        bool IsThere(string path)
        {
            var folder = Path.GetDirectoryName(path);
            // One recorded under another name is not in the list of info files
            if (string.IsNullOrEmpty(folder) || !path.EndsWith(InfoFileEnd, StringComparison.OrdinalIgnoreCase))
                return File.Exists(path);
            if (!infoFiles.TryGetValue(folder, out var names))
                infoFiles[folder] = names = Names(folder);
            return names.Contains(Path.GetFileName(path));
        }
    }

    private HashSet<string> Names(string folder)
    {
        try
        {
            return InfoFilesIn(folder).Select(file => Path.GetFileName(file)).ToHashSet(FileNames);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Gone, or its drive is not connected: tried again on the next start
            _logger.LogDebug("Upload date backfill could not read {Folder}: {Error}", folder, ex.Message);
            return [];
        }
    }
}
