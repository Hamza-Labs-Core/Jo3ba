using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>One row of gallery cards. A row never changes: a changed row is replaced by a new one.</summary>
public sealed class GalleryRow : ShownItem
{
    public GalleryRow(IReadOnlyList<Video> videos)
    {
        Videos = videos;
    }

    public IReadOnlyList<Video> Videos { get; }
}

/// <summary>A list of rows that can be replaced at once, with one notification.</summary>
public sealed class GalleryRowCollection : ObservableCollection<GalleryRow>
{
    public void ReplaceAll(IEnumerable<GalleryRow> rows)
    {
        CheckReentrancy();
        Items.Clear();
        foreach (var row in rows)
            Items.Add(row);

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}

/// <summary>
/// The Library's videos cut into rows of cards, for the gallery. The rows go in a virtualising panel, so only the rows
/// on screen get controls, however many videos are loaded (LI3). Videos added at the end, the usual case for a new page
/// and for continuous scroll, fill the last row and add rows; any other change cuts the rows again.
/// </summary>
public sealed class GalleryRows : IDisposable
{
    private readonly ObservableCollection<Video> _source;
    private int _columns = 1;
    private bool _isChanging;

    public GalleryRows(ObservableCollection<Video> source)
    {
        _source = source;
        _source.CollectionChanged += OnSourceChanged;
        Rebuild();
    }

    public GalleryRowCollection Rows { get; } = new();

    /// <summary>How many cards fit in a row; at least one.</summary>
    public int Columns
    {
        get => _columns;
        set
        {
            var columns = Math.Max(1, value);
            if (columns == _columns)
                return;

            _columns = columns;
            Rebuild();
        }
    }

    /// <summary>How many cards fit across <paramref name="width"/>, each <paramref name="cardWidth"/> wide with <paramref name="gap"/> after it.</summary>
    public static int ColumnsFor(double width, double cardWidth, double gap)
    {
        if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0 || cardWidth <= 0)
            return 1;

        return Math.Max(1, (int)Math.Floor((width + gap) / (cardWidth + gap)));
    }

    /// <summary>Several changes that cut the rows once, when the result is disposed.</summary>
    public IDisposable ChangeOnce()
    {
        _isChanging = true;
        return new Change(this);
    }

    private sealed class Change(GalleryRows rows) : IDisposable
    {
        public void Dispose()
        {
            rows._isChanging = false;
            rows.Rebuild();
        }
    }

    private void OnSourceChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_isChanging)
            return;

        if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems != null &&
            e.NewStartingIndex == _source.Count - e.NewItems.Count)
        {
            Append(e.NewItems.Cast<Video>().ToList());
            return;
        }

        if (e.Action == NotifyCollectionChangedAction.Replace && e.NewItems is { Count: 1 } && e.NewStartingIndex >= 0)
        {
            var rowIndex = e.NewStartingIndex / _columns;
            if (rowIndex < Rows.Count)
            {
                var videos = Rows[rowIndex].Videos.ToArray();
                var column = e.NewStartingIndex % _columns;
                if (column < videos.Length)
                {
                    videos[column] = (Video)e.NewItems[0]!;
                    Rows[rowIndex] = new GalleryRow(videos);
                    return;
                }
            }
        }

        Rebuild();
    }

    private void Append(IReadOnlyList<Video> added)
    {
        var next = 0;
        if (Rows.Count > 0 && Rows[^1].Videos.Count < _columns)
        {
            var last = Rows[^1].Videos;
            var take = Math.Min(_columns - last.Count, added.Count);
            Rows[^1] = new GalleryRow(last.Concat(added.Take(take)).ToArray());
            next = take;
        }

        for (; next < added.Count; next += _columns)
            Rows.Add(new GalleryRow(added.Skip(next).Take(_columns).ToArray()));
    }

    private void Rebuild()
    {
        var rows = new List<GalleryRow>((_source.Count + _columns - 1) / _columns);
        for (var start = 0; start < _source.Count; start += _columns)
        {
            var count = Math.Min(_columns, _source.Count - start);
            var videos = new Video[count];
            for (var i = 0; i < count; i++)
                videos[i] = _source[start + i];
            rows.Add(new GalleryRow(videos));
        }

        Rows.ReplaceAll(rows);
    }

    public void Dispose() => _source.CollectionChanged -= OnSourceChanged;
}
