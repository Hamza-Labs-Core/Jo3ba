using System;

namespace MakeItOffline.Avalonia.Models;

/// <param name="DownloadFolder">
/// The database's own download folder, used once it is opened. Null for the open database, whose folder is the one in
/// Settings, and for a database that has not been given a folder.
/// </param>
public sealed record DatabaseProfile(string Id, string Name, string DatabasePath,
    DateTime CreatedAtUtc, DateTime LastUsedAtUtc, string? DownloadFolder = null);
