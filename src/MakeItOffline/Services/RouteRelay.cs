using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The SOCKS gateway yt-dlp gets while it reads a list through the VPN. It hands every connection on to the gateway of
/// the current route. When that one fails or goes silent, it asks for another route and hands the next connections to
/// it, so that yt-dlp asks for the same page again instead of starting the list over: a page of a YouTube list can only
/// be reached through all pages before it. It never connects to anything but the gateways it is given.
/// </summary>
internal sealed class RouteRelay : IAsyncDisposable
{
    /// <summary>How long the gateway may take to connect to the site.</summary>
    internal TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>How long a request may stay without any answer before the route counts as silent.</summary>
    internal TimeSpan SilenceTimeout { get; init; } = TimeSpan.FromSeconds(VpnRoutes.ProxiedSocketTimeoutSeconds);

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop;
    private readonly SemaphoreSlim _moving = new(1, 1);
    private readonly ConcurrentDictionary<Task, bool> _connections = new();
    private readonly Func<bool, CancellationToken, Task<Uri?>> _move;
    private readonly ILoggerService _logger;
    private readonly Task _accepting;

    /// <summary>The gateway in use and how many moves led to it; no gateway once no route is left.</summary>
    private volatile Hop _hop;
    private volatile bool _answered;
    private int _disposed;

    private sealed record Hop(Uri? Gateway, int Number);

    /// <param name="gateway">The gateway of the first route.</param>
    /// <param name="move">
    /// Leaves the current route and gives the gateway of the next one, or null when none is left. It is told whether
    /// anything was read since the last move.
    /// </param>
    public RouteRelay(Uri gateway, Func<bool, CancellationToken, Task<Uri?>> move, ILoggerService logger, CancellationToken cancellationToken)
    {
        _hop = new Hop(gateway, 0);
        _move = move;
        _logger = logger;
        _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _listener.Start();
        Endpoint = $"socks5h://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
        _accepting = AcceptAsync();
    }

    /// <summary>The address for yt-dlp's --proxy.</summary>
    public string Endpoint { get; }

    /// <summary>How often the route was changed.</summary>
    public int Moves => _hop.Number;

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                var serving = ServeAsync(client);
                _connections[serving] = true;
                _ = serving.ContinueWith(done => _connections.TryRemove(done, out _), TaskScheduler.Default);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            if (!_stop.IsCancellationRequested)
                _logger.LogWarning("The relay of a check stopped taking connections: {Reason}", ex.Message);
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        try
        {
            client.NoDelay = true;
            var down = client.GetStream();
            var request = await ReadRequestAsync(down, _stop.Token);
            if (request == null)
                return;

            var (gateway, reply, hop) = await ConnectAsync(request);
            using (gateway)
            {
                await down.WriteAsync(reply, _stop.Token);
                if (gateway != null)
                    await PumpAsync(down, gateway.GetStream(), hop);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // yt-dlp closed the connection, or the check ended
            _logger.LogDebug("A relayed connection ended: {Reason}", ex.Message);
        }
    }

    /// <summary>Reads the greeting and the request; the request is handed on as it came. Null for anything else.</summary>
    private static async Task<byte[]?> ReadRequestAsync(NetworkStream down, CancellationToken cancellationToken)
    {
        var greeting = new byte[2];
        await down.ReadExactlyAsync(greeting, cancellationToken);
        if (greeting[0] != 5)
            return null;
        await down.ReadExactlyAsync(new byte[greeting[1]], cancellationToken);
        await down.WriteAsync(new byte[] { 5, 0 }, cancellationToken);
        return await ReadAddressedAsync(down, cancellationToken);
    }

