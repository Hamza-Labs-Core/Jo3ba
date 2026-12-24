using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Turns Settings → Network → timeouts, retries and IP into yt-dlp options.
/// <para>Who wins, from first to last:</para>
/// <list type="number">
/// <item>Through a VPN route, the route's own short limits (<see cref="VpnRoutes.ApplyFailFast"/>) replace the
/// timeout and retries, and the source address and IP version are left out: they would stop yt-dlp from reaching
/// the route's gateway on this computer.</item>
/// <item>A download profile's extra arguments: an option written there is not added again from Settings.</item>
/// <item>The profile's own timeout, retries, source address and IP version (<see cref="ForProfile"/>).</item>
/// <item>Settings → Network.</item>
/// <item>yt-dlp's own defaults, for every empty field.</item>
/// </list>
/// </summary>
public static class NetworkArguments
{
    private static readonly string[] SocketTimeoutFlags = ["--socket-timeout"];
    private static readonly string[] RetriesFlags = ["-R", "--retries"];
    private static readonly string[] ExtractorRetriesFlags = ["--extractor-retries"];
    private static readonly string[] SourceAddressFlags = ["--source-address"];
    private static readonly string[] IpVersionFlags = ["-4", "--force-ipv4", "-6", "--force-ipv6"];
    private static readonly string[] GeoBypassFlags = ["--geo-bypass", "--no-geo-bypass", "--geo-bypass-country", "--geo-bypass-ip-block", "--xff"];
    private static readonly string[] VerificationProxyFlags = ["--geo-verification-proxy", "--cn-verification-proxy"];
    private static readonly string[] PreferInsecureFlags = ["--prefer-insecure", "--prefer-unsecure"];
    private static readonly string[] UserAgentFlags = ["--user-agent"];
    private static readonly string[] RefererFlags = ["--referer"];
    private static readonly string[] CertificateFlags = ["--no-check-certificates", "--no-check-certificate", "--check-certificates"];

    /// <summary>
    /// The network options of a download with <paramref name="profile"/>: its own timeout, retries, source address and IP
    /// version where it has them, and everything else from <paramref name="network"/> (Settings).
    /// </summary>
    public static NetworkOptions ForProfile(NetworkOptions? network, DownloadProfile? profile)
    {
        network ??= new NetworkOptions();
        if (profile == null)
            return network;
        return new NetworkOptions
        {
            SocketTimeoutSeconds = profile.SocketTimeoutSeconds ?? network.SocketTimeoutSeconds,
            Retries = profile.Retries ?? network.Retries,
            ExtractorRetries = profile.ExtractorRetries ?? network.ExtractorRetries,
            SourceAddress = string.IsNullOrWhiteSpace(profile.SourceAddress) ? network.SourceAddress : profile.SourceAddress,
            IpVersion = profile.IpVersion ?? network.IpVersion,
            GeoBypass = network.GeoBypass,
            GeoBypassCountry = network.GeoBypassCountry,
            GeoBypassIpBlock = network.GeoBypassIpBlock,
            GeoVerificationProxy = network.GeoVerificationProxy,
            UserAgent = network.UserAgent,
            Referer = network.Referer,
            SkipCertificateChecks = network.SkipCertificateChecks,
            PreferInsecure = network.PreferInsecure
        };
    }

    /// <summary>What is wrong with the limits (timeout and retries), in plain words, or null.</summary>
    public static string? DescribeLimits(int? socketTimeout, int? retries, int? extractorRetries)
    {
        var limits = new List<string>();
        if (socketTimeout is int timeout && !IsValidSocketTimeout(timeout))
            limits.Add(Loc.F("SettingsValidator.ConnectionTimeoutRange", NetworkOptions.MinSocketTimeoutSeconds, NetworkOptions.MaxSocketTimeoutSeconds));
        if (retries is int count && !IsValidRetries(count))
            limits.Add(Loc.F("SettingsValidator.RetriesRange", NetworkOptions.MaxRetries));
        if (extractorRetries is int pageCount && !IsValidRetries(pageCount))
            limits.Add(Loc.F("SettingsValidator.PageRetriesRange", NetworkOptions.MaxRetries));
        return limits.Count == 0 ? null : string.Join(" ", limits);
    }

