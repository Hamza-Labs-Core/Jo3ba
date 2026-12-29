using System;

namespace MakeItOffline.Avalonia.Models.Data;

/// <summary>
/// A video the user removed from the library together with its files: checks do not add or download it again. Adding
/// it by its address does, and forgets it here. Table added by SchemaRepair.
/// </summary>
public class DeletedVideo
{
    /// <summary>What all addresses of the video share (<see cref="Services.SubscriptionEntries.KeyOf"/>).</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>When it was removed, in UTC.</summary>
    public DateTime DeletedAt { get; set; }
}
