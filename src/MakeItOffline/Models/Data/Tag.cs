using System;
using System.Collections.Generic;

namespace MakeItOffline.Avalonia.Models.Data;

/// <summary>
/// Entity for categorizing and organizing videos
/// </summary>
public class Tag : ShownItem
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public string? Color { get; set; }
    public DateTime CreatedAt { get; set; }

    // Relationships
    public ICollection<Video> Videos { get; set; } = new List<Video>();
}
