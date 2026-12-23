using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Proxy type enumeration
/// </summary>
public enum ProxyType
{
    None,
    Http,
    Https,
    Socks4,
    Socks5,

    /// <summary>SOCKS4, with host names looked up by the proxy.</summary>
    Socks4a,

    /// <summary>SOCKS5, with host names looked up by the proxy.</summary>
    Socks5h
}

/// <summary>
/// Proxy configuration settings
/// </summary>
public class ProxySettings
{
    /// <summary>
    /// Type of proxy to use
    /// </summary>
    public ProxyType ProxyType { get; set; } = ProxyType.None;

    /// <summary>
    /// Proxy server host (domain or IP address)
    /// </summary>
    public string Host { get; set; } = string.Empty;

    /// <summary>
    /// Proxy server port
    /// </summary>
    public int Port { get; set; } = 0;

    /// <summary>
    /// Username for authenticated proxies (optional)
    /// </summary>
    public string? Username { get; set; }

    /// <summary>
    /// Password for authenticated proxies (optional)
    /// </summary>
    public string? Password { get; set; }

    /// <summary>
    /// Enable or disable proxy usage
    /// </summary>
    public bool IsEnabled { get; set; } = false;

    /// <summary>
    /// Bypass proxy for local addresses
    /// </summary>
    public bool BypassLocal { get; set; } = true;

    /// <summary>
    /// List of hosts/patterns to bypass proxy
    /// Examples: "localhost", "127.0.0.1", "*.local", "192.168.1.0/24"
    /// </summary>
    public List<string> NoProxyHosts { get; set; } = new List<string>();

    /// <summary>
    /// Rotate through <see cref="ProxyList"/> instead of using the one proxy above. Only while
    /// <see cref="IsEnabled"/> is on. Each new download takes the next proxy; a blocked proxy rests for a while.
    /// </summary>
    public bool UseList { get; set; }

    /// <summary>Proxy addresses, one per line, like socks5://user:pass@host:1080 (see <see cref="Models.ProxyList"/>).</summary>
    public string ProxyList { get; set; } = string.Empty;

    /// <summary>Whether downloads rotate through the proxy list.</summary>
    [JsonIgnore]
    public bool RotatesList => IsEnabled && UseList;

    /// <summary>Whether downloads use the one proxy of <see cref="Host"/> and <see cref="Port"/>.</summary>
    [JsonIgnore]
    public bool UsesSingleProxy => IsEnabled && !UseList;

    /// <summary>
    /// Validate proxy settings
    /// </summary>
    /// <returns>Validation result with errors if any</returns>
    public ProxyValidationResult Validate()
    {
        var errors = new List<string>();

        // If proxy is disabled, settings are valid
        if (!IsEnabled)
        {
            return new ProxyValidationResult { IsValid = true, Errors = errors };
        }

        // Validate proxy type
        if (ProxyType == ProxyType.None)
        {
            errors.Add("Proxy type must be specified when proxy is enabled");
        }

        // Validate host
        if (string.IsNullOrWhiteSpace(Host))
        {
            errors.Add("Host is required when proxy is enabled");
        }

        // Validate port
        if (Port < 1 || Port > 65535)
        {
            errors.Add("Port must be between 1 and 65535");
        }

        return new ProxyValidationResult
        {
            IsValid = errors.Count == 0,
            Errors = errors
        };
    }

    /// <summary>
    /// Get proxy URL formatted for yt-dlp
    /// Format: protocol://[user:pass@]host:port
    /// </summary>
    /// <returns>Formatted proxy URL or null if proxy is disabled</returns>
    public string? GetProxyUrl()
    {
        if (!IsEnabled || ProxyType == ProxyType.None)
        {
            return null;
        }

        var protocol = ProxyType switch
        {
            ProxyType.Http => "http",
            ProxyType.Https => "https",
            ProxyType.Socks4 => "socks4",
            ProxyType.Socks5 => "socks5",
            ProxyType.Socks4a => "socks4a",
            ProxyType.Socks5h => "socks5h",
            _ => null
        };

        if (protocol == null)
        {
            return null;
        }

        // Build credentials part if provided
        string? credentials = null;
        if (!string.IsNullOrWhiteSpace(Username))
        {
            var encodedUsername = Uri.EscapeDataString(Username);
            if (!string.IsNullOrWhiteSpace(Password))
            {
                var encodedPassword = Uri.EscapeDataString(Password);
                credentials = $"{encodedUsername}:{encodedPassword}";
            }
            else
            {
                credentials = encodedUsername;
            }
        }

        // Build full proxy URL
        if (credentials != null)
        {
            return $"{protocol}://{credentials}@{Host}:{Port}";
        }
        else
        {
            return $"{protocol}://{Host}:{Port}";
        }
    }

    /// <summary>
    /// Get a user-friendly description of proxy settings
    /// </summary>
    /// <returns>Description string</returns>
    public string GetDescription()
    {
        if (!IsEnabled)
        {
            return "Proxy disabled";
        }

        var proxyTypeName = ProxyType switch
        {
            ProxyType.Http => "HTTP",
            ProxyType.Https => "HTTPS",
            ProxyType.Socks4 => "SOCKS4",
            ProxyType.Socks5 => "SOCKS5",
            ProxyType.Socks4a => "SOCKS4A",
            ProxyType.Socks5h => "SOCKS5H",
            _ => "Unknown"
        };

        var authenticated = !string.IsNullOrWhiteSpace(Username) && !string.IsNullOrWhiteSpace(Password)
            ? " (authenticated)"
            : "";

        return $"{proxyTypeName} proxy: {Host}:{Port}{authenticated}";
    }

    /// <summary>
    /// Clone proxy settings
    /// </summary>
    /// <returns>Deep copy of proxy settings</returns>
    public ProxySettings Clone()
    {
        return new ProxySettings
        {
            ProxyType = ProxyType,
            Host = Host,
            Port = Port,
            Username = Username,
            Password = Password,
            IsEnabled = IsEnabled,
            BypassLocal = BypassLocal,
            NoProxyHosts = new List<string>(NoProxyHosts),
            UseList = UseList,
            ProxyList = ProxyList
        };
    }

    /// <summary>
    /// Build yt-dlp proxy options
    /// </summary>
    /// <returns>yt-dlp command line options for proxy configuration</returns>
    public List<string> ToYtDlpOptions()
    {
        var options = new List<string>();

        var proxyUrl = GetProxyUrl();
        if (proxyUrl != null)
        {
            options.Add("--proxy");
            options.Add(proxyUrl);
        }

        return options;
    }
}

/// <summary>
/// Proxy validation result
/// </summary>
public class ProxyValidationResult
{
    /// <summary>
    /// Whether the validation passed
    /// </summary>
    public bool IsValid { get; set; }

    /// <summary>
    /// List of validation errors
    /// </summary>
    public List<string> Errors { get; set; } = new List<string>();
}

/// <summary>
/// Proxy test result
/// </summary>
public class ProxyTestResult
{
    /// <summary>
    /// Whether the proxy connection test succeeded
    /// </summary>
    public bool IsSuccess { get; set; }

    /// <summary>
    /// Public IP address seen through the proxy (if successful)
    /// </summary>
    public string? PublicIp { get; set; }

    /// <summary>
    /// Connection latency in milliseconds
    /// </summary>
    public long LatencyMs { get; set; }

    /// <summary>
    /// Error message (if failed)
    /// </summary>
    public string? ErrorMessage { get; set; }
}
