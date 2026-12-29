using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Import;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MakeItOffline.Avalonia.Services.Import;

/// <summary>
/// Tartube's download options become download profiles, given to the channels, playlists, folders and videos that had
/// them. One that already has a profile keeps it.
/// </summary>
public partial class TartubeImportService
{
    private const string GeneralOptionsName = "Tartube";

    /// <summary>Those something uses, and the general ones when they were changed: nothing gets these by itself.</summary>
    private static IEnumerable<TartubeOptions> OptionsToImport(TartubeExport export) =>
        (export.Options ?? []).Where(o => o.UsedBy is { Count: > 0 } || (o.IsGeneral == true && !IsDefault(o)));

    private static bool IsDefault(TartubeOptions options)
    {
        var profile = TartubeOptionsMapper.Map(options, GeneralOptionsName).Profile;
        // On by default in a database from Windows, which may be imported on another system
        profile.WindowsFileNames = false;
        return ProfilePortabilityService.SameOptions(profile, new DownloadProfile { Name = GeneralOptionsName });
    }

    private async Task ImportOptionsAsync(TartubeExport export, ImportStatistics stats, TartubeIdMapping idMapping)
    {
        var all = OptionsToImport(export).ToList();
        stats.TotalProfiles = all.Count;
        if (all.Count == 0)
            return;

        var profiles = await _dbContext.DownloadProfiles.AsNoTracking().OrderBy(p => p.Id).ToListAsync();
        foreach (var source in all)
        {
            var name = source.IsGeneral == true || string.IsNullOrWhiteSpace(source.Name) ? GeneralOptionsName : source.Name.Trim();
            try
            {
                var users = await WithoutProfileAsync(source.UsedBy ?? [], idMapping);
                if (users.Count == 0 && source.IsGeneral != true)
                    continue;

                var (profile, leftOut) = TartubeOptionsMapper.Map(source, name);
                if (ProfilePortabilityService.MakeSafe(profile) is { } note)
                    stats.Warnings.Add(note);
                // Tartube copies a set for each channel: those that download the same way share one profile
                if (profiles.FirstOrDefault(p => ProfilePortabilityService.SameOptions(p, profile)) is { } same)
                    profile = same;
                else
                {
                    profile.Name = ProfilePortabilityService.MakeUniqueName(profile.Name, profiles.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase));
                    _dbContext.DownloadProfiles.Add(profile);
                    await _dbContext.SaveChangesAsync();
                    _dbContext.Entry(profile).State = EntityState.Detached;
                    profiles.Add(profile);
                    stats.ImportedProfiles++;
                    if (leftOut.Count > 0)
                        stats.Warnings.Add($"Download options {name}: left out {string.Join(", ", leftOut.Distinct().Select(o => o.Replace('_', ' ')))}");
                }

                foreach (var set in users)
                    await set(profile.Id);
                _logger?.LogInformation("Tartube download options {Name}: profile {Profile} (ID: {Id}) for {Users} items, left out {LeftOut}",
                    name, profile.Name, profile.Id, users.Count, leftOut);
            }
            catch (Exception ex)
            {
                _dbContext.ChangeTracker.Clear();
                stats.Errors.Add($"Failed to import download options {name}: {ex.Message}");
                _logger?.LogError(ex, "Failed to import Tartube download options {Name}", name);
            }
        }
    }

    /// <summary>What gives each imported item its profile; one that has a profile, or is not in the library, is not there.</summary>
    private async Task<List<Func<int, Task>>> WithoutProfileAsync(IReadOnlyList<int> tartubeIds, TartubeIdMapping idMapping)
    {
        var users = new List<Func<int, Task>>();
        foreach (var tartubeId in tartubeIds.Distinct())
        {
            if (idMapping.GetChannelId(tartubeId) is { } channel)
            {
                var row = _dbContext.Channels.Where(c => c.Id == channel && c.DownloadProfileId == null);
                if (await row.AnyAsync())
                    users.Add(id => row.ExecuteUpdateAsync(s => s.SetProperty(c => c.DownloadProfileId, id)));
            }
            else if (idMapping.GetPlaylistId(tartubeId) is { } playlist)
            {
                var row = _dbContext.Playlists.Where(p => p.Id == playlist && p.DownloadProfileId == null);
                if (await row.AnyAsync())
                    users.Add(id => row.ExecuteUpdateAsync(s => s.SetProperty(p => p.DownloadProfileId, id)));
            }
            else if (idMapping.GetFolderId(tartubeId) is { } folder)
            {
                var row = _dbContext.Folders.Where(f => f.Id == folder && f.DownloadProfileId == null);
                if (await row.AnyAsync())
                    users.Add(id => row.ExecuteUpdateAsync(s => s.SetProperty(f => f.DownloadProfileId, id)));
            }
            else if (idMapping.GetVideoId(tartubeId) is { } video)
            {
                var row = _dbContext.Videos.Where(v => v.Id == video && v.DownloadProfileId == null);
                if (await row.AnyAsync())
                    users.Add(id => row.ExecuteUpdateAsync(s => s.SetProperty(v => v.DownloadProfileId, id)));
            }
        }

        return users;
    }
}
