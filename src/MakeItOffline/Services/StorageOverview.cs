using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>One video in the "largest videos" list.</summary>
public sealed record StorageVideo(string Title, long Bytes) : ShownRecord
{
    public string Text => $"{DiskSpace.Format(Bytes)}  {Title}";
}

/// <summary>Space used by the videos of one channel (or of no channel).</summary>
public sealed record StorageChannel(string Name, int Count, long Bytes) : ShownRecord
{
    public string Text => Loc.F(Count == 1 ? "StorageSettings.ChannelSizeOne" : "StorageSettings.ChannelSize", DiskSpace.Format(Bytes), Name, Count);
}

/// <summary>How much of everything the library holds (Tartube's Statistics).</summary>
public sealed record LibraryCounts(int Videos, int Downloaded, int Channels, int Playlists, int Folders);

/// <summary>The library totals Settings > Storage shows after Analyze.</summary>
public sealed record StorageTotals(int VideoCount, long TotalBytes, IReadOnlyList<StorageVideo> Largest, IReadOnlyList<StorageChannel> ByChannel,
    LibraryCounts Counts)
{
    /// <summary>"1,200 videos (900 downloaded, 300 not), 12 channels, 4 playlists and 3 library folders".</summary>
    public string Contents => Loc.F("StorageSettings.Contents", Counts.Videos, Counts.Downloaded, Counts.Videos - Counts.Downloaded,
        Counts.Channels, Counts.Playlists, Counts.Folders);

    public string Summary => Loc.F(VideoCount == 1 ? "StorageSettings.TotalOne" : "StorageSettings.Total", VideoCount, DiskSpace.Format(TotalBytes));
}

/// <summary>
/// The drives the library uses and, on demand, how much space its videos take. Reads with database queries only:
/// nothing is loaded at startup and no video list is held in memory.
/// </summary>
public sealed class StorageOverview
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly IDriveInfoProvider _drives;
    private readonly ILoggerService _logger;

    public StorageOverview(IDbContextFactory<MakeItOfflineDbContext> contextFactory, IDriveInfoProvider? drives = null)
    {
        _contextFactory = contextFactory;
        _drives = drives ?? SystemDriveInfoProvider.Instance;
        _logger = LoggerService.ForContext<StorageOverview>();
    }

    /// <summary>The app's download folder and every channel and playlist folder, grouped by drive.</summary>
    public async Task<IReadOnlyList<DriveUsage>> GetDrivesAsync(string appDownloadFolder, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var folders = new List<string?> { appDownloadFolder };
        folders.AddRange(await context.Channels.AsNoTracking()
            .Where(c => c.DownloadFolder != null && c.DownloadFolder != "")
            .Select(c => c.DownloadFolder).Distinct().ToListAsync(cancellationToken));
        folders.AddRange(await context.Playlists.AsNoTracking()
            .Where(p => p.DownloadFolder != null && p.DownloadFolder != "")
            .Select(p => p.DownloadFolder).Distinct().ToListAsync(cancellationToken));

        // Reading a drive can wait for a network share; never on the UI thread
        var drives = await Task.Run(() => DiskSpace.Drives(folders, _drives), cancellationToken);
        _logger.LogInformation("Storage drives: {Drives}",
            string.Join("; ", drives.Select(d => $"{d.Root} {d.SpaceText} ({d.Folders.Count} folders)")));
        return drives;
    }

    /// <summary>Video count and size, the largest videos and the size per channel, from the library.</summary>
    public async Task<StorageTotals> AnalyzeAsync(int largest = 10, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Storage analysis started");
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var downloaded = context.Videos.AsNoTracking()
            .Where(v => v.Status == Models.Data.DownloadStatus.Complete && v.FilePath != null && v.FileRemovedAt == null);

        var count = await downloaded.CountAsync(cancellationToken);
        var total = await downloaded.SumAsync(v => v.FileSizeBytes ?? 0, cancellationToken);
        var top = await downloaded.Where(v => v.FileSizeBytes != null)
            .OrderByDescending(v => v.FileSizeBytes)
            .Take(largest)
            .Select(v => new StorageVideo(v.Title, v.FileSizeBytes ?? 0))
            .ToListAsync(cancellationToken);
        var groups = await downloaded
            .GroupBy(v => v.ChannelId)
            .Select(g => new { ChannelId = g.Key, Count = g.Count(), Bytes = g.Sum(v => v.FileSizeBytes ?? 0) })
            .ToListAsync(cancellationToken);
        var ids = groups.Where(g => g.ChannelId != null).Select(g => g.ChannelId!.Value).ToList();
        var names = await context.Channels.AsNoTracking()
            .Where(c => ids.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);
        var byChannel = groups
            .Select(g => new StorageChannel(
                g.ChannelId is int id && names.TryGetValue(id, out var name) ? name : Loc.T("StorageSettings.NoChannel"), g.Count, g.Bytes))
            .OrderByDescending(c => c.Bytes)
            .ToList();

        var counts = new LibraryCounts(await context.Videos.CountAsync(cancellationToken),
            await context.Videos.CountAsync(v => v.Status == Models.Data.DownloadStatus.Complete, cancellationToken),
            await context.Channels.CountAsync(cancellationToken), await context.Playlists.CountAsync(cancellationToken),
            await context.Folders.CountAsync(cancellationToken));
        var totals = new StorageTotals(count, total, top, byChannel, counts);
        _logger.LogInformation("Storage analysis done: {Summary}, {Channels} channels", totals.Summary, byChannel.Count);
        return totals;
    }
}
