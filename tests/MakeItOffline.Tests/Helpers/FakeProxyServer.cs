using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace MakeItOffline.Tests.Helpers;

/// <summary>
/// A proxy on this computer that asks for the login user / p@ss, for tests of web requests. It answers for every site
/// itself and contacts none.
/// </summary>
internal sealed class FakeProxyServer : IDisposable
{
    public const string Login = "user:p%40ss";
    public const string Body = "through the proxy";
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    public FakeProxyServer()
    {
        _listener.Start();
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                    _ = ServeAsync(await _listener.AcceptTcpClientAsync());
            }
            catch (Exception ex) when (ex is ObjectDisposedException or SocketException or InvalidOperationException)
            {
                // Stopped
            }
        });
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>What each accepted request asked for: "http http://site/x" or "socks5 site".</summary>
    public ConcurrentQueue<string> Requests { get; } = new();

    /// <summary>The first byte of each connection.</summary>
    public ConcurrentQueue<int> FirstBytes { get; } = new();

    public void Dispose() => _listener.Stop();

    private async Task ServeAsync(TcpClient client)
    {
        try
        {
            using (client)
            {
                var stream = client.GetStream();
                var first = await ReadByteAsync(stream);
                FirstBytes.Enqueue(first);
                if (first == 5)
                    await ServeSocksAsync(stream);
                else if (first is >= 'A' and <= 'Z')
                    await ServeHttpAsync(stream, (char)first);
            }
        }
        catch (IOException)
        {
            // The other side closed the connection
        }
    }

    private async Task ServeHttpAsync(NetworkStream stream, char first)
    {
        var expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("user:p@ss"));
        var start = first.ToString();
        while (await ReadHeadAsync(stream) is { Length: > 0 } head)
        {
            head = start + head;
            start = string.Empty;
            if (head.Contains($"Proxy-Authorization: {expected}", StringComparison.OrdinalIgnoreCase))
            {
                Requests.Enqueue($"http {head.Split(' ')[1]}");
                await AnswerAsync(stream, "200 OK", Body);
            }
            else
            {
                await AnswerAsync(stream, "407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"test\"", string.Empty);
            }
        }
    }

    private async Task ServeSocksAsync(NetworkStream stream)
    {
        var methods = await ReadAsync(stream, await ReadByteAsync(stream));
        if (Array.IndexOf(methods, (byte)2) < 0)
        {
            await stream.WriteAsync(new byte[] { 5, 0xFF });
            return;
        }

        await stream.WriteAsync(new byte[] { 5, 2 });
        await ReadByteAsync(stream);
        var user = Encoding.UTF8.GetString(await ReadAsync(stream, await ReadByteAsync(stream)));
        var password = Encoding.UTF8.GetString(await ReadAsync(stream, await ReadByteAsync(stream)));
        var right = user == "user" && password == "p@ss";
        await stream.WriteAsync(new byte[] { 1, (byte)(right ? 0 : 1) });
        if (!right)
            return;

        var request = await ReadAsync(stream, 4);
        // 3 is a name: the proxy looks it up, not this computer
        var host = request[3] == 3 ? Encoding.ASCII.GetString(await ReadAsync(stream, await ReadByteAsync(stream))) : "(an address)";
        await ReadAsync(stream, 2);
        await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 0, 0, 0, 0, 0, 0 });
        await ReadHeadAsync(stream);
        Requests.Enqueue($"socks5 {host}");
        await AnswerAsync(stream, "200 OK", Body);
    }

    private static Task AnswerAsync(NetworkStream stream, string status, string body) => stream.WriteAsync(Encoding.ASCII.GetBytes(
        $"HTTP/1.1 {status}\r\nContent-Type: image/jpeg\r\nContent-Length: {body.Length}\r\n\r\n{body}")).AsTask();

    private static async Task<string> ReadHeadAsync(NetworkStream stream)
    {
        var text = new StringBuilder();
        var one = new byte[1];
        while (!text.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            if (await stream.ReadAsync(one) == 0)
                return string.Empty;
            text.Append((char)one[0]);
        }

        return text.ToString();
    }

    private static async Task<int> ReadByteAsync(NetworkStream stream) => (await ReadAsync(stream, 1))[0];

    private static async Task<byte[]> ReadAsync(NetworkStream stream, int count)
    {
        var bytes = new byte[count];
        await stream.ReadExactlyAsync(bytes);
        return bytes;
    }
}
