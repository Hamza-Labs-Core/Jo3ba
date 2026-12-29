using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Data.Repositories;

/// <summary>The videos the user removed with their files, which checks leave out (<see cref="DeletedVideo"/>).</summary>
public partial class VideoRepository
{
    public async Task RememberDeletedAsync(IEnumerable<string> urls)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var known = (await context.DeletedVideos.Select(d => d.Key).ToListAsync()).ToHashSet(StringComparer.Ordinal);
        foreach (var key in urls.Where(u => !string.IsNullOrWhiteSpace(u)).Select(SubscriptionEntries.KeyOf).Where(known.Add))
            context.DeletedVideos.Add(new DeletedVideo { Key = key, DeletedAt = DateTime.UtcNow });
        await context.SaveChangesAsync();
    }

    public async Task<IReadOnlySet<string>> GetDeletedKeysAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return (await context.DeletedVideos.Select(d => d.Key).ToListAsync()).ToHashSet(StringComparer.Ordinal);
    }

    public async Task<int> ForgetDeletedAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.DeletedVideos.ExecuteDeleteAsync();
    }

    /// <summary>Videos that come into the library again are not deleted ones any more; saved with them.</summary>
    private static async Task ForgetDeletedAsync(MakeItOfflineDbContext context, IReadOnlyCollection<Video> added)
    {
        if (!await context.DeletedVideos.AnyAsync())
            return;

        foreach (var keys in added.Where(v => !string.IsNullOrWhiteSpace(v.Url)).Select(v => SubscriptionEntries.KeyOf(v.Url)).Distinct().Chunk(500))
            context.DeletedVideos.RemoveRange(await context.DeletedVideos.Where(d => keys.Contains(d.Key)).ToListAsync());
    }
}
