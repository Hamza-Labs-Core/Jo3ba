using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views;

/// <summary>
/// Finished downloads are added above the rows someone reads: the list and the gallery scroll along, so that those
/// rows stay where they are. At the top nothing scrolls, and the new videos show.
/// </summary>
public partial class LibraryView
{
    /// <summary>The videos on screen before the change, from the top, and how far each is from the top edge.</summary>
    private List<(int VideoId, double Y)> _rowsOnScreen = [];

    private bool _isPressedInList;
    private ContextMenu? _openVideoMenu;

    private bool IsListInUse => _isPressedInList || _openVideoMenu is { IsOpen: true };

    /// <summary>New rows would close an open menu and lose a click: they wait until neither is under way.</summary>
    private void WatchListUse()
    {
        AddHandler(PointerPressedEvent, (_, e) => _isPressedInList = e.Source is Visual source &&
            (_listBox?.IsVisualAncestorOf(source) == true || _galleryScrollViewer?.IsVisualAncestorOf(source) == true),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, _) => EndPress(), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, (_, _) => EndPress(), RoutingStrategies.Bubble, handledEventsToo: true);
        // A drag to another app keeps the release for itself
        AddHandler(PointerMovedEvent, (_, e) =>
        {
            var held = e.GetCurrentPoint(this).Properties;
            if (!held.IsLeftButtonPressed && !held.IsRightButtonPressed && !held.IsMiddleButtonPressed)
                EndPress();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private void EndPress()
    {
        if (!_isPressedInList)
            return;

        _isPressedInList = false;
        AfterListUse();
    }

    private void VideoContextMenu_Closed(object? sender, RoutedEventArgs e)
    {
        _openVideoMenu = null;
        AfterListUse();
    }

    /// <summary>Only after the click or menu command that ends the use has run.</summary>
    private void AfterListUse() => Dispatcher.UIThread.Post(() =>
    {
        if (!IsListInUse)
            (DataContext as LibraryViewModel)?.AddWaitingDownloadsNow();
    });

    private (ItemsControl? Rows, ScrollViewer? Scroll) ShownRows() =>
        (DataContext as LibraryViewModel)?.IsGridViewMode == true
            ? (this.FindControl<ItemsControl>("GalleryRowsControl"), _galleryScrollViewer)
            : (_listBox, _scrollViewer);

    private static int? VideoIdOf(object? row) => row switch
    {
        Video video => video.Id,
        GalleryRow { Videos: [var first, ..] } => first.Id,
        _ => null
    };

    private static bool Shows(object? row, int videoId) => row switch
    {
        Video video => video.Id == videoId,
        GalleryRow cards => cards.Videos.Any(v => v.Id == videoId),
        _ => false
    };

    private void OnDownloadsAdding(object? sender, EventArgs e)
    {
        _rowsOnScreen = [];
        if (!ReferenceEquals(sender, DataContext) || ShownRows() is not ({ } rows, { Offset.Y: > 0 } scroll))
            return;

        foreach (var container in rows.GetRealizedContainers())
        {
            if (container.TranslatePoint(default, scroll) is { } point && point.Y + container.Bounds.Height > 0 &&
                point.Y < scroll.Viewport.Height && VideoIdOf(rows.ItemFromContainer(container)) is { } id)
                _rowsOnScreen.Add((id, point.Y));
        }

        _rowsOnScreen.Sort((a, b) => a.Y.CompareTo(b.Y));
    }

    private void OnDownloadsAdded(object? sender, IReadOnlySet<int> moved)
    {
        // A finished download goes elsewhere: the rows around it are the ones that stay
        var before = _rowsOnScreen.Where(row => !moved.Contains(row.VideoId)).ToList();
        _rowsOnScreen = [];
        if (!ReferenceEquals(sender, DataContext) || ShownRows() is not ({ } rows, { } scroll))
            return;

        if (before.Count > 0)
            PutBack(before, rows, scroll);

        // The list box scrolls to the chosen row when rows are added above it: it has queued that by now, so this comes after
        var kept = scroll.Offset;
        Dispatcher.UIThread.Post(() => scroll.Offset = kept);
    }

    private void PutBack(List<(int VideoId, double Y)> before, ItemsControl rows, ScrollViewer scroll)
    {
        var items = rows.Items.ToList();
        foreach (var (videoId, y) in before)
        {
            var index = items.FindIndex(row => Shows(row, videoId));
            if (index < 0)
                continue;

            // Only rows on screen have a place: bring the row there, then put it where it was
            UpdateLayout();
            rows.ScrollIntoView(index);
            UpdateLayout();
            if (rows.ContainerFromIndex(index)?.TranslatePoint(default, scroll) is { } now)
            {
                scroll.Offset = scroll.Offset.WithY(Math.Max(0, scroll.Offset.Y + now.Y - y));
                UpdateLayout();
            }

            return;
        }
    }
}
