namespace MakeItOffline.Avalonia.Models;

public sealed record PendingDownload(string Url, string? VpnRoute, int? ProfileId, DownloadPriority? Priority = null);
