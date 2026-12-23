namespace MakeItOffline.Avalonia.Models;

public sealed record PendingDownload(string Url, string? VpnRoute, int? ProfileId, DownloadPriority? Priority = null)
{
    /// <summary>Set when its channel or playlist adds no videos to the library.</summary>
    public UnlistedSource? Unlisted { get; init; }
}
