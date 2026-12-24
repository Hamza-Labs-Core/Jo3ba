using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Data.Repositories;

/// <summary>
/// Repository implementation for Tag entity operations.
/// Uses DbContextFactory to create short-lived DbContext instances per operation
/// for thread-safe concurrent access.
/// </summary>
public class TagRepository : ITagRepository
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;

    public TagRepository(IDbContextFactory<MakeItOfflineDbContext> contextFactory)
    {
        _contextFactory = contextFactory;
    }

    public async Task<Tag?> GetByIdAsync(int id)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Tags
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == id);
    }

    /// <summary>
    /// Get tag by ID with change tracking enabled for editing operations.
    /// </summary>
    public async Task<Tag?> GetByIdForEditAsync(int id)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Tags.FirstOrDefaultAsync(t => t.Id == id);
    }

    public async Task<IEnumerable<Tag>> GetAllAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Tags
            .AsNoTracking()
            .OrderBy(t => t.Name)
            .ToListAsync();
    }

    public async Task<Tag?> GetByNameAsync(string name)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var lower = name.ToLowerInvariant();
        return await context.Tags
            .AsNoTracking()
            .Where(t => t.Name.ToLower() == lower)
            .FirstOrDefaultAsync();
    }

    public async Task<IEnumerable<Tag>> SearchByNameAsync(string searchQuery, int limit = 10)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        if (string.IsNullOrWhiteSpace(searchQuery))
        {
            return await context.Tags
                .AsNoTracking()
                .OrderBy(t => t.Name)
                .Take(limit)
                .ToListAsync();
        }

        var lowerQuery = searchQuery.ToLowerInvariant();
        return await context.Tags
            .AsNoTracking()
            .Where(t => t.Name.ToLower().Contains(lowerQuery))
            .OrderBy(t => t.Name)
            .Take(limit)
            .ToListAsync();
    }

    public async Task<IEnumerable<Tag>> GetTagsForVideoAsync(int videoId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var video = await context.Videos
            .AsNoTracking()
            .Include(v => v.Tags)
            .FirstOrDefaultAsync(v => v.Id == videoId);

        return video?.Tags.OrderBy(t => t.Name).ToList() ?? new List<Tag>();
    }

    public async Task<Tag> AddAsync(Tag tag)
    {
        tag.CreatedAt = DateTime.UtcNow;

        await using var context = await _contextFactory.CreateDbContextAsync();
        context.Tags.Add(tag);
        await context.SaveChangesAsync();

        return tag;
    }

    public async Task<Tag> UpdateAsync(Tag tag)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        context.Tags.Update(tag);
        await context.SaveChangesAsync();

        return tag;
    }

    public async Task DeleteAsync(int id)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var tag = await context.Tags
            .Include(t => t.Videos)
            .FirstOrDefaultAsync(t => t.Id == id);

        if (tag == null)
            return;

        context.Tags.Remove(tag);
        await context.SaveChangesAsync();
    }

    public async Task AddTagToVideoAsync(int tagId, int videoId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var tag = await context.Tags
            .Include(t => t.Videos)
            .FirstOrDefaultAsync(t => t.Id == tagId);

        var video = await context.Videos
            .Include(v => v.Tags)
            .FirstOrDefaultAsync(v => v.Id == videoId);

        if (tag == null || video == null)
            return;

        if (!video.Tags.Any(t => t.Id == tagId))
        {
            video.Tags.Add(tag);
            await context.SaveChangesAsync();
        }
    }

    public async Task RemoveTagFromVideoAsync(int tagId, int videoId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var video = await context.Videos
            .Include(v => v.Tags)
            .FirstOrDefaultAsync(v => v.Id == videoId);

        if (video == null)
            return;

        var tagToRemove = video.Tags.FirstOrDefault(t => t.Id == tagId);
        if (tagToRemove != null)
        {
            video.Tags.Remove(tagToRemove);
            await context.SaveChangesAsync();
        }
    }

    public async Task<int> GetVideoCountForTagAsync(int tagId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var tag = await context.Tags
            .AsNoTracking()
            .Include(t => t.Videos)
            .FirstOrDefaultAsync(t => t.Id == tagId);

        return tag?.Videos.Count ?? 0;
    }

    public async Task<IEnumerable<Tag>> GetMostUsedTagsAsync(int limit = 10)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Tags
            .AsNoTracking()
            .Include(t => t.Videos)
            .OrderByDescending(t => t.Videos.Count)
            .ThenBy(t => t.Name)
            .Take(limit)
            .ToListAsync();
    }

    public async Task<Dictionary<int, int>> GetUsageCountsAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Tags
            .AsNoTracking()
            .Select(t => new { t.Id, Count = t.Videos.Count })
            .Where(t => t.Count > 0)
            .ToDictionaryAsync(t => t.Id, t => t.Count);
    }

    public async Task<bool> ExistsAsync(int id)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Tags.AnyAsync(t => t.Id == id);
    }

    public async Task<bool> NameExistsAsync(string name, int? excludeTagId = null)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var lower = name.ToLowerInvariant();
        var query = context.Tags
            .Where(t => t.Name.ToLower() == lower);

        if (excludeTagId.HasValue)
        {
            query = query.Where(t => t.Id != excludeTagId.Value);
        }

        return await query.AnyAsync();
    }
}
