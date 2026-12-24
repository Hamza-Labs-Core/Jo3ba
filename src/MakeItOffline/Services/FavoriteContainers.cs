using System;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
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
/// Marks a channel, playlist or library folder as a favourite, or not, with the videos already in it (Tartube's
/// <c>mark_container_favourite</c>: those in subfolders, channels and playlists of a folder too, but not those
/// channels, playlists and subfolders themselves). New videos a check finds in a favourite channel or playlist, or in
/// a channel or playlist of a favourite library folder, are marked as favourites.
/// </summary>
public sealed class FavoriteContainers
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly ILoggerService _logger;

    /// <summary>Whether the caller is the window's thread, which must not wait for the database; replaced in tests.</summary>
    internal Func<bool> IsOnUiThread { get; set; } = () => UiThread.IsCurrent;

    public FavoriteContainers(IDbContextFactory<MakeItOfflineDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _logger = LoggerService.ForContext<FavoriteContainers>();
    }

    /// <summary>The app's database, or the default one at design time.</summary>
    public static FavoriteContainers Default => new(
        App.ServiceProvider?.GetService<IDbContextFactory<MakeItOfflineDbContext>>() ?? new SimpleDbContextFactory());

    /// <returns>Whether it was found and saved.</returns>
    public Task<bool> SetAsync(FavoriteContainerKind kind, int id, bool favorite) =>
        UiThread.QueryAsync("favourite", () => SaveAsync(kind, id, favorite), IsOnUiThread);

    private async Task<bool> SaveAsync(FavoriteContainerKind kind, int id, bool favorite)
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
            var videos = changed == 0 ? 0 : await new VideoStateService(_contextFactory).MarkAllAsync(kind switch
            {
                FavoriteContainerKind.Channel => new LibraryFilter { ChannelId = id },
                FavoriteContainerKind.Playlist => new LibraryFilter { PlaylistId = id },
                _ => new LibraryFilter { LibraryFolderId = id }
            }, VideoMark.Favourite, favorite);
            _logger.LogInformation("Favourite {State}: {Kind} {Id} (found: {Found}, videos changed: {Videos})",
                favorite ? "on" : "off", kind, id, changed > 0, videos);
            return changed > 0;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not change the favourite of {Kind} {Id}", kind, id);
            return false;
        }
    }
}
