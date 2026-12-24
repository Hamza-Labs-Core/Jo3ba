using System;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// ViewModel for a single collection
/// Wraps the Collection entity with observable properties for UI binding
/// </summary>
public partial class CollectionViewModel : ViewModelBase
{
    private readonly Collection _collection;

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private string? _description;

    [ObservableProperty]
    private string? _color;

    [ObservableProperty]
    private int _videoCount;

    [ObservableProperty]
    private bool _isSelected;

    public int Id => _collection.Id;
    public DateTime CreatedAt => _collection.CreatedAt;
    public DateTime? UpdatedAt => _collection.UpdatedAt;

    public CollectionViewModel(Collection collection)
    {
        _collection = collection ?? throw new ArgumentNullException(nameof(collection));
        _name = collection.Name;
        _description = collection.Description;
        _color = collection.Color;
        _videoCount = collection.Videos?.Count ?? 0;
    }

    /// <summary>
    /// Update collection data from model
    /// </summary>
    public void UpdateFromModel(Collection collection)
    {
        if (collection == null)
        {
            throw new ArgumentNullException(nameof(collection));
        }

        if (collection.Id != _collection.Id)
        {
            throw new ArgumentException($"Cannot update from a different collection. Expected ID {_collection.Id}, got {collection.Id}");
        }

        Name = collection.Name;
        Description = collection.Description;
        Color = collection.Color;
        VideoCount = collection.Videos?.Count ?? 0;
    }

    /// <summary>
    /// Convert ViewModel back to Model
    /// </summary>
    public Collection ToModel()
    {
        _collection.Name = Name;
        _collection.Description = Description;
        _collection.Color = Color;

        return _collection;
    }

    /// <summary>
    /// Get display text for the collection (name with optional video count)
    /// </summary>
    public string GetDisplayText(bool includeCount = true)
    {
        if (includeCount && VideoCount > 0)
        {
            return $"{Name} ({VideoCount})";
        }

        return Name;
    }

    /// <summary>
    /// Get the color value or default color if not set
    /// </summary>
    public string GetColorOrDefault()
    {
        return Color ?? "#64748B"; // Default slate-500 color
    }

    /// <summary>
    /// Get display text for when the collection was last updated
    /// </summary>
    public string GetLastUpdatedText()
    {
        var referenceDate = UpdatedAt ?? CreatedAt;
        var timeSpan = DateTime.UtcNow - referenceDate;

        if (timeSpan.TotalMinutes < 1)
            return Loc.T("Collection.JustNow");
        if (timeSpan.TotalMinutes < 60)
            return Loc.F("Collection.MinutesAgo", (int)timeSpan.TotalMinutes);
        if (timeSpan.TotalHours < 24)
            return Loc.F("Collection.HoursAgo", (int)timeSpan.TotalHours);
        if (timeSpan.TotalDays < 7)
            return Loc.F("Collection.DaysAgo", (int)timeSpan.TotalDays);
        if (timeSpan.TotalDays < 30)
            return Loc.F("Collection.WeeksAgo", (int)(timeSpan.TotalDays / 7));
        if (timeSpan.TotalDays < 365)
            return Loc.F("Collection.MonthsAgo", (int)(timeSpan.TotalDays / 30));

        return Loc.F("Collection.YearsAgo", (int)(timeSpan.TotalDays / 365));
    }
}
