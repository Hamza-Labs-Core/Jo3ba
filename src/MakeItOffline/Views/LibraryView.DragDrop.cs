using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views;

/// <summary>
/// Dragging videos (one, or the selection) or library folders onto a library folder in the sidebar, or videos onto a
/// channel or playlist there, which asks before it moves them.
/// This uses the pointer events of the Library itself rather than the system's drag and drop, so it behaves the
/// same on every platform and the command line's mouse can drive it. Nothing on disk is moved.
/// Videos dragged out of the Library hand over to the system's drag and drop, so another app (a file manager, a
/// player, a text box) gets their files, paths, web addresses or names, as Settings → General chooses (LI33).
/// </summary>
public partial class LibraryView
{
    /// <summary>How far the mouse moves with the button held before a press becomes a drag.</summary>
    internal const double DragThreshold = 8;

    private readonly ILoggerService _dragLogger = LoggerService.ForContext<LibraryView>();

    private Point? _pressPoint;
    private Video? _pressedVideo;
    private FolderViewModel? _pressedFolder;
    private bool _isDragging;
    private IReadOnlyList<int> _draggedVideoIds = [];
    private Control? _dropTarget;

    private void SetupDragAndDrop()
    {
        // Tunnel and handled events too: list items and tree items handle the press themselves to select
        AddHandler(PointerPressedEvent, OnDragPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnDragPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnDragPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, (_, _) => EndDrag(), RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void OnDragPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        EndDrag();
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.Source is not Visual source || IsInsideAControl(source))
            return;

        _pressedFolder = FindFolderItem(source)?.DataContext as FolderViewModel;
        _pressedVideo = _pressedFolder == null ? FindVideo(source) : null;
        if (_pressedVideo != null || _pressedFolder != null)
            _pressPoint = e.GetPosition(this);
    }

