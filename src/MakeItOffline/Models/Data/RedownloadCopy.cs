using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;
using System.Linq;
using System.Text.Json;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Models.Data;

/// <summary>
/// What a video had before the re-download that runs now, and where its files wait meanwhile. Written before a file is
/// moved and removed once the re-download is settled (<see cref="RedownloadKeeper"/>), so that a row found at start-up
/// means the app ended in between. Table added by SchemaRepair.
/// </summary>
public class RedownloadCopy
{
    public int Id { get; set; }

    /// <summary>The video. A plain number, not a link: its files are put back also when it left the library.</summary>
    public int VideoId { get; set; }
    public DateTime StartedUtc { get; set; }
    public DownloadStatus Status { get; set; }
    public string? FilePath { get; set; }
    public long? FileSizeBytes { get; set; }

    /// <summary>When the old copy was downloaded; a re-download that finished gives the video another time.</summary>
    public DateTime? DownloadedAt { get; set; }

    /// <summary>The library entry is back, but not every file was found: its drive may not be connected.</summary>
    public bool IsEntryBack { get; set; }

    /// <summary>The files set aside, as JSON.</summary>
    public string? Files { get; set; }

    /// <summary>
    /// Files yt-dlp made for this re-download that the library did not get, one per line: the app was paused or ended in
    /// between. The next download of the video takes them as its own.
    /// </summary>
    public string? UnsavedFiles { get; set; }

    /// <summary>The re-download is settled; the record is only kept for its <see cref="UnsavedFiles"/>.</summary>
    [NotMapped]
    public bool OnlyUnsaved => IsEntryBack && Files == null && UnsavedFiles != null;

    /// <summary><see cref="Files"/>; paths from before the data folders were renamed are mapped.</summary>
    [NotMapped]
    public IReadOnlyList<SetAsideFile> SetAside
    {
        get => string.IsNullOrEmpty(Files)
            ? []
            : JsonSerializer.Deserialize<List<SetAsideFile>>(Files)!
                .Select(f => new SetAsideFile(AppPaths.MapLegacy(f.From), AppPaths.MapLegacy(f.Aside), AppPaths.MapLegacy(f.BackAt)))
                .ToList();
        set => Files = value.Count == 0 ? null : JsonSerializer.Serialize(value);
    }
}

/// <summary>A file set aside for a re-download.</summary>
/// <param name="From">Where it was.</param>
/// <param name="Aside">Where it waits.</param>
/// <param name="BackAt">Where it goes back to when another file took its name meanwhile; null for <paramref name="From"/>.</param>
public sealed record SetAsideFile(string From, string Aside, string? BackAt = null);