    /// <summary>A SOCKS5 request or reply: four bytes, an address of the kind the fourth one names, and a port.</summary>
    private static async Task<byte[]?> ReadAddressedAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var head = new byte[5];
        await stream.ReadExactlyAsync(head, cancellationToken);
        var rest = head[3] switch { 1 => 5, 4 => 17, 3 => head[4] + 2, _ => 0 };
        if (head[0] != 5 || rest == 0)
            return null;
        var all = new byte[head.Length + rest];
        head.CopyTo(all, 0);
        await stream.ReadExactlyAsync(all.AsMemory(head.Length), cancellationToken);
        return all;
    }

    /// <summary>
    /// Connects through the current route: a second time when it fails, as one lost packet is enough for that, then
    /// through the next routes until one connects or none is left.
    /// </summary>
    private async Task<(TcpClient? Gateway, byte[] Reply, Hop Hop)> ConnectAsync(byte[] request)
    {
        while (true)
        {
            var hop = _hop;
            if (hop.Gateway == null)
                return (null, [5, 4, 0, 1, 0, 0, 0, 0, 0, 0], hop);
            for (var attempt = 0; attempt < 2 && ReferenceEquals(hop, _hop); attempt++)
            {
                if (await TryConnectAsync(hop.Gateway, request) is var (gateway, reply))
                    return (gateway, reply, hop);
            }

            await MoveAsync(hop, "could not connect");
        }
    }

    private async Task<(TcpClient Gateway, byte[] Reply)?> TryConnectAsync(Uri address, byte[] request)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(ConnectTimeout);
        var gateway = new TcpClient(address.HostNameType == UriHostNameType.IPv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork)
        {
            NoDelay = true
        };
        var connected = false;
        try
        {
            await gateway.ConnectAsync(IPAddress.Parse(address.DnsSafeHost), address.Port, timeout.Token);
            var up = gateway.GetStream();
            await up.WriteAsync(new byte[] { 5, 1, 0 }, timeout.Token);
            var method = new byte[2];
            await up.ReadExactlyAsync(method, timeout.Token);
            if (method[0] != 5 || method[1] != 0)
                return null;
            await up.WriteAsync(request, timeout.Token);
            var reply = await ReadAddressedAsync(up, timeout.Token);
            if (reply == null || reply[1] != 0)
                return null;
            connected = true;
            return (gateway, reply);
        }
        catch (Exception ex) when (ex is IOException or SocketException || ex is OperationCanceledException && !_stop.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            if (!connected)
                gateway.Dispose();
        }
    }

    /// <summary>
    /// Passes data both ways until a side closes or both are quiet for too long. A request without any answer means the
    /// route is dead, and it is left. Quiet after an answer began can be a page cut off in the middle or yt-dlp not
    /// needing the connection: it is only closed, and a new connection shows whether the route still works.
    /// </summary>
    private async Task PumpAsync(NetworkStream down, NetworkStream up, Hop hop)
    {
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        // When the oldest request without an answer was sent; 0 while nothing is waited for
        long waitingSince = 0;
        var lastAnswer = Environment.TickCount64;

        var requests = CopyAsync(down, up, () => Interlocked.CompareExchange(ref waitingSince, Environment.TickCount64, 0), ended.Token);
        var answers = CopyAsync(up, down, () =>
        {
            Interlocked.Exchange(ref lastAnswer, Environment.TickCount64);
            Interlocked.Exchange(ref waitingSince, 0);
            _answered = true;
        }, ended.Token);
        var silence = WatchAsync();

        var first = await Task.WhenAny(requests, answers, silence);
        var silent = first == silence && await silence;
        await ended.CancelAsync();
        // Closing first tells yt-dlp to ask again; its new connection waits for the move
        down.Close();
        up.Close();
        if (silent)
            await MoveAsync(hop, "stopped answering");
        await Task.WhenAll(requests, answers, silence);

        async Task<bool> WatchAsync()
        {
            var step = TimeSpan.FromMilliseconds(Math.Clamp(SilenceTimeout.TotalMilliseconds / 10, 10, 1000));
            try
            {
                while (true)
                {
                    await Task.Delay(step, ended.Token);
                    var since = Interlocked.Read(ref waitingSince);
                    var quietSince = since != 0 ? since : Interlocked.Read(ref lastAnswer);
                    if (Environment.TickCount64 - quietSince >= SilenceTimeout.TotalMilliseconds)
                        return since != 0;
                }
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }
    }

    private static async Task CopyAsync(NetworkStream from, NetworkStream to, Action passed, CancellationToken cancellationToken)
    {
        var buffer = new byte[32 * 1024];
        try
        {
            int read;
            while ((read = await from.ReadAsync(buffer, cancellationToken)) > 0)
            {
                passed();
                await to.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // Either side closed; the other one is closed after it
        }
    }

    /// <summary>Leaves the route a connection failed on, once however many connections failed on it.</summary>
    private async Task MoveAsync(Hop failed, string reason)
    {
        await _moving.WaitAsync(_stop.Token);
        try
        {
            if (!ReferenceEquals(_hop, failed))
                return;
            var answered = _answered;
            _answered = false;
            _logger.LogInformation("A check leaves its route: Reason={Reason}, Moves={Moves}, Answered={Answered}", reason, failed.Number, answered);
            _hop = new Hop(await _move(answered, _stop.Token), failed.Number + 1);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "A check could not move to another route");
            _hop = new Hop(null, failed.Number + 1);
        }
        finally
        {
            _moving.Release();
        }
    }

    /// <summary>Ends all connections, and waits for a move still going on: the route belongs to the caller again.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        await _stop.CancelAsync();
        _listener.Stop();
        await _accepting;
        foreach (var connection in _connections.Keys)
            await connection;
        _stop.Dispose();
        _moving.Dispose();
    }
}