    private void OnDragPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_pressPoint is not { } start || DataContext is not LibraryViewModel library)
            return;

        var position = e.GetPosition(this);
        if (!_isDragging)
        {
            var moved = position - start;
            if (Math.Abs(moved.X) < DragThreshold && Math.Abs(moved.Y) < DragThreshold)
                return;

            StartDrag(library);
        }

        // Out of the Library: the videos go to another app
        if (_pressedVideo != null && !new Rect(Bounds.Size).Contains(position))
        {
            var videoIds = _draggedVideoIds;
            EndDrag();
            e.Handled = true;
            _ = DragOutOfJo3baAsync(e, library, videoIds);
            return;
        }

        ShowDropTarget(FindDropItemAt(position), library);
        e.Handled = true;
    }

    private async void OnDragPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDragging || DataContext is not LibraryViewModel library)
        {
            EndDrag();
            return;
        }

        var dropped = FindDropItemAt(e.GetPosition(this))?.DataContext;
        var target = dropped as FolderViewModel;
        var source = SourceOf(dropped);
        var videos = _draggedVideoIds;
        var folder = _pressedFolder;
        EndDrag();
        e.Handled = true;

        if (target == null && (source == null || videos.Count == 0))
        {
            _dragLogger.LogInformation("Drag ended outside the library folders, channels and playlists");
            return;
        }

        try
        {
            if (target == null)
                await library.DropVideosOnSourceAsync(videos, source!.Value.IsChannel, source.Value.Id);
            else if (folder != null)
                await library.DropFolderOnLibraryFolderAsync(folder, target);
            else if (videos.Count > 0)
                await library.DropVideosOnLibraryFolderAsync(videos, target);
        }
        catch (Exception ex)
        {
            _dragLogger.LogError(ex, "Error dropping on {Target}", target?.Name ?? source?.Name ?? "(none)");
        }
    }

    /// <summary>Hands the dragged videos to the system's drag and drop, for another app to take.</summary>
    private async Task DragOutOfJo3baAsync(PointerEventArgs e, LibraryViewModel library, IReadOnlyList<int> videoIds)
    {
        try
        {
            var payload = library.BuildDragPayload(videoIds);
            if (payload.IsEmpty)
            {
                _dragLogger.LogInformation("Nothing to drag out of Jo3ba: the chosen details are empty for {Count} videos", videoIds.Count);
                return;
            }

            var transfer = new DataTransfer();
            if (payload.Text.Length > 0)
                transfer.Add(DataTransferItem.CreateText(payload.Text));

            if (TopLevel.GetTopLevel(this)?.StorageProvider is { } storage)
            {
                foreach (var path in payload.Files)
                {
                    if (await storage.TryGetFileFromPathAsync(path) is { } file)
                        transfer.Add(DataTransferItem.CreateFile(file));
                }
            }

            var effect = await DragDrop.DoDragDropAsync(e, transfer, DragDropEffects.Copy | DragDropEffects.Link);
            _dragLogger.LogInformation("Videos dragged out of Jo3ba: {Count} videos, result {Effect}", videoIds.Count, effect);
        }
        catch (Exception ex)
        {
            _dragLogger.LogError(ex, "Could not drag {Count} videos out of Jo3ba", videoIds.Count);
        }
    }

    private void StartDrag(LibraryViewModel library)
    {
        _isDragging = true;
        Cursor = new Cursor(StandardCursorType.DragMove);
        if (_pressedVideo != null)
        {
            _draggedVideoIds = library.GetDraggedVideoIds(_pressedVideo);
            library.DragHint = _draggedVideoIds.Count == 1
                ? Loc.T("Library.DropOnALibraryFolder2")
                : Loc.F("Library.DropOnALibraryFolder", _draggedVideoIds.Count);
            _dragLogger.LogInformation("Dragging {Count} videos", _draggedVideoIds.Count);
        }
        else if (_pressedFolder != null)
        {
            library.DragHint = Loc.F("Library.DropOnAnotherLibraryFolder", _pressedFolder.Name);
            _dragLogger.LogInformation("Dragging library folder {FolderId} {Name}", _pressedFolder.Id, _pressedFolder.Name);
        }
    }

    private void ShowDropTarget(Control? item, LibraryViewModel library)
    {
        if (ReferenceEquals(item, _dropTarget))
            return;

        ClearDropTarget();
        if (_pressedVideo != null && SourceOf(item?.DataContext) is { } source)
        {
            _dropTarget = item;
            item!.Classes.Set("dropTarget", true);
            library.DragHint = Loc.F("Library.DropToMoveTo", source.Name);
            return;
        }

        if (item?.DataContext is not FolderViewModel target)
            return;

        _dropTarget = item;
        var refusal = _pressedFolder != null ? FolderTreeViewModel.WhyFolderCannotMove(_pressedFolder, target) : null;
        item.Classes.Set("dropTarget", refusal == null);
        item.Classes.Set("dropRefused", refusal != null);
        library.DragHint = refusal ?? (_pressedFolder != null
            ? Loc.F("Library.PutInside", _pressedFolder.Name, target.Name)
            : _draggedVideoIds.Count == 1
                ? Loc.F("Library.AddThisVideoTo", target.Name)
                : Loc.F("Library.AddVideosToFolder", _draggedVideoIds.Count, target.Name));
    }

    private void ClearDropTarget()
    {
        if (_dropTarget == null)
            return;

        _dropTarget.Classes.Set("dropTarget", false);
        _dropTarget.Classes.Set("dropRefused", false);
        _dropTarget = null;
    }

    private void EndDrag()
    {
        ClearDropTarget();
        if (_isDragging && DataContext is LibraryViewModel library)
            library.DragHint = null;
        if (_isDragging)
            Cursor = null;

        _isDragging = false;
        _pressPoint = null;
        _pressedVideo = null;
        _pressedFolder = null;
        _draggedVideoIds = [];
    }

    /// <summary>Presses on buttons, check boxes, text and scroll bars do what they always do.</summary>
    private static bool IsInsideAControl(Visual source) =>
        source.GetSelfAndVisualAncestors().Any(v => v is Button or ToggleButton or CheckBox or TextBox or ScrollBar or ComboBox);

    /// <summary>The video of the row or card under the mouse.</summary>
    private Video? FindVideo(Visual source) =>
        source.GetSelfAndVisualAncestors()
            .TakeWhile(v => !ReferenceEquals(v, this))
            .OfType<ListBoxItem>()
            .Select(i => i.DataContext)
            .Concat(source.GetSelfAndVisualAncestors()
                .TakeWhile(v => !ReferenceEquals(v, this))
                .OfType<Border>()
                .Where(b => b.Classes.Contains("Card") || b.Classes.Contains("VaultCard"))
                .Select(b => b.DataContext))
            .OfType<Video>()
            .FirstOrDefault();

    /// <summary>The library folder of the sidebar tree that a visual belongs to, if any.</summary>
    private static TreeViewItem? FindFolderItem(Visual? visual) =>
        visual?.GetSelfAndVisualAncestors()
            .OfType<TreeViewItem>()
            .FirstOrDefault(i => i.DataContext is FolderViewModel && i.FindAncestorOfType<TreeView>()?.Name == "FolderTree");

    /// <summary>The library folder, channel or playlist of the sidebar at a place, if any.</summary>
    private Control? FindDropItemAt(Point position)
    {
        var visual = this.InputHitTest(position) as Visual;
        return FindFolderItem(visual) ?? visual?.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(c =>
            c is TreeViewItem { DataContext: LibraryFolderSourceViewModel } or ListBoxItem { DataContext: LibrarySidebarItem });
    }

    private static (bool IsChannel, int Id, string Name)? SourceOf(object? item) => item switch
    {
        LibraryFolderSourceViewModel source => (source.IsChannel, source.Id, source.Name),
        LibrarySidebarItem { Channel: { } channel } => (true, channel.Id, channel.DisplayName),
        LibrarySidebarItem { Playlist: { } playlist } => (false, playlist.Id, playlist.DisplayName),
        _ => null
    };
}
