using System;
using System.Collections.Generic;
using System.Linq;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Models;

/// <summary>Repeat behavior for the built-in video player queue.</summary>
public enum RepeatMode
{
    Off,
    All,
    One
}

/// <summary>
/// Manages continuous playback order, next/previous navigation, shuffle, and repeat modes
/// while preserving the original list order when shuffle is toggled off.
/// </summary>
public sealed class PlaybackQueue
{
    private readonly List<Video> _originalOrder;
    private readonly Random _random;
    private List<Video> _activeOrder;

    public PlaybackQueue(
        IEnumerable<Video> videos,
        int startIndex = 0,
        bool shuffle = false,
        Random? random = null)
    {
        _originalOrder = videos?.Where(v => v != null).ToList() ?? [];
        _random = random ?? Random.Shared;
        _activeOrder = [.. _originalOrder];
        CurrentIndex = _originalOrder.Count == 0
            ? -1
            : Math.Clamp(startIndex, 0, _originalOrder.Count - 1);

        if (shuffle && _originalOrder.Count > 1)
            SetShuffle(true);
    }

    /// <summary>Adds a video at the end, such as one whose download ended while the others play.</summary>
    public void Append(Video video)
    {
        _originalOrder.Add(video);
        _activeOrder.Add(video);
        if (CurrentIndex < 0)
            CurrentIndex = 0;
    }

    public IReadOnlyList<Video> OriginalOrder => _originalOrder;

    public IReadOnlyList<Video> ActiveOrder => _activeOrder;

    public int Count => _activeOrder.Count;

    public int CurrentIndex { get; private set; }

    public bool HasQueue => _activeOrder.Count > 1;

    public bool IsShuffled { get; private set; }

    public RepeatMode RepeatMode { get; set; } = RepeatMode.Off;

    public Video? Current => CurrentIndex >= 0 && CurrentIndex < _activeOrder.Count
        ? _activeOrder[CurrentIndex]
        : null;

    public Video? UpNext
    {
        get
        {
            if (_activeOrder.Count == 0 || CurrentIndex < 0)
                return null;
            if (RepeatMode == RepeatMode.One)
                return Current;
            if (CurrentIndex + 1 < _activeOrder.Count)
                return _activeOrder[CurrentIndex + 1];
            return RepeatMode == RepeatMode.All && _activeOrder.Count > 1
                ? _activeOrder[0]
                : null;
        }
    }

    public bool CanGoNext => _activeOrder.Count > 1 &&
                             (CurrentIndex + 1 < _activeOrder.Count || RepeatMode == RepeatMode.All);

    public bool CanGoPrevious => _activeOrder.Count > 1 &&
                                 (CurrentIndex > 0 || RepeatMode == RepeatMode.All);

    public string PositionLabel => HasQueue && CurrentIndex >= 0
        ? $"{CurrentIndex + 1} / {_activeOrder.Count}"
        : string.Empty;

    /// <summary>Moves to the next item in the queue, respecting RepeatMode when auto-advancing.</summary>
    public Video? MoveNext(bool fromAutoAdvance)
    {
        if (_activeOrder.Count == 0 || CurrentIndex < 0)
            return null;

        if (fromAutoAdvance && RepeatMode == RepeatMode.One)
            return Current;

        if (CurrentIndex + 1 < _activeOrder.Count)
        {
            CurrentIndex++;
            return Current;
        }

        if (RepeatMode == RepeatMode.All)
        {
            CurrentIndex = 0;
            return Current;
        }

        return null;
    }

    /// <summary>Moves to the previous item in the queue, wrapping around when RepeatMode is All.</summary>
    public Video? MovePrevious()
    {
        if (_activeOrder.Count == 0 || CurrentIndex < 0)
            return null;

        if (CurrentIndex > 0)
        {
            CurrentIndex--;
            return Current;
        }

        if (RepeatMode == RepeatMode.All)
        {
            CurrentIndex = _activeOrder.Count - 1;
            return Current;
        }

        return null;
    }

    /// <summary>Jumps directly to a specific index in the active queue.</summary>
    public Video? JumpTo(int index)
    {
        if (index < 0 || index >= _activeOrder.Count)
            return null;

        CurrentIndex = index;
        return Current;
    }

    /// <summary>
    /// Enables or disables shuffle while keeping the currently playing video active.
    /// Enabling puts the current video first and Fisher-Yates shuffles the rest; disabling restores original order.
    /// </summary>
    public void SetShuffle(bool enabled)
    {
        if (IsShuffled == enabled || _originalOrder.Count <= 1)
        {
            IsShuffled = enabled && _originalOrder.Count > 1;
            return;
        }

        var current = Current;
        IsShuffled = enabled;

        if (!enabled)
        {
            _activeOrder = [.. _originalOrder];
            CurrentIndex = current != null ? FindIndex(_activeOrder, current) : 0;
            return;
        }

        var rest = new List<Video>(_originalOrder.Count);
        var currentIncluded = false;
        foreach (var v in _originalOrder)
        {
            if (!currentIncluded && current != null && IsSameVideo(v, current))
            {
                currentIncluded = true;
                continue;
            }
            rest.Add(v);
        }

        for (var i = rest.Count - 1; i > 0; i--)
        {
            var j = _random.Next(i + 1);
            (rest[i], rest[j]) = (rest[j], rest[i]);
        }

        _activeOrder = new List<Video>(_originalOrder.Count);
        if (current != null)
            _activeOrder.Add(current);
        _activeOrder.AddRange(rest);
        CurrentIndex = 0;
    }

    private static int FindIndex(List<Video> list, Video target)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (IsSameVideo(list[i], target))
                return i;
        }

        return 0;
    }

    private static bool IsSameVideo(Video a, Video b) =>
        ReferenceEquals(a, b) || (a.Id > 0 && a.Id == b.Id);
}
