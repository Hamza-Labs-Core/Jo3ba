using CommunityToolkit.Mvvm.ComponentModel;

namespace MakeItOffline.Avalonia.Models;

/// <summary>Which internet protocol yt-dlp uses to reach sites.</summary>
public enum IpVersion
{
    /// <summary>Whatever the system picks (yt-dlp's default).</summary>
    Any,

    /// <summary>IPv4 only (<c>--force-ipv4</c>).</summary>
    IPv4,

    /// <summary>IPv6 only (<c>--force-ipv6</c>).</summary>
    IPv6
}

/// <summary>
/// Settings → Network → timeouts, retries and IP, like Tartube's socket_timeout, retries, extractor_retries,
/// source_address, force_ipv4 and force_ipv6. An empty value keeps yt-dlp's own default.
/// A download profile's extra arguments win over these (see <see cref="Services.NetworkArguments"/>).
/// </summary>
public partial class NetworkOptions : ObservableObject
{
    /// <summary>Lowest and highest wait for a silent connection, in seconds.</summary>
    public const int MinSocketTimeoutSeconds = 1;
    public const int MaxSocketTimeoutSeconds = 600;

    /// <summary>Highest number of retries.</summary>
    public const int MaxRetries = 100;

    /// <summary>Seconds a connection may stay silent before yt-dlp gives up on it (<c>--socket-timeout</c>).</summary>
    [ObservableProperty]
    private int? _socketTimeoutSeconds;

    /// <summary>How often yt-dlp retries a failed request for the video (<c>--retries</c>).</summary>
    [ObservableProperty]
    private int? _retries;

    /// <summary>How often yt-dlp retries a failed page or player request (<c>--extractor-retries</c>).</summary>
    [ObservableProperty]
    private int? _extractorRetries;

    /// <summary>The local IP address to connect from (<c>--source-address</c>). Empty lets the system choose.</summary>
    [ObservableProperty]
    private string _sourceAddress = string.Empty;

    /// <summary>IPv4 only, IPv6 only, or either. One value, so both can never be on.</summary>
    [ObservableProperty]
    private IpVersion _ipVersion = IpVersion.Any;
}
