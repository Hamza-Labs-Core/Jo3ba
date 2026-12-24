using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Search;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Saved searches of the Library, kept in the database. Every call uses its own short-lived database context, so that
/// several screens can use the service at once.
/// </summary>
public class SavedSearchService
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly ILoggerService _logger;

    public SavedSearchService(IDbContextFactory<MakeItOfflineDbContext>? contextFactory = null, ILoggerService? logger = null)
    {
        _logger = logger ?? LoggerService.ForContext<SavedSearchService>();
        _contextFactory = contextFactory ?? new SimpleDbContextFactory();
    }

    /// <summary>
    /// All saved searches: favourites first, then the most recently used.
    /// </summary>
    public async Task<List<SavedSearch>> LoadAsync()
    {
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync();
            var searches = await context.SavedSearches
                .AsNoTracking()
                .OrderByDescending(s => s.IsFavorite)
                .ThenByDescending(s => s.LastUsedAt ?? s.CreatedAt)
                .ToListAsync();

            _logger.LogInformation("Loaded {Count} saved searches from database", searches.Count);
            return searches;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load saved searches from database");
            return new List<SavedSearch>();
        }
    }

    /// <summary>
    /// All saved searches (ordered by favorite and last used)
    /// </summary>
    public List<SavedSearch> GetAll()
    {
        try
        {
            using var context = _contextFactory.CreateDbContext();
            return context.SavedSearches
                .AsNoTracking()
                .OrderByDescending(s => s.IsFavorite)
                .ThenByDescending(s => s.LastUsedAt ?? s.CreatedAt)
                .ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get all saved searches");
            return new List<SavedSearch>();
        }
    }

    /// <summary>
    /// A saved search by ID
    /// </summary>
    public async Task<SavedSearch?> GetByIdAsync(int id)
    {
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync();
            return await context.SavedSearches
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get saved search by ID: {Id}", id);
            return null;
        }
    }

    /// <summary>
    /// Adds a saved search; its ID is set.
    /// </summary>
    public async Task<SavedSearch> AddAsync(SavedSearch search)
    {
        if (string.IsNullOrWhiteSpace(search.Name))
        {
            throw new ArgumentException("Search name cannot be empty", nameof(search));
        }

        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync();
            search.CreatedAt = DateTime.Now;
            context.SavedSearches.Add(search);
            await context.SaveChangesAsync();

            _logger.LogInformation("Added new saved search {Id}: {Name}", search.Id, search.Name ?? string.Empty);
            return search;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to add saved search: {Name}", search.Name ?? string.Empty);
            throw;
        }
    }

    /// <summary>
    /// Update an existing saved search
    /// </summary>
    public async Task<SavedSearch> UpdateAsync(SavedSearch search)
    {
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync();
            var existing = await context.SavedSearches.FindAsync(search.Id);
            if (existing == null)
            {
                throw new ArgumentException($"Saved search with ID {search.Id} not found", nameof(search));
            }

            context.Entry(existing).CurrentValues.SetValues(search);
            await context.SaveChangesAsync();

            _logger.LogInformation("Updated saved search: {Name}", search.Name ?? string.Empty);
            return search;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to update saved search: {Id}", search.Id);
            throw;
        }
    }

    /// <summary>
    /// Gives a saved search another name.
    /// </summary>
    public async Task RenameAsync(int id, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Search name cannot be empty", nameof(name));
        }

        await using var context = await _contextFactory.CreateDbContextAsync();
        var search = await context.SavedSearches.FindAsync(id);
        if (search == null)
        {
            _logger.LogWarning("Saved search {Id} to rename was not found", id);
            return;
        }

        var old = search.Name;
        search.Name = name.Trim();
        await context.SaveChangesAsync();
        _logger.LogInformation("Renamed saved search {Id} from {Old} to {Name}", id, old ?? string.Empty, search.Name ?? string.Empty);
    }

    /// <summary>
    /// Delete a saved search
    /// </summary>
    public async Task DeleteAsync(int id)
    {
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync();
            var search = await context.SavedSearches.FindAsync(id);
            if (search != null)
            {
                context.SavedSearches.Remove(search);
                await context.SaveChangesAsync();
                _logger.LogInformation("Deleted saved search: {Name}", search.Name ?? string.Empty);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to delete saved search: {Id}", id);
            throw;
        }
    }

    /// <summary>
    /// Mark a search as used (updates last used date and use count)
    /// </summary>
    public async Task MarkAsUsedAsync(int id)
    {
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync();
            var search = await context.SavedSearches.FindAsync(id);
            if (search != null)
            {
                search.LastUsedAt = DateTime.Now;
                search.UseCount++;
                await context.SaveChangesAsync();
                _logger.LogDebug("Marked search as used: {Name} (use count: {UseCount})", search.Name ?? string.Empty, search.UseCount);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to mark search as used: {Id}", id);
        }
    }

    /// <summary>
    /// Toggle favorite status of a saved search
    /// </summary>
    public async Task ToggleFavoriteAsync(int id)
    {
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync();
            var search = await context.SavedSearches.FindAsync(id);
            if (search != null)
            {
                search.IsFavorite = !search.IsFavorite;
                await context.SaveChangesAsync();
                _logger.LogDebug("Toggled favorite for search: {Name} (favorite: {IsFavorite})", search.Name ?? string.Empty, search.IsFavorite);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to toggle favorite: {Id}", id);
        }
    }

    /// <summary>
    /// Check if a search with the same name already exists
    /// </summary>
    public bool Exists(string name)
    {
        try
        {
            using var context = _contextFactory.CreateDbContext();
            var lower = name.Trim().ToLowerInvariant();
            return context.SavedSearches.Any(s => s.Name!.ToLower() == lower);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to check if saved search exists: {Name}", name);
            return false;
        }
    }
}
