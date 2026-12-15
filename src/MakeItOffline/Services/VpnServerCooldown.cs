using System;
using System.Collections.Generic;
using System.Linq;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Servers whose tunnel failed in this session, each kept out of use for a while: 10 minutes after the first
/// failure, 30 after the second, 2 hours after more. Not a block: outages are usually temporary, and the
/// list is gone when the app restarts. Thread-safe.
/// </summary>
public sealed class VpnServerCooldown
{
    private static readonly TimeSpan[] Durations =
        [TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2)];

    private readonly Func<DateTime> _clock;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public VpnServerCooldown(Func<DateTime>? clock = null) => _clock = clock ?? (() => DateTime.UtcNow);

    /// <summary>Puts <paramref name="server"/> on cooldown and returns for how long.</summary>
    public TimeSpan Add(string server, string reason)
    {
        lock (_entries)
        {
            var failures = _entries.TryGetValue(server, out var entry) ? entry.Failures + 1 : 1;
            var duration = Durations[Math.Min(failures, Durations.Length) - 1];
            _entries[server] = new Entry(_clock() + duration, failures, reason);
            return duration;
        }
    }

    public bool IsCooling(string server)
    {
        lock (_entries)
            return _entries.TryGetValue(server, out var entry) && entry.Until > _clock();
    }

    /// <summary>The servers still cooling down.</summary>
    public IReadOnlyList<string> Cooling()
    {
        var now = _clock();
        lock (_entries)
            return _entries.Where(pair => pair.Value.Until > now).Select(pair => pair.Key).ToList();
    }

    /// <summary>How many times <paramref name="server"/> failed in this session.</summary>
    public int Failures(string server)
    {
        lock (_entries)
            return _entries.TryGetValue(server, out var entry) ? entry.Failures : 0;
    }

    public void Clear()
    {
        lock (_entries)
            _entries.Clear();
    }

    private sealed record Entry(DateTime Until, int Failures, string Reason);
}
