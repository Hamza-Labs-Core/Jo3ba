using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Data;

/// <summary>
/// Reads the downloaded videos of a listed channel or playlist in groups, so that a check of thousands of known videos
/// does not ask the database for each one. Only downloaded videos are taken from a group: one that still waits can
/// finish downloading during the check, so it is read when its turn comes.
/// </summary>
internal sealed class KnownDownloads(IReadOnlyList<string> listed)
{
    internal const int GroupSize = 200;

    /// <summary>A group read longer ago is read again: the check can wait for a site in between.</summary>
    internal TimeSpan MaxAge { get; set; } = TimeSpan.FromSeconds(5);

    private readonly Dictionary<string, Video> _videos = new(StringComparer.Ordinal);
    private Dictionary<string, int>? _positions;
    private int _from;
    private int _end;
    private long _readAt;

    /// <summary>The downloaded video with this address, or null when it has to be looked up by itself.</summary>
    public async Task<Video?> TakeAsync(IQueryable<Video> videos, string url)
    {
        if (listed.Count < 2)
            return null;
        if (_positions == null)
        {
            _positions = new Dictionary<string, int>(listed.Count, StringComparer.Ordinal);
            for (var i = 0; i < listed.Count; i++)
                _positions.TryAdd(listed[i], i);
        }

        if (!_positions.TryGetValue(url, out var position))
            return null;
        if (position < _from || position >= _end || Stopwatch.GetElapsedTime(_readAt) > MaxAge)
            await ReadAsync(videos, position);

        // Used once: what the check does with it can change the row
        return _videos.Remove(url, out var video) ? video : null;
    }

    /// <summary>Forgets the group after other rows than the one checked may have changed.</summary>
    public void Clear()
    {
        _videos.Clear();
        _from = _end = 0;
    }

    private async Task ReadAsync(IQueryable<Video> videos, int position)
    {
        Clear();
        _readAt = Stopwatch.GetTimestamp();
        var urls = listed.Skip(position).Take(GroupSize).Distinct(StringComparer.Ordinal).ToList();
        var found = await videos.Where(v => urls.Contains(v.Url) && v.Status == DownloadStatus.Complete).OrderBy(v => v.Id).ToListAsync();
        foreach (var video in found)
            _videos.TryAdd(video.Url, video);
        _from = position;
        _end = position + GroupSize;
    }
}
