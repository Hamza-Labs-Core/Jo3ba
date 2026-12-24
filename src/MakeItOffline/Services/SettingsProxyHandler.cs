using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Sends the app's own web requests, such as for pictures, the way <see cref="SettingsProxy"/> sends yt-dlp's: through the
/// proxy of Settings → Network, or the next one of the list. It looks at Settings for each request. A list without a
/// usable proxy fails the request; it never goes out directly.
/// </summary>
internal sealed class SettingsProxyHandler : HttpMessageHandler
{
    private readonly Func<AppSettings> _settings;
    private readonly Func<ProxyRotator> _rotator;
    private readonly Func<Uri?, HttpMessageHandler> _createHandler;
    private readonly ConcurrentDictionary<string, Lazy<HttpMessageInvoker>> _clients = new(StringComparer.Ordinal);
    private readonly ILoggerService _logger = LoggerService.ForContext<SettingsProxyHandler>();

    /// <param name="createHandler">Makes the web client for a proxy address, or for null a direct one.</param>
    public SettingsProxyHandler(Func<AppSettings> settings, Func<ProxyRotator> rotator, Func<Uri?, HttpMessageHandler>? createHandler = null)
    {
        _settings = settings;
        _rotator = rotator;
        _createHandler = createHandler ?? (proxy => CreateHandler(proxy));
    }

    /// <summary>
    /// A web client that uses <paramref name="proxy"/>, with the login in its address; a direct one for null. .NET knows
    /// http, https, socks4, socks4a and socks5, which are all the kinds yt-dlp knows but socks5h
    /// (<see cref="SettingsProxy.WebAddress"/>).
    /// </summary>
    public static SocketsHttpHandler CreateHandler(Uri? proxy, bool followRedirects = true)
    {
        var handler = new SocketsHttpHandler { AllowAutoRedirect = followRedirects, PooledConnectionLifetime = TimeSpan.FromMinutes(15) };
        if (proxy == null)
            return handler;

        // WebProxy does not read the login in an address
        var web = new WebProxy(new UriBuilder(proxy) { UserName = string.Empty, Password = string.Empty }.Uri);
        if (proxy.UserInfo is { Length: > 0 } login)
        {
            var colon = login.IndexOf(':');
            web.Credentials = new NetworkCredential(
                Uri.UnescapeDataString(colon < 0 ? login : login[..colon]),
                colon < 0 ? string.Empty : Uri.UnescapeDataString(login[(colon + 1)..]));
        }

        handler.Proxy = web;
        handler.UseProxy = true;
        return handler;
    }

    /// <summary>Loads the web pictures the windows show through <paramref name="handler"/>.</summary>
    public static void UseForWindows(SettingsProxyHandler handler) => AsyncImageLoader.ImageLoader.AsyncImageLoader =
        new AsyncImageLoader.Loaders.RamCachedWebImageLoader(new HttpClient(handler), disposeHttpClient: true);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Uri? proxy;
        try
        {
            proxy = SettingsProxy.WebAddress(SettingsProxy.AddressForFetch(_settings(), _rotator(), null, _logger));
        }
        catch (InvalidOperationException ex)
        {
            return Task.FromException<HttpResponseMessage>(new HttpRequestException(ex.Message, ex));
        }

        return _clients.GetOrAdd(proxy?.AbsoluteUri ?? string.Empty,
                _ => new Lazy<HttpMessageInvoker>(() => new HttpMessageInvoker(_createHandler(proxy))))
            .Value.SendAsync(request, cancellationToken);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var client in _clients.Values)
                client.Value.Dispose();
        }

        base.Dispose(disposing);
    }
}
