using System;
using System.Collections.Generic;
using System.Linq;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Hands out the proxies of Settings → Network → proxy list in turn, like Tartube's dl_proxy_list: each new
/// download takes the next proxy. A proxy that was blocked, rate-limited or could not connect rests like a failed
/// VPN server (<see cref="VpnServerCooldown"/>): 10 minutes, then 30, then 2 hours. Rests are kept for this
/// session only. Thread-safe.
/// </summary>
public sealed class ProxyRotator
{
    private readonly VpnServerCooldown _cooldown;
    private readonly object _gate = new();
    private int _next;

    public ProxyRotator(Func<DateTime>? clock = null) => _cooldown = new VpnServerCooldown(clock);

    /// <summary>
    /// The next proxy of <paramref name="proxies"/> that is not resting and not in <paramref name="avoid"/>
    /// (the proxies this download already tried). Null when there is none.
    /// </summary>
    public string? Next(IReadOnlyList<string> proxies, IReadOnlyCollection<string>? avoid = null)
    {
        if (proxies.Count == 0)
            return null;

        lock (_gate)
        {
            for (var step = 0; step < proxies.Count; step++)
            {
                var index = (_next + step) % proxies.Count;
                var proxy = proxies[index];
                if (_cooldown.IsCooling(proxy) || avoid?.Contains(proxy, StringComparer.OrdinalIgnoreCase) == true)
                    continue;
                _next = (index + 1) % proxies.Count;
                return proxy;
            }

            return null;
        }
    }

    /// <summary>Lets <paramref name="proxy"/> rest after a block or a failed connection; returns for how long.</summary>
    public TimeSpan Rest(string proxy, string reason) => _cooldown.Add(proxy, reason);

    /// <summary>Whether <paramref name="proxy"/> is resting now.</summary>
    public bool IsResting(string proxy) => _cooldown.IsCooling(proxy);

    /// <summary>How many of <paramref name="proxies"/> are resting now.</summary>
    public int RestingCount(IEnumerable<string> proxies) => proxies.Count(_cooldown.IsCooling);

    /// <summary>Ends every rest, so all proxies can be used again.</summary>
    public void Clear() => _cooldown.Clear();
}