    /// <summary>
    /// Adds the options of <paramref name="network"/> that are set and that <paramref name="profileArguments"/>
    /// (a profile's extra arguments) does not set itself. Returns what was added, for the log.
    /// </summary>
    public static IReadOnlyList<string> Apply(OptionSet options, NetworkOptions? network, string? profileArguments = null)
    {
        var applied = new List<string>();
        if (network == null)
            return applied;

        var own = ProfileFlags(profileArguments);
        bool Free(string[] flags) => !flags.Any(own.Contains);

        if (network.SocketTimeoutSeconds is int timeout && IsValidSocketTimeout(timeout) && Free(SocketTimeoutFlags))
        {
            options.SocketTimeout = timeout;
            applied.Add($"--socket-timeout {timeout}");
        }

        if (network.Retries is int retries && IsValidRetries(retries) && Free(RetriesFlags))
        {
            options.Retries = retries;
            applied.Add($"--retries {retries}");
        }

        if (network.ExtractorRetries is int extractorRetries && IsValidRetries(extractorRetries) && Free(ExtractorRetriesFlags))
        {
            options.ExtractorRetries = extractorRetries;
            applied.Add($"--extractor-retries {extractorRetries}");
        }

        var address = network.SourceAddress?.Trim();
        if (!string.IsNullOrEmpty(address) && DescribeSourceAddressProblem(address) == null && Free(SourceAddressFlags))
        {
            options.SourceAddress = address;
            applied.Add($"--source-address {address}");
        }

        if (network.IpVersion != IpVersion.Any && Free(IpVersionFlags))
        {
            if (network.IpVersion == IpVersion.IPv4)
            {
                options.ForceIPv4 = true;
                applied.Add("--force-ipv4");
            }
            else
            {
                options.ForceIPv6 = true;
                applied.Add("--force-ipv6");
            }
        }

        applied.AddRange(ApplySiteAccess(options, network, own));
        return applied;
    }

    /// <summary>
    /// Adds the geo-restriction bypass, user agent, referer and certificate choice of <paramref name="network"/>, the
    /// options that also apply to checks of channels and playlists, unless <paramref name="profileArguments"/> sets
    /// them itself. Returns what was added, for the log.
    /// </summary>
    public static IReadOnlyList<string> ApplySiteAccess(OptionSet options, NetworkOptions? network, string? profileArguments = null) =>
        network == null ? [] : ApplySiteAccess(options, network, ProfileFlags(profileArguments));

    private static List<string> ApplySiteAccess(OptionSet options, NetworkOptions network, HashSet<string> own)
    {
        var applied = new List<string>();
        bool Free(string[] flags) => !flags.Any(own.Contains);

        if (Free(GeoBypassFlags))
        {
            switch (network.GeoBypass)
            {
                case GeoBypassMode.Always:
                    options.AddCustomOption("--geo-bypass", true);
                    applied.Add("--geo-bypass");
                    break;
                case GeoBypassMode.Never:
                    options.AddCustomOption("--no-geo-bypass", true);
                    applied.Add("--no-geo-bypass");
                    break;
                case GeoBypassMode.Country when NormalizeCountry(network.GeoBypassCountry) is { } country:
                    options.AddCustomOption("--geo-bypass-country", country);
                    applied.Add($"--geo-bypass-country {country}");
                    break;
                case GeoBypassMode.IpBlock when IsIpBlock(network.GeoBypassIpBlock):
                    var block = network.GeoBypassIpBlock.Trim();
                    options.AddCustomOption("--geo-bypass-ip-block", block);
                    applied.Add($"--geo-bypass-ip-block {block}");
                    break;
            }
        }

        var verificationProxy = network.GeoVerificationProxy?.Trim();
        if (!string.IsNullOrEmpty(verificationProxy) && DescribeVerificationProxyProblem(verificationProxy) == null && Free(VerificationProxyFlags))
        {
            options.GeoVerificationProxy = verificationProxy;
            applied.Add($"--geo-verification-proxy {ProxyList.Redact(verificationProxy)}");
        }

        var userAgent = network.UserAgent?.Trim();
        if (!string.IsNullOrEmpty(userAgent) && DescribeUserAgentProblem(userAgent) == null && Free(UserAgentFlags))
        {
            options.AddCustomOption("--user-agent", userAgent);
            // The whole user agent is long and adds nothing to the log
            applied.Add("--user-agent (set)");
        }

        var referer = network.Referer?.Trim();
        if (!string.IsNullOrEmpty(referer) && DescribeRefererProblem(referer) == null && Free(RefererFlags))
        {
            options.AddCustomOption("--referer", referer);
            // A page address can name the user's own pages; the log only says one is sent
            applied.Add("--referer (set)");
        }

        if (network.SkipCertificateChecks && Free(CertificateFlags))
        {
            options.AddCustomOption("--no-check-certificates", true);
            applied.Add("--no-check-certificates");
        }

        if (network.PreferInsecure && Free(PreferInsecureFlags))
        {
            options.AddCustomOption("--prefer-insecure", true);
            applied.Add("--prefer-insecure");
        }

        return applied;
    }

