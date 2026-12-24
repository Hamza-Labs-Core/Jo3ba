using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.Services;

/// <summary>A playlist, a library folder or a system view, whose Details window shows.</summary>
public enum ContainerKind
{
    Playlist,
    Folder,
    View
}

/// <summary>One error or warning of a check: whose it is, and what it said.</summary>
public sealed record ContainerProblem(string Source, string Text)
{
    public override string ToString() => $"{Source}: {Loc.ShownError(Text)}";
}

/// <summary>
/// What the Details window of a playlist or library folder shows (Tartube's properties window: its statistics,
/// download history and errors). A library folder counts its own videos and those of its channels and playlists, its
/// subfolders included.
/// </summary>
public sealed class ContainerDetails
{
    public required ContainerKind Kind { get; init; }
    public required int Id { get; init; }
    public required string Name { get; init; }

    /// <summary>The playlist's address; null for a library folder.</summary>
    public string? Url { get; init; }

    /// <summary>The folder on disk a playlist downloads to; null when it uses the default, or for a library folder.</summary>
    public string? DownloadFolder { get; init; }

    /// <summary>For a library folder: its path in the library, e.g. "Music/Rock".</summary>
    public string? Path { get; init; }

    public int Subfolders { get; init; }
    public int Channels { get; init; }
    public int Playlists { get; init; }

    public required ChannelStatistics Statistics { get; init; }

    /// <summary>Which videos its numbers and download history count.</summary>
    public required VideoScope Scope { get; init; }

    /// <summary>The error and warnings of the last checks: the playlist's own, or those of a folder's channels and playlists.</summary>
    public IReadOnlyList<ContainerProblem> Problems { get; init; } = [];

    /// <summary>Its newest videos in the library, newest first.</summary>
    public IReadOnlyList<Video> RecentVideos { get; init; } = [];
}

/// <summary>Reads the Details of playlists and library folders. Sums are made by the database; few rows are read.</summary>
public sealed class ContainerDetailsService
{
    /// <summary>How many of its newest videos the Details window lists.</summary>
    public const int RecentVideoCount = 20;

    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly ILoggerService _logger;

    public ContainerDetailsService(IDbContextFactory<MakeItOfflineDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _logger = LoggerService.ForContext<ContainerDetailsService>();
    }

    /// <summary>The app's database, or the default one at design time.</summary>
    public static ContainerDetailsService Default => new(
        App.ServiceProvider?.GetService<IDbContextFactory<MakeItOfflineDbContext>>() ?? new SimpleDbContextFactory());

    /// <summary>A playlist's Details; null when it no longer exists.</summary>
    public async Task<ContainerDetails?> GetPlaylistAsync(int playlistId)
    {
        var stopwatch = Stopwatch.StartNew();
        await using var context = await _contextFactory.CreateDbContextAsync();
        var playlist = await context.Playlists.AsNoTracking().FirstOrDefaultAsync(p => p.Id == playlistId);
        if (playlist == null)
        {
            _logger.LogWarning("Details of playlist {PlaylistId}: it no longer exists", playlistId);
            return null;
        }

        var scope = VideoScope.Playlist(playlistId);
        var statistics = await CountAsync(context, scope);
        statistics.LastChecked = playlist.LastChecked;
        var problems = ProblemsOf(playlist.DisplayName, playlist.LastCheckError, playlist.LastCheckWarnings).ToList();
        var details = new ContainerDetails
        {
            Kind = ContainerKind.Playlist,
            Id = playlist.Id,
            Name = playlist.DisplayName,
            Url = playlist.Url,
            DownloadFolder = playlist.DownloadFolder,
            Statistics = statistics,
            Scope = scope,
            Problems = problems,
            RecentVideos = await RecentAsync(context, scope)
        };
        _logger.LogInformation("Details of playlist {PlaylistName} ({PlaylistId}) read: {Videos} videos, {Downloaded} downloaded, {Problems} problems in {Duration}ms",
            details.Name, playlistId, statistics.TotalVideos, statistics.DownloadedCount, problems.Count, stopwatch.ElapsedMilliseconds);
        return details;
    }

