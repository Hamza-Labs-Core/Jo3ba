using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MakeItOffline.Avalonia.Services.Proton;

/// <summary>
/// One Proton VPN server the account may connect to. Holds only public data.
/// </summary>
public sealed record ProtonServer(
    string Name,
    string ExitCountry,
    string City,
    string EntryIp,
    string PublicKey,
    int Tier,
    double Score,
    int Load);

/// <summary>
/// Result of reading a Proton account: the plan's connection limit, every eligible server, and
/// (when requested) the WireGuard private key of a newly registered certificate.
/// </summary>
public sealed record ProtonPoolExport(string? PrivateKey, int MaxConnections, IReadOnlyList<ProtonServer> Servers);

internal interface IProtonApiTransport
{
    Task<string> GetAsync(string path, CancellationToken cancellationToken);
    Task<string> PostAsync(string path, object body, CancellationToken cancellationToken);
}

internal static class ProtonWireGuardExporter
{
    internal const string DeviceName = "Make-It-Offline";

    // Logical server feature bits that need a different connection flow (1 = Secure Core, 2 = Tor).
    private const int UnsupportedFeatures = 1 | 2;

    /// <summary>
    /// Reads the account's plan and full server list. A single persistent certificate is registered
    /// only when <paramref name="createKey"/> is true: one WireGuard key authenticates on every server.
    /// </summary>
    internal static async Task<ProtonPoolExport> ExportPoolAsync(
        IProtonApiTransport transport,
        bool createKey,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var userJson = await transport.GetAsync("vpn/v2", cancellationToken);
        var (maxTier, maxConnections) = ReadPlan(userJson);
        progress?.Report("Reading Proton's server list...");
        var logicalsJson = await transport.GetAsync("vpn/v1/logicals?WithIpV6=1", cancellationToken);
        var servers = ReadServers(logicalsJson)
            .Where(server => server.Tier <= maxTier)
            .OrderBy(server => server.Score)
            .ThenBy(server => server.Load)
            .ToList();
        if (servers.Count == 0)
            throw new InvalidOperationException("Proton returned no WireGuard servers available on your plan.");

        string? privateKey = null;
        if (createKey)
        {
            progress?.Report("Creating the Jo3ba WireGuard key...");
            privateKey = await RegisterKeyAsync(transport, cancellationToken);
        }

        return new ProtonPoolExport(privateKey, maxConnections, servers);
    }

    /// <summary>
    /// Builds a WireGuard config for one server. Proton assigns every peer 10.2.0.2 and serves DNS on
    /// 10.2.0.1; any other source address is dropped by the server's cryptokey routing.
    /// </summary>
    internal static string BuildConfig(string privateKey, string serverName, string entryIp, string publicKey) => $"""
        [Interface]
        # Key for {DeviceName}
        PrivateKey = {privateKey}
        Address = 10.2.0.2/32
        DNS = 10.2.0.1

        [Peer]
        # {serverName}
        PublicKey = {publicKey}
        AllowedIPs = 0.0.0.0/0, ::/0
        Endpoint = {entryIp}:51820
        PersistentKeepalive = 25
        """;

    // DER header of a PKCS#8 Ed25519 private key; the 32-byte seed follows it.
    private static readonly byte[] Pkcs8Ed25519Prefix =
        Convert.FromHexString("302E020100300506032B657004220420");

    /// <summary>
    /// Converts Proton's Ed25519 private key to the WireGuard (X25519) private key. Proton sends the key as
    /// PKCS#8 (48 bytes: a 16-byte DER header, then the 32-byte seed); only the seed may be hashed.
    /// Hashing the whole blob yields a key the servers handshake with but never forward traffic for.
    /// </summary>
    internal static string ToX25519PrivateKey(string privateKey)
    {
        var bytes = Convert.FromBase64String(privateKey);
        var seed = bytes.Length switch
        {
            32 => bytes,
            48 when bytes.AsSpan(0, 16).SequenceEqual(Pkcs8Ed25519Prefix) => bytes[16..],
            _ => throw new InvalidOperationException(
                $"Proton returned a private key in an unexpected format ({bytes.Length} bytes).")
        };
        var hash = SHA512.HashData(seed);
        var key = hash[..32];
        key[0] &= 0xf8;
        key[31] &= 0x7f;
        key[31] |= 0x40;
        return Convert.ToBase64String(key);
    }

