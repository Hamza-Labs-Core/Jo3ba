using System;
using System.Collections.Generic;
using System.Linq;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Checks once read only the first <see cref="OldCheckLimit"/> items of a list. The first check that reads all of a
/// channel or playlist from that time finds its whole back catalogue. Those videos are listed like any other, but
/// automatic downloads leave them alone, so an update never starts thousands of downloads. Videos that appear
/// after that check are ordinary new videos again. Sources added since have nothing to hold.
/// </summary>
internal sealed class OlderVideoHold
{
    /// <summary>How many items of a list checks read up to 1.0.0-beta.23.</summary>
    internal const int OldCheckLimit = 200;

    private readonly bool _active;
    private readonly PlaylistRange _range;
    private readonly PlaylistOrder _order;
    private readonly IReadOnlyList<int> _starts;
    private readonly int _count;
    private readonly HashSet<int> _held = [];

    /// <param name="wholeListRead">The source's own mark that nothing is left from the old limit.</param>
    /// <param name="starts">Where the entries of each address start.</param>
    /// <param name="count">How many entries the check got.</param>
    public OlderVideoHold(bool wholeListRead, PlaylistRange range, PlaylistOrder order, IReadOnlyList<int> starts, int count)
    {
        _range = range;
        _order = order;
        _starts = starts;
        _count = count;
        // A range with an end or an item list was always read as asked
        _active = !wholeListRead && range.End == null && !range.HasItems;
    }

    /// <summary>The videos this check holds back from automatic downloads.</summary>
    public IReadOnlyCollection<int> Held => _held;

    /// <summary>Holds a video that is not downloaded when it is past what checks used to read.</summary>
    /// <param name="hold">Holds it wherever it is in the list.</param>
    public void Found(int index, Video video, bool hold = false)
    {
        if (video.IsHeldOlderVideo || !hold && (!_active || !IsPastOldLimit(index)))
            return;
        video.IsHeldOlderVideo = true;
        _held.Add(video.Id);
    }

    /// <summary>
    /// Whether the check read the whole list, so later checks have nothing left to hold.
    /// </summary>
    public bool ReadEverything(bool stoppedEarly, int newCount, string[]? errorOutput) =>
        _active && _range.Start == null && !stoppedEarly && !_range.ReachedMax(newCount) &&
        errorOutput?.Any(line => line.StartsWith("ERROR", StringComparison.Ordinal)) != true;

    private bool IsPastOldLimit(int index)
    {
        var start = 0;
        var end = _count;
        foreach (var next in _starts)
        {
            if (next <= index)
                start = next;
            else
            {
                end = next;
                break;
            }
        }

        return _order switch
        {
            // yt-dlp picked the first items, then turned them around
            PlaylistOrder.Reverse => end - 1 - index >= OldCheckLimit,
            // The place in the list is unknown
            PlaylistOrder.Random => end - start > OldCheckLimit,
            _ => index - start >= OldCheckLimit
        };
    }
}
