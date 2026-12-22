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

/// <summary>How yt-dlp gets around a site's country restriction (Tartube's geo_bypass, no_geo_bypass, geo_bypass_country).</summary>
public enum GeoBypassMode
{
    /// <summary>Nothing is added: yt-dlp's own default.</summary>
    Default,

    /// <summary>Always try to get around it (<c>--geo-bypass</c>).</summary>
    Always,

    /// <summary>Pretend to be in <see cref="NetworkOptions.GeoBypassCountry"/> (<c>--geo-bypass-country</c>).</summary>
    Country,

    /// <summary>Never try (<c>--no-geo-bypass</c>).</summary>
    Never,

    /// <summary>Pretend to have an address of <see cref="NetworkOptions.GeoBypassIpBlock"/> (<c>--geo-bypass-ip-block</c>).</summary>
    IpBlock
}

/// <summary>
/// Settings → Network → timeouts, retries and IP, like Tartube's socket_timeout, retries, extractor_retries,
/// source_address, force_ipv4 and force_ipv6, and the site options geo_bypass, geo_bypass_country, geo_bypass_ip_block,
/// geo_verification_proxy, user_agent, referer, no_check_certificate and prefer_insecure.
/// An empty value keeps yt-dlp's own default.
/// A download profile's own timeout, retries, source address and IP version, and its extra arguments, win over these (see <see cref="Services.NetworkArguments"/>).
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

    /// <summary>The longest user agent allowed, in characters.</summary>
    public const int MaxUserAgentLength = 500;

    /// <summary>How yt-dlp gets around a site's country restriction.</summary>
    [ObservableProperty]
    private GeoBypassMode _geoBypass = GeoBypassMode.Default;

    /// <summary>The two-letter country code (ISO 3166-1, like "US") used with <see cref="GeoBypassMode.Country"/>.</summary>
    [ObservableProperty]
    private string _geoBypassCountry = string.Empty;

    /// <summary>The IPv4 block, like "192.0.2.0/24", used with <see cref="GeoBypassMode.IpBlock"/>.</summary>
    [ObservableProperty]
    private string _geoBypassIpBlock = string.Empty;

    /// <summary>
    /// A proxy used only to prove the country to sites that check it (<c>--geo-verification-proxy</c>); the video itself
    /// does not go through it. Empty uses none. It can hold a password: kept out of logs and settings exports.
    /// </summary>
    [ObservableProperty]
    private string _geoVerificationProxy = string.Empty;

    /// <summary>The user agent yt-dlp sends to sites (<c>--user-agent</c>). Empty keeps yt-dlp's own.</summary>
    [ObservableProperty]
    private string _userAgent = string.Empty;

    /// <summary>The longest referer allowed, in characters.</summary>
    public const int MaxRefererLength = 2000;

    /// <summary>
    /// The web page yt-dlp says it came from (<c>--referer</c>), for sites that only play a video embedded in their
    /// own pages. Empty sends none.
    /// </summary>
    [ObservableProperty]
    private string _referer = string.Empty;

    /// <summary>
    /// Don't check the sites' security certificates (<c>--no-check-certificates</c>), for a site whose certificate
    /// has expired or a network that inspects secure connections. Off by default: on, a fake site is not noticed.
    /// </summary>
    [ObservableProperty]
    private bool _skipCertificateChecks;

    /// <summary>
    /// Read video details over an unencrypted connection where the site has one (<c>--prefer-insecure</c>). Off by default.
    /// </summary>
    [ObservableProperty]
    private bool _preferInsecure;
}