    private static async Task<string> RegisterKeyAsync(
        IProtonApiTransport transport,
        CancellationToken cancellationToken)
    {
        var keyJson = await transport.GetAsync("vpn/v1/certificate/key/EC", cancellationToken);
        using var keyDocument = JsonDocument.Parse(keyJson);
        var privateKey = Unarmor(keyDocument.RootElement.GetProperty("PrivateKey").GetString() ?? "");
        var publicKey = Unarmor(keyDocument.RootElement.GetProperty("PublicKey").GetString() ?? "");
        if (privateKey.Length == 0 || publicKey.Length == 0)
            throw new InvalidOperationException("Proton returned an empty WireGuard key pair.");

        await transport.PostAsync("vpn/v1/certificate", new
        {
            ClientPublicKey = publicKey,
            Mode = "persistent",
            DeviceName,
            // No peer server: like Proton's own apps, the key is meant for every server.
            Features = new Dictionary<string, object>
            {
                ["platform"] = "Windows"
            }
        }, cancellationToken);
        return ToX25519PrivateKey(privateKey);
    }

    private static (int MaxTier, int MaxConnections) ReadPlan(string json)
    {
        using var document = JsonDocument.Parse(json);
        var vpn = document.RootElement.GetProperty("VPN");
        var maxTier = vpn.TryGetProperty("MaxTier", out var tier) && tier.ValueKind == JsonValueKind.Number
            ? tier.GetInt32()
            : 0;
        var maxConnections = vpn.TryGetProperty("MaxConnect", out var connect) && connect.ValueKind == JsonValueKind.Number
            ? Math.Max(1, connect.GetInt32())
            : 1;
        return (maxTier, maxConnections);
    }

    private static IEnumerable<ProtonServer> ReadServers(string json)
    {
        using var document = JsonDocument.Parse(json);
        foreach (var logical in document.RootElement.GetProperty("LogicalServers").EnumerateArray())
        {
            var name = logical.GetProperty("Name").GetString();
            if (string.IsNullOrWhiteSpace(name))
                continue;
            var status = logical.TryGetProperty("Status", out var statusValue) ? statusValue.GetInt32() : 1;
            var features = logical.TryGetProperty("Features", out var featureValue) ? featureValue.GetInt32() : 0;
            if (status != 1 || (features & UnsupportedFeatures) != 0)
                continue;

            var selected = logical.TryGetProperty("Servers", out var instances) && instances.ValueKind == JsonValueKind.Array
                ? instances.EnumerateArray()
                    .Where(instance => !instance.TryGetProperty("Enabled", out var enabled) ||
                        enabled.ValueKind != JsonValueKind.False && (enabled.ValueKind != JsonValueKind.Number || enabled.GetInt32() != 0))
                    .Where(instance => instance.TryGetProperty("X25519PublicKey", out var key) && !string.IsNullOrWhiteSpace(key.GetString()))
                    .Select(instance => new
                    {
                        EntryIp = instance.TryGetProperty("EntryIP", out var ip) ? ip.GetString() : null,
                        PublicKey = instance.GetProperty("X25519PublicKey").GetString()!,
                        Load = instance.TryGetProperty("Load", out var load) && load.ValueKind == JsonValueKind.Number ? load.GetInt32() : int.MaxValue
                    })
                    .Where(instance => !string.IsNullOrWhiteSpace(instance.EntryIp))
                    .OrderBy(instance => instance.Load)
                    .FirstOrDefault()
                : null;
            if (selected == null)
                continue;

            yield return new ProtonServer(
                name,
                ReadString(logical, "ExitCountry"),
                ReadString(logical, "City"),
                selected.EntryIp!,
                selected.PublicKey,
                logical.GetProperty("Tier").GetInt32(),
                logical.TryGetProperty("Score", out var score) && score.ValueKind == JsonValueKind.Number ? score.GetDouble() : double.MaxValue,
                // Proton reports load per logical server; per-instance load is not always present.
                logical.TryGetProperty("Load", out var logicalLoad) && logicalLoad.ValueKind == JsonValueKind.Number
                    ? logicalLoad.GetInt32()
                    : selected.Load);
        }
    }

    private static string ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static string Unarmor(string key) => string.Concat(
        key.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith("---", StringComparison.Ordinal)));
}