    /// <summary>What is wrong with a referer, in plain words, or null when it is fine or empty.</summary>
    public static string? DescribeRefererProblem(string? referer)
    {
        var text = referer?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        if (text.Length > NetworkOptions.MaxRefererLength)
            return Loc.F("SettingsValidator.RefererTooLong", NetworkOptions.MaxRefererLength);
        if (text.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)) ||
            !Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || string.IsNullOrEmpty(uri.Host))
            return Loc.T("SettingsValidator.RefererInvalid");
        return null;
    }

    /// <summary>The country code in capitals ("US"), or null when it is not two letters.</summary>
    public static string? NormalizeCountry(string? country)
    {
        var text = country?.Trim();
        return text is { Length: 2 } && text.All(c => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z'))
            ? text.ToUpperInvariant()
            : null;
    }

    /// <summary>What is wrong with the geo-restriction choice, in plain words, or null when it is fine.</summary>
    public static string? DescribeGeoBypassProblem(NetworkOptions network) =>
        network.GeoBypass == GeoBypassMode.Country && NormalizeCountry(network.GeoBypassCountry) == null
            ? Loc.T("SettingsValidator.GeoBypassCountryInvalid")
            : network.GeoBypass == GeoBypassMode.IpBlock && !IsIpBlock(network.GeoBypassIpBlock)
                ? Loc.T("SettingsValidator.GeoBypassIpBlockInvalid")
                : null;

    /// <summary>Whether the text is an IPv4 block in CIDR notation, like "192.0.2.0/24" (yt-dlp takes IPv4 only).</summary>
    public static bool IsIpBlock(string? block)
    {
        var parts = (block ?? string.Empty).Trim().Split('/');
        return parts.Length == 2 && parts[0].Count(c => c == '.') == 3 &&
               IPAddress.TryParse(parts[0], out var ip) && ip.AddressFamily == AddressFamily.InterNetwork &&
               parts[1].Length is 1 or 2 && parts[1].All(char.IsAsciiDigit) && int.Parse(parts[1]) <= 32;
    }

    /// <summary>What is wrong with the proxy for country checks, in plain words, or null when it is fine or empty.</summary>
    public static string? DescribeVerificationProxyProblem(string? proxy) =>
        string.IsNullOrWhiteSpace(proxy) ? null
        : proxy.Any(c => char.IsControl(c) || c == '"') ? Loc.T("ProxyList.NotAValidAddress")
        // The list puts "Line 3:" before these; here they are a sentence of their own
        : ProxyList.DescribeProblem(proxy) is { Length: > 0 } problem ? char.ToUpperInvariant(problem[0]) + problem[1..] : null;

    /// <summary>What is wrong with a user agent, in plain words, or null when it is fine or empty.</summary>
    public static string? DescribeUserAgentProblem(string? userAgent)
    {
        var text = userAgent?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        if (text.Length > NetworkOptions.MaxUserAgentLength)
            return Loc.F("SettingsValidator.UserAgentTooLong", NetworkOptions.MaxUserAgentLength);
        if (text.Any(char.IsControl))
            return Loc.T("SettingsValidator.UserAgentOneLine");
        return null;
    }

    /// <summary>
    /// Takes out the source address and IP version again, for a download through a VPN route: the route's
    /// gateway listens on this computer (127.0.0.1 or ::1), which a source address or the other IP version
    /// cannot reach. The proxy for country checks goes too: its requests would leave the computer outside the route.
    /// </summary>
    public static void ClearForLocalGateway(OptionSet options)
    {
        options.SourceAddress = null;
        options.ForceIPv4 = false;
        options.ForceIPv6 = false;
        options.GeoVerificationProxy = null;
    }

    public static bool IsValidSocketTimeout(int seconds) =>
        seconds is >= NetworkOptions.MinSocketTimeoutSeconds and <= NetworkOptions.MaxSocketTimeoutSeconds;

    public static bool IsValidRetries(int retries) => retries is >= 0 and <= NetworkOptions.MaxRetries;

    /// <summary>What is wrong with a source address, in plain words, or null when it is fine or empty.</summary>
    public static string? DescribeSourceAddressProblem(string? address)
    {
        var text = address?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        if (!IPAddress.TryParse(text, out var ip) || ip.AddressFamily is not (AddressFamily.InterNetwork or AddressFamily.InterNetworkV6) ||
            (ip.AddressFamily == AddressFamily.InterNetwork && text.Count(c => c == '.') != 3))
            return Loc.T("SettingsValidator.SourceAddressInvalid");
        return null;
    }

    /// <summary>What is wrong with the source address and IP version together, or null.</summary>
    public static string? DescribeMismatch(NetworkOptions network)
    {
        var text = network.SourceAddress?.Trim();
        if (string.IsNullOrEmpty(text) || network.IpVersion == IpVersion.Any || !IPAddress.TryParse(text, out var ip))
            return null;
        return (network.IpVersion, ip.AddressFamily) switch
        {
            (IpVersion.IPv4, AddressFamily.InterNetworkV6) => Loc.T("SettingsValidator.SourceAddressIsIPv6"),
            (IpVersion.IPv6, AddressFamily.InterNetwork) => Loc.T("SettingsValidator.SourceAddressIsIPv4"),
            _ => null
        };
    }

    /// <summary>The options a profile's extra arguments set, like "--retries" from "--retries=5".</summary>
    private static HashSet<string> ProfileFlags(string? profileArguments)
    {
        var flags = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(profileArguments))
            return flags;

        try
        {
            foreach (var (flag, _) in ProfileValidator.ParseArguments(profileArguments))
                flags.Add(flag.Split('=', 2)[0]);
        }
        catch (FormatException)
        {
            // Unusable extra arguments are not passed to yt-dlp (DownloadService logs why), so Settings apply
        }

        return flags;
    }
}
