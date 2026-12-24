using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Data.Repositories;

/// <summary>
/// Repository implementation for Collection entity.
/// Uses DbContextFactory to create short-lived DbContext instances per operation
/// for thread-safe concurrent access.
/// </summary>
public class CollectionRepository : ICollectionRepository
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;

    public CollectionRepository(IDbContextFactory<MakeItOfflineDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    /// <inheritdoc/>
    public async Task<Collection?> GetByIdAsync(int id)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Collections
            .AsNoTracking()
            .Include(c => c.Videos)
            .FirstOrDefaultAsync(c => c.Id == id);
    }

    /// <inheritdoc/>
    public async Task<IEnumerable<Collection>> GetAllAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Collections
            .AsNoTracking()
            .OrderBy(c => c.Name)
            .ToListAsync();
    }

    /// <inheritdoc/>
    public async Task<Collection> CreateAsync(string name, string? description = null, string? color = null)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Collection name cannot be null or whitespace.", nameof(name));
        }

        await using var context = await _contextFactory.CreateDbContextAsync();
        var collection = new Collection
        {
            Name = name.Trim(),
            Description = description?.Trim(),
            Color = color,
            CreatedAt = DateTime.UtcNow
        };

        context.Collections.Add(collection);
        await context.SaveChangesAsync();

        return collection;
    }

    /// <inheritdoc/>
    public async Task UpdateAsync(Collection collection)
    {
        if (collection == null)
        {
            throw new ArgumentNullException(nameof(collection));
        }

        await using var context = await _contextFactory.CreateDbContextAsync();
        var existing = await context.Collections.FindAsync(collection.Id);
        if (existing == null)
        {
            throw new DbUpdateConcurrencyException($"Collection with ID {collection.Id} not found.");
        }

        existing.Name = collection.Name;
        existing.Description = collection.Description;
        existing.Color = collection.Color;
        existing.UpdatedAt = DateTime.UtcNow;

        await context.SaveChangesAsync();
    }

    /// <inheritdoc/>
    public async Task DeleteAsync(int id)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var collection = await context.Collections.FindAsync(id);
        if (collection != null)
        {
            context.Collections.Remove(collection);
            await context.SaveChangesAsync();
        }
    }

    /// <inheritdoc/>
    public async Task AddVideoToCollectionAsync(int collectionId, int videoId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var collection = await context.Collections
            .Include(c => c.Videos)
            .FirstOrDefaultAsync(c => c.Id == collectionId);

        if (collection == null)
        {
            throw new InvalidOperationException($"Collection with ID {collectionId} not found.");
        }

        var video = await context.Videos.FindAsync(videoId);
        if (video == null)
        {
            throw new InvalidOperationException($"Video with ID {videoId} not found.");
        }

        if (!collection.Videos.Any(v => v.Id == videoId))
        {
            collection.Videos.Add(video);
            collection.UpdatedAt = DateTime.UtcNow;
            await context.SaveChangesAsync();
        }
    }

    /// <inheritdoc/>
    public async Task RemoveVideoFromCollectionAsync(int collectionId, int videoId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var collection = await context.Collections
            .Include(c => c.Videos)
            .FirstOrDefaultAsync(c => c.Id == collectionId);

        if (collection != null)
        {
            var video = collection.Videos.FirstOrDefault(v => v.Id == videoId);
            if (video != null)
            {
                collection.Videos.Remove(video);
                collection.UpdatedAt = DateTime.UtcNow;
                await context.SaveChangesAsync();
            }
        }
    }

    /// <inheritdoc/>
    public async Task<IEnumerable<Video>> GetVideosInCollectionAsync(int collectionId, int skip, int take)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var collection = await context.Collections
            .AsNoTracking()
            .Include(c => c.Videos)
            .FirstOrDefaultAsync(c => c.Id == collectionId);

        if (collection == null)
        {
            return Enumerable.Empty<Video>();
        }

        return collection.Videos
            .Skip(skip)
            .Take(take)
            .ToList();
    }

    /// <inheritdoc/>
    public async Task<int> GetVideoCountAsync(int collectionId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var collection = await context.Collections
            .AsNoTracking()
            .Include(c => c.Videos)
            .FirstOrDefaultAsync(c => c.Id == collectionId);

        return collection?.Videos.Count ?? 0;
    }

    /// <inheritdoc/>
    public async Task<Dictionary<int, int>> GetVideoCountsAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Collections
            .AsNoTracking()
            .Select(c => new { c.Id, Count = c.Videos.Count })
            .Where(c => c.Count > 0)
            .ToDictionaryAsync(c => c.Id, c => c.Count);
    }

    /// <inheritdoc/>
    public async Task<bool> NameExistsAsync(string name, int? excludeCollectionId = null)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var lower = name.Trim().ToLowerInvariant();
        return await context.Collections
            .AnyAsync(c => c.Name.ToLower() == lower && (excludeCollectionId == null || c.Id != excludeCollectionId));
    }
}
