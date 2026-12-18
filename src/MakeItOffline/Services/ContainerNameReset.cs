using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.Services;

/// <summary>A channel or a playlist, whose name or addresses are changed in bulk.</summary>
public enum SourceKind
{
    Channel,
    Playlist
}

/// <summary>A name its videos' metadata gives a channel or playlist, and the name it has now.</summary>
public sealed record NameResetProposal(SourceKind Kind, int Id, string CurrentName, string MetadataName, int Votes);

/// <summary>
/// "Reset names from metadata", as Tartube's reset of a channel's or playlist's name: the name its downloaded videos'
/// .info.json give it (the channel name for a channel, the playlist title for a playlist), else the uploader of most of
/// a channel's videos. Only the name in Jo3ba changes: nothing on disk is renamed.
/// </summary>
public sealed class ContainerNameReset
{
    /// <summary>How many .info.json files of each channel or playlist are read: the newest.</summary>
    internal const int FilesPerSource = 5;

    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly ILoggerService _logger;

    public ContainerNameReset(IDbContextFactory<MakeItOfflineDbContext> contextFactory, ILoggerService? logger = null)
    {
        _contextFactory = contextFactory;
        _logger = logger ?? LoggerService.ForContext<ContainerNameReset>();
    }

    public static ContainerNameReset Default => new(
        App.ServiceProvider?.GetService<IDbContextFactory<MakeItOfflineDbContext>>() ?? new SimpleDbContextFactory());

    /// <summary>The name a video's .info.json gives its channel ("channel", else "uploader") or playlist ("playlist_title").</summary>
    internal static string? NameIn(string json, SourceKind kind)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;
            string[] keys = kind == SourceKind.Channel ? ["channel", "uploader"] : ["playlist_title", "playlist"];
            foreach (var key in keys)
            {
                if (doc.RootElement.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
                    && value.GetString()?.Trim() is { Length: > 0 } name)
                    return name;
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    /// <summary>The name most of the given names agree on (the first one met on a tie), and how many gave it.</summary>
    internal static (string Name, int Votes)? MostCommon(IEnumerable<string?> names)
    {
        var counted = names
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n!.Trim())
            .Select((name, index) => (name, index))
            .GroupBy(x => x.name, StringComparer.Ordinal)
            .Select(g => (Name: g.Key, Votes: g.Count(), First: g.Min(x => x.index)))
            .OrderByDescending(x => x.Votes)
            .ThenBy(x => x.First)
            .FirstOrDefault();
        return counted.Name == null ? null : (counted.Name, counted.Votes);
    }

    private static string? ReadName(string? infoJsonPath, SourceKind kind)
    {
        if (string.IsNullOrWhiteSpace(infoJsonPath) || !File.Exists(infoJsonPath))
            return null;
        try
        {
            return NameIn(File.ReadAllText(infoJsonPath), kind);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// For every channel and playlist whose metadata gives another name than the one shown, that name. Reads at most
    /// <see cref="FilesPerSource"/> .info.json files of each.
    /// </summary>
    public async Task<IReadOnlyList<NameResetProposal>> ProposeAsync(Func<string?, SourceKind, string?>? readName = null)
    {
        readName ??= ReadName;
        await using var context = await _contextFactory.CreateDbContextAsync();
        var proposals = new List<NameResetProposal>();

        var channels = await context.Channels.AsNoTracking().ToListAsync();
        foreach (var channel in channels)
        {
            var files = await context.Videos.AsNoTracking()
                .Where(v => v.ChannelId == channel.Id && v.InfoJsonPath != null)
                .OrderByDescending(v => v.DownloadedAt ?? v.CreatedAt)
                .Select(v => v.InfoJsonPath)
                .Take(FilesPerSource)
                .ToListAsync();
            var found = MostCommon(files.Select(f => readName(f, SourceKind.Channel)));
            if (found == null)
            {
                // No metadata file: the uploader most of its videos name
                var uploaders = await context.Videos.AsNoTracking()
                    .Where(v => v.ChannelId == channel.Id && v.Uploader != null)
                    .Select(v => v.Uploader)
                    .ToListAsync();
                found = MostCommon(uploaders);
            }

            if (found is { } name && !string.Equals(name.Name, channel.DisplayName, StringComparison.Ordinal))
                proposals.Add(new NameResetProposal(SourceKind.Channel, channel.Id, channel.DisplayName, name.Name, name.Votes));
        }

        var playlists = await context.Playlists.AsNoTracking().ToListAsync();
        foreach (var playlist in playlists)
        {
            var files = await context.PlaylistVideos.AsNoTracking()
                .Where(pv => pv.PlaylistId == playlist.Id && pv.Video.InfoJsonPath != null)
                .OrderByDescending(pv => pv.Video.DownloadedAt ?? pv.Video.CreatedAt)
                .Select(pv => pv.Video.InfoJsonPath)
                .Take(FilesPerSource)
                .ToListAsync();
            if (MostCommon(files.Select(f => readName(f, SourceKind.Playlist))) is { } name
                && !string.Equals(name.Name, playlist.DisplayName, StringComparison.Ordinal))
                proposals.Add(new NameResetProposal(SourceKind.Playlist, playlist.Id, playlist.DisplayName, name.Name, name.Votes));
        }

        _logger.LogInformation("Name reset: {Count} of {Channels} channels and {Playlists} playlists have another name in their metadata",
            proposals.Count, channels.Count, playlists.Count);
        return proposals;
    }

    /// <summary>
    /// Gives each its metadata name, or the name typed over it (kept as the name shown in Jo3ba). Returns how many changed.
    /// </summary>
    public async Task<int> ApplyAsync(IEnumerable<(NameResetProposal Proposal, string Name)> chosen)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var changed = 0;
        foreach (var (proposal, typed) in chosen)
        {
            var custom = LibraryRename.CustomNameFor(typed, proposal.MetadataName);
            if (proposal.Kind == SourceKind.Channel)
            {
                if (await context.Channels.FirstOrDefaultAsync(c => c.Id == proposal.Id) is not { } channel)
                    continue;
                channel.Name = proposal.MetadataName;
                channel.CustomName = custom;
            }
            else
            {
                if (await context.Playlists.FirstOrDefaultAsync(p => p.Id == proposal.Id) is not { } playlist)
                    continue;
                playlist.Name = proposal.MetadataName;
                playlist.CustomName = custom;
            }

            changed++;
            _logger.LogInformation("Name reset: {Kind} {Id} from {Before} to {After} (shown as {Shown})",
                proposal.Kind, proposal.Id, proposal.CurrentName, proposal.MetadataName, custom ?? proposal.MetadataName);
        }

        await context.SaveChangesAsync();
        return changed;
    }
}
