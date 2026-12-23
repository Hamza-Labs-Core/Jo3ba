namespace MakeItOffline.Avalonia.Models;

public sealed record PendingDownload(string Url, string? VpnRoute, int? ProfileId, DownloadPriority? Priority = null)
{
    /// <summary>What else was chosen for it, such as its custom download; null for nothing.</summary>
    public DownloadChoices? Choices { get; init; }
}
