using System;
using System.Collections.Generic;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// "Stop checking a channel after N known videos": the newest videos come first, so once a check has met N videos the
/// library already has, downloaded or not, the rest are old. As in Tartube the count runs on past a new video. Counted
/// for each of the channel's addresses on its own. A limit of 0 reads every entry, unless one of the
/// <see cref="CheckStops"/> ends the reading. Neither is used until a check got through the list once
/// (<see cref="Channel.ReadList"/>).
/// </summary>
public sealed class KnownVideoLimit
{
    private readonly int _limit;
    private readonly IReadOnlyList<int> _addressStarts;
    private readonly CheckStops _stops;
    private int _address = -1;
    private int _known;
    private bool _addressStopped;

    /// <param name="limit">How many known videos stop an address; 0 or less never stops.</param>
    /// <param name="addressStarts">The index of the first entry of each address, in order; empty for one address.</param>
    public KnownVideoLimit(int limit, IReadOnlyList<int>? addressStarts = null) : this(limit, addressStarts, null)
    {
    }

    internal KnownVideoLimit(int limit, IReadOnlyList<int>? addressStarts, CheckStops? stops)
    {
        _limit = Math.Max(0, limit);
        _addressStarts = addressStarts ?? Array.Empty<int>();
        _stops = stops ?? CheckStops.None;
    }

    /// <summary>Whether reading stopped early at one or more addresses.</summary>
    public bool StoppedEarly { get; private set; }

    /// <summary>What the check's output says when it stopped early.</summary>
    public string StoppedMessage { get; private set; } = string.Empty;

    /// <summary>
    /// Whether the entry at <paramref name="index"/> is read. False once its address stopped.
    /// Call it for every entry, in order.
    /// </summary>
    public bool ShouldRead(int index)
    {
        var address = AddressOf(index);
        if (address != _address)
        {
            _address = address;
            _known = 0;
            _addressStopped = false;
        }

        return !_addressStopped;
    }

    /// <summary>The entry just read is already downloaded.</summary>
    /// <returns>True when the rest of this address is not read.</returns>
    public bool Downloaded() => _stops.OnDownloaded
        ? Stop("Stopped at the first video that is already downloaded (download profile)")
        : Count();

    /// <summary>The entry just read is not downloaded.</summary>
    /// <param name="known">It was in the library before this check.</param>
    /// <param name="listedDate">The day the list gives for it, for rules about its upload date.</param>
    /// <returns>True when the rest of this address is not read.</returns>
    public bool NotDownloaded(Video video, bool known, DateTime? listedDate = null)
    {
        var leftOut = _stops.LeftOut?.Invoke(video, listedDate) == true;
        if (leftOut && _stops.OnLeftOut)
            return Stop("Stopped at the first video a rule leaves out (download profile)");
        return (leftOut ? _stops.CountLeftOut : known) && Count();
    }

    private bool Count() => _limit > 0 && ++_known >= _limit &&
        Stop($"Stopped after {_limit} known videos (setting)");

    private bool Stop(string message)
    {
        _addressStopped = true;
        StoppedEarly = true;
        StoppedMessage = message;
        return true;
    }

    private int AddressOf(int index)
    {
        var address = 0;
        for (var i = 1; i < _addressStarts.Count; i++)
        {
            if (index >= _addressStarts[i])
                address = i;
        }

        return address;
    }
}
