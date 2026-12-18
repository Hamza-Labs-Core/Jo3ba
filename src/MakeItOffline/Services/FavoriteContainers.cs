using System;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.Services;

/// <summary>What can be a favourite besides a video.</summary>
public enum FavoriteContainerKind
{
    Channel,
    Playlist,
    Folder
}

/// <summary>
/// Marks a channel, playlist or library folder as a favourite, or not. New videos a check finds in a favourite
/// channel or playlist, or in a channel or playlist of a favourite library folder, are marked as favourites.
/// </summary>
public sealed class FavoriteContainers
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly ILoggerService _logger;

    public FavoriteContainers(IDbContextFactory<MakeItOfflineDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _logger = LoggerService.ForContext<FavoriteContainers>();
    }

    /// <summary>The app's database, or the default one at design time.</summary>
    public static FavoriteContainers Default => new(
        App.ServiceProvider?.GetService<IDbContextFactory<MakeItOfflineDbContext>>() ?? new SimpleDbContextFactory());

    /// <returns>Whether it was found and saved.</returns>
    public async Task<bool> SetAsync(FavoriteContainerKind kind, int id, bool favorite)
    {
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync();
            var changed = kind switch
            {
                FavoriteContainerKind.Channel => await context.Channels.Where(c => c.Id == id)
                    .ExecuteUpdateAsync(u => u.SetProperty(c => c.IsFavorite, favorite)),
                FavoriteContainerKind.Playlist => await context.Playlists.Where(p => p.Id == id)
                    .ExecuteUpdateAsync(u => u.SetProperty(p => p.IsFavorite, favorite)),
                _ => await context.Folders.Where(f => f.Id == id)
                    .ExecuteUpdateAsync(u => u.SetProperty(f => f.IsFavorite, favorite))
            };
            _logger.LogInformation("Favourite {State}: {Kind} {Id} (found: {Found})",
                favorite ? "on" : "off", kind, id, changed > 0);
            return changed > 0;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not change the favourite of {Kind} {Id}", kind, id);
            return false;
        }
    }
}
