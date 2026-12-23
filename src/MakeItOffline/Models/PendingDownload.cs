using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Models;

public sealed record PendingDownload(string Url, string? VpnRoute, int? ProfileId, DownloadPriority? Priority = null)
{
    /// <summary>Set when its channel or playlist adds no videos to the library.</summary>
    public UnlistedSource? Unlisted { get; init; }

    /// <summary>What else was chosen for it, such as its custom download; null for nothing.</summary>
    public DownloadChoices? Choices { get; init; }

    /// <summary>Its livestream status in the library; read for a custom download with filters.</summary>
    public VideoLiveStatus LiveStatus { get; init; }

    /// <summary>The custom download it was read for left it out before, and nothing changed since.</summary>
    public bool LeftOutBefore { get; init; }
}
