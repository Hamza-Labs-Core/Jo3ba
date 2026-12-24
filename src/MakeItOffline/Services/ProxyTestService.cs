using System;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service for testing proxy connections and retrieving public IP information
/// </summary>
public class ProxyTestService : IProxyTestService
{
    private readonly ILoggerService _logger;
    private readonly HttpClient _httpClient;
    private readonly bool _useInjectedClient;
    private const string IpCheckUrl = "https://api.ipify.org";
    private const int TimeoutSeconds = 10;

    public ProxyTestService(ILoggerService logger)
    {
        _logger = logger;
        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(TimeoutSeconds)
        };
        _useInjectedClient = false;
    }

    /// <summary>The proxy's address for .NET, which knows socks5 (it resolves names at the proxy too), not yt-dlp's socks5h.</summary>
    internal static Uri ProxyAddress(ProxySettings settings)
    {
        var address = new Uri(settings.GetProxyUrl()!);
        return address.Scheme == "socks5h" ? new UriBuilder(address) { Scheme = "socks5" }.Uri : address;
    }

    /// <summary>
    /// Constructor for testing with custom HttpClient
    /// When useInjectedClientForProxy is true, uses the injected client for proxy testing too
    /// </summary>
    internal ProxyTestService(ILoggerService logger, HttpClient httpClient, bool useInjectedClientForProxy = true)
    {
        _logger = logger;
        _httpClient = httpClient;
        _useInjectedClient = useInjectedClientForProxy;
    }

    /// <summary>
    /// Test proxy connection by attempting to connect through the proxy
    /// </summary>
    public async Task<ProxyTestResult> TestProxyConnectionAsync(
        ProxySettings settings,
        CancellationToken cancellationToken = default)
    {
        if (settings == null)
        {
            throw new ArgumentNullException(nameof(settings));
        }

        _logger.LogInformation("Testing proxy connection: {ProxyType}://{Host}:{Port}",
            settings.ProxyType, settings.Host, settings.Port);

        // Check if proxy is enabled
        if (!settings.IsEnabled)
        {
            _logger.LogWarning("Cannot test proxy: Proxy is not enabled");
            return new ProxyTestResult
            {
                IsSuccess = false,
                ErrorMessage = "Proxy is not enabled"
            };
        }

        // Validate settings
        var validationResult = settings.Validate();
        if (!validationResult.IsValid)
        {
            _logger.LogWarning("Cannot test proxy: Proxy settings are invalid: {Errors}",
                string.Join(", ", validationResult.Errors));
            return new ProxyTestResult
            {
                IsSuccess = false,
                ErrorMessage = $"Proxy settings are invalid: {string.Join(", ", validationResult.Errors)}"
            };
        }

        var stopwatch = Stopwatch.StartNew();

        try
        {
            HttpResponseMessage response;

            if (_useInjectedClient)
            {
                // Use injected client for testing
                _logger.LogDebug("Using injected HttpClient for proxy testing");
                response = await _httpClient.GetAsync(IpCheckUrl, cancellationToken);
            }
            else
            {
                // Create HTTP client with proxy configuration
                var proxyUri = ProxyAddress(settings);
                var webProxy = new WebProxy(proxyUri);

                // Configure proxy authentication if credentials are provided
                if (!string.IsNullOrWhiteSpace(settings.Username))
                {
                    webProxy.Credentials = new NetworkCredential(
                        settings.Username,
                        settings.Password ?? string.Empty);
                }

                var httpClientHandler = new HttpClientHandler
                {
                    Proxy = webProxy,
                    UseProxy = true
                };

                using var proxyHttpClient = new HttpClient(httpClientHandler)
                {
                    Timeout = TimeSpan.FromSeconds(TimeoutSeconds)
                };

                // Attempt to fetch public IP through the proxy
                _logger.LogDebug("Fetching public IP through proxy");
                response = await proxyHttpClient.GetAsync(IpCheckUrl, cancellationToken);
            }

            stopwatch.Stop();

            if (response.StatusCode == HttpStatusCode.ProxyAuthenticationRequired)
            {
                _logger.LogWarning("Proxy authentication required but credentials may be invalid");
                return new ProxyTestResult
                {
                    IsSuccess = false,
                    ErrorMessage = "Proxy authentication required. Check username and password.",
                    LatencyMs = stopwatch.ElapsedMilliseconds
                };
            }

            response.EnsureSuccessStatusCode();

            var publicIp = await response.Content.ReadAsStringAsync(cancellationToken);
            publicIp = publicIp.Trim();

            _logger.LogInformation("Proxy connection test successful: PublicIP={PublicIP}, Latency={LatencyMs}ms",
                publicIp, stopwatch.ElapsedMilliseconds);

            return new ProxyTestResult
            {
                IsSuccess = true,
                PublicIp = publicIp,
                LatencyMs = stopwatch.ElapsedMilliseconds
            };
        }
        catch (TaskCanceledException ex)
        {
            stopwatch.Stop();
            _logger.LogError(ex, "Proxy connection test timed out after {TimeoutSeconds}s",
                TimeoutSeconds);

            return new ProxyTestResult
            {
                IsSuccess = false,
                ErrorMessage = $"Connection timeout after {TimeoutSeconds} seconds",
                LatencyMs = stopwatch.ElapsedMilliseconds
            };
        }
        catch (HttpRequestException ex)
        {
            stopwatch.Stop();
            _logger.LogError(ex, "Proxy connection test failed: {ErrorMessage}",
                ex.Message);

            return new ProxyTestResult
            {
                IsSuccess = false,
                ErrorMessage = $"Connection failed: {ex.Message}",
                LatencyMs = stopwatch.ElapsedMilliseconds
            };
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger.LogError(ex, "Unexpected error during proxy connection test: {ErrorMessage}",
                ex.Message);

            return new ProxyTestResult
            {
                IsSuccess = false,
                ErrorMessage = $"Unexpected error: {ex.Message}",
                LatencyMs = stopwatch.ElapsedMilliseconds
            };
        }
    }

    /// <summary>
    /// Get the public IP address as seen by external services
    /// </summary>
    public async Task<string?> GetPublicIpAsync(
        ProxySettings? proxySettings = null,
        CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Fetching public IP address");

        try
        {
            HttpClient clientToUse;

            if (_useInjectedClient)
            {
                // Use injected client for testing
                clientToUse = _httpClient;
            }
            else if (proxySettings != null && proxySettings.IsEnabled)
            {
                // Use proxy
                var proxyUri = ProxyAddress(proxySettings);
                var webProxy = new WebProxy(proxyUri);

                if (!string.IsNullOrWhiteSpace(proxySettings.Username))
                {
                    webProxy.Credentials = new NetworkCredential(
                        proxySettings.Username,
                        proxySettings.Password ?? string.Empty);
                }

                var httpClientHandler = new HttpClientHandler
                {
                    Proxy = webProxy,
                    UseProxy = true
                };

                clientToUse = new HttpClient(httpClientHandler)
                {
                    Timeout = TimeSpan.FromSeconds(TimeoutSeconds)
                };
            }
            else
            {
                // Use default client (no proxy)
                clientToUse = _httpClient;
            }

            var response = await clientToUse.GetAsync(IpCheckUrl, cancellationToken);
            response.EnsureSuccessStatusCode();

            var publicIp = await response.Content.ReadAsStringAsync(cancellationToken);
            publicIp = publicIp.Trim();

            _logger.LogInformation("Public IP retrieved: {PublicIP}", publicIp);
            return publicIp;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to retrieve public IP: {ErrorMessage}", ex.Message);
            return null;
        }
    }
}