    /// <summary>A library folder's Details, its subfolders included; null when it no longer exists.</summary>
    public async Task<ContainerDetails?> GetFolderAsync(int folderId)
    {
        var stopwatch = Stopwatch.StartNew();
        await using var context = await _contextFactory.CreateDbContextAsync();
        var folders = await context.Folders.AsNoTracking().Select(f => new { f.Id, f.ParentFolderId, f.Name }).ToListAsync();
        var folder = folders.FirstOrDefault(f => f.Id == folderId);
        if (folder == null)
        {
            _logger.LogWarning("Details of library folder {FolderId}: it no longer exists", folderId);
            return null;
        }

        var ids = LibraryFolderTree.SubtreeIds(folders.Select(f => (f.Id, f.ParentFolderId)), folderId);
        var idList = ids.ToList();
        var channels = await context.Channels.AsNoTracking()
            .Where(c => c.LibraryFolderId != null && idList.Contains(c.LibraryFolderId.Value))
            .Select(c => new { c.Id, c.Name, c.CustomName, c.LastCheckError, c.LastCheckWarnings, c.LastChecked })
            .ToListAsync();
        var playlists = await context.Playlists.AsNoTracking()
            .Where(p => p.LibraryFolderId != null && idList.Contains(p.LibraryFolderId.Value))
            .Select(p => new { p.Id, p.Name, p.CustomName, p.LastCheckError, p.LastCheckWarnings, p.LastChecked })
            .ToListAsync();

        var scope = VideoScope.Folder(folderId, ids, channels.Select(c => c.Id), playlists.Select(p => p.Id));
        var statistics = await CountAsync(context, scope);
        statistics.LastChecked = channels.Select(c => c.LastChecked).Concat(playlists.Select(p => p.LastChecked)).Where(t => t != null).DefaultIfEmpty().Max();

        static string Shown(string name, string? custom) => string.IsNullOrWhiteSpace(custom) ? name : custom;
        var problems = channels.SelectMany(c => ProblemsOf(Shown(c.Name, c.CustomName), c.LastCheckError, c.LastCheckWarnings))
            .Concat(playlists.SelectMany(p => ProblemsOf(Shown(p.Name, p.CustomName), p.LastCheckError, p.LastCheckWarnings)))
            .ToList();

        var byId = folders.ToDictionary(f => f.Id);
        var path = new List<string>();
        var seen = new HashSet<int>();
        for (var current = folder; current != null && seen.Add(current.Id);
             current = current.ParentFolderId is int parent ? byId.GetValueOrDefault(parent) : null)
            path.Insert(0, current.Name);

        var details = new ContainerDetails
        {
            Kind = ContainerKind.Folder,
            Id = folderId,
            Name = folder.Name,
            Path = string.Join("/", path),
            Subfolders = ids.Count - 1,
            Channels = channels.Count,
            Playlists = playlists.Count,
            Statistics = statistics,
            Scope = scope,
            Problems = problems,
            RecentVideos = await RecentAsync(context, scope)
        };
        _logger.LogInformation("Details of library folder {FolderName} ({FolderId}) read: {Subfolders} subfolders, {Channels} channels, {Playlists} playlists, {Videos} videos, {Problems} problems in {Duration}ms",
            details.Name, folderId, details.Subfolders, details.Channels, details.Playlists, statistics.TotalVideos, problems.Count, stopwatch.ElapsedMilliseconds);
        return details;
    }

