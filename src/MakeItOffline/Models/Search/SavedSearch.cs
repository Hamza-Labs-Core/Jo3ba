using System;

namespace MakeItOffline.Avalonia.Models.Search;

/// <summary>
/// Represents a saved search query for quick access
/// </summary>
public class SavedSearch : ShownItem
{
    /// <summary>
    /// Unique identifier
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// User-friendly name for the saved search
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// The search query string
    /// </summary>
    public required string Query { get; set; }

    /// <summary>
    /// Serialized SearchFilters as JSON
    /// </summary>
    public string? FiltersJson { get; set; }

    /// <summary>
    /// Serialized SearchSortOptions as JSON
    /// </summary>
    public string? SortOptionsJson { get; set; }

    /// <summary>
    /// When the search was saved
    /// </summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>
    /// When the search was last used
    /// </summary>
    public DateTime? LastUsedAt { get; set; }

    /// <summary>
    /// Number of times this search has been used
    /// </summary>
    public int UseCount { get; set; }

    /// <summary>
    /// Whether to show this search in quick access/favorites
    /// </summary>
    public bool IsFavorite { get; set; }

    /// <summary>
    /// Optional icon or color for visual identification
    /// </summary>
    public string? Icon { get; set; }
}