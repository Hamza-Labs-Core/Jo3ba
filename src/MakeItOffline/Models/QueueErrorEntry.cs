using System;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// A failed download or failed background operation shown in Queue → Errors.
/// </summary>
public sealed record QueueErrorEntry(
    string Source,
    string Title,
    string Message,
    string? Url,
    DateTime Timestamp,
    Guid? DownloadQueueId) : ShownRecord
{
    public bool CanRetry => DownloadQueueId.HasValue;
    public string TimestampFormatted => Timestamp.ToLocalTime().ToString("HH:mm:ss");
}