    /// <summary>The numbers and newest videos of a system view.</summary>
    public async Task<ContainerDetails?> GetViewAsync(string name, LibraryFilter filter)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var videos = await Data.Repositories.VideoRepository.QueryAsync(context, filter);
        var counts = await videos.GroupBy(_ => 1).Select(g => new
        {
            Total = g.Count(),
            Downloaded = g.Count(v => v.Status == Models.Data.DownloadStatus.Complete),
            Missing = g.Count(v => v.IsMissing),
            Favorites = g.Count(v => v.IsFavorite),
            Bytes = g.Sum(v => v.FileSizeBytes > 0 ? v.FileSizeBytes : 0)
        }).FirstOrDefaultAsync();
        var watched = await videos.CountAsync(v => context.WatchHistories.Any(w => w.VideoId == v.Id && w.IsWatched));
        // Durations are kept as seconds in the database, which EF cannot add up as times
        var seconds = (await videos.Where(v => v.Duration != null).Select(v => v.Duration!.Value).ToListAsync()).Sum(d => (long)d.TotalSeconds);
        return new ContainerDetails
        {
            Kind = ContainerKind.View,
            Id = 0,
            Name = name,
            Statistics = new ChannelStatistics
            {
                TotalVideos = counts?.Total ?? 0,
                DownloadedCount = counts?.Downloaded ?? 0,
                PendingCount = (counts?.Total ?? 0) - (counts?.Downloaded ?? 0),
                MissingCount = counts?.Missing ?? 0,
                FavoritesCount = counts?.Favorites ?? 0,
                WatchedCount = watched,
                TotalSizeBytes = counts?.Bytes ?? 0,
                TotalDurationSeconds = seconds
            },
            Scope = VideoScope.All,
            RecentVideos = await videos.AsNoTracking().OrderByDescending(v => v.DownloadedAt ?? v.CreatedAt).Take(RecentVideoCount).ToListAsync()
        };
    }

    /// <summary>The error and the warnings of one check, each as its own line.</summary>
    internal static IEnumerable<ContainerProblem> ProblemsOf(string source, string? error, string? warnings)
    {
        if (!string.IsNullOrWhiteSpace(error))
            yield return new ContainerProblem(source, error.Trim());
        if (!string.IsNullOrWhiteSpace(warnings))
            yield return new ContainerProblem(source, warnings.Trim());
    }

    /// <summary>Counts the videos in the scope, as the channel Details does, in one query.</summary>
    private static async Task<ChannelStatistics> CountAsync(MakeItOfflineDbContext context, VideoScope scope)
    {
        var connection = context.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
            await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT
                COUNT(*),
                COALESCE(SUM(CASE WHEN v."Status" = @complete THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN v."Status" <> @complete THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN v."IsMissing" <> 0 THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN v."IsFavorite" <> 0 THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN w."IsWatched" = 1 THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN v."FileSizeBytes" > 0 THEN v."FileSizeBytes" ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN v."DurationSeconds" > 0 THEN v."DurationSeconds" ELSE 0 END), 0)
            FROM "Videos" v
            LEFT JOIN (
                SELECT "VideoId", MAX(CASE WHEN "IsWatched" <> 0 THEN 1 ELSE 0 END) AS "IsWatched"
                FROM "WatchHistories"
                GROUP BY "VideoId"
            ) w ON w."VideoId" = v."Id"
            WHERE {scope.WhereSql}
            """;
        var complete = command.CreateParameter();
        complete.ParameterName = "@complete";
        complete.Value = (int)Models.Data.DownloadStatus.Complete;
        command.Parameters.Add(complete);

        await using var reader = await command.ExecuteReaderAsync();
        var statistics = new ChannelStatistics();
        if (await reader.ReadAsync())
        {
            statistics.TotalVideos = Convert.ToInt32(reader.GetValue(0));
            statistics.DownloadedCount = Convert.ToInt32(reader.GetValue(1));
            statistics.PendingCount = Convert.ToInt32(reader.GetValue(2));
            statistics.MissingCount = Convert.ToInt32(reader.GetValue(3));
            statistics.FavoritesCount = Convert.ToInt32(reader.GetValue(4));
            statistics.WatchedCount = Convert.ToInt32(reader.GetValue(5));
            statistics.TotalSizeBytes = Convert.ToInt64(reader.GetValue(6));
            statistics.TotalDurationSeconds = Convert.ToInt64(reader.GetValue(7));
        }

        return statistics;
    }

    private static async Task<IReadOnlyList<Video>> RecentAsync(MakeItOfflineDbContext context, VideoScope scope)
    {
        // The scope holds only numbers, written by VideoScope
        var sql = "SELECT v.* FROM \"Videos\" AS v WHERE " + scope.WhereSql;
        return await context.Videos.FromSqlRaw(sql)
            .AsNoTracking()
            .OrderByDescending(v => v.DownloadedAt ?? v.CreatedAt)
            .Take(RecentVideoCount)
            .ToListAsync();
    }
}
