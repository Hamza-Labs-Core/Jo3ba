namespace MakeItOffline.Avalonia.Models.Data;

/// <summary>
/// What one stream does when it starts and ends, chosen for that stream. Null follows Settings → Subscriptions →
/// Livestreams.
/// </summary>
public sealed record LivestreamActions(bool? Notify, bool? Alarm, bool? OpenInBrowser, bool? Record, bool? DownloadWhenEnded)
{
    /// <summary>Everything follows the settings.</summary>
    public static readonly LivestreamActions Default = new(null, null, null, null, null);

    /// <summary>Nothing happens on its own.</summary>
    public static readonly LivestreamActions Off = new(false, false, false, false, false);
}
