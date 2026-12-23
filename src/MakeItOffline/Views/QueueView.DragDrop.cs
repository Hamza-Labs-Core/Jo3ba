using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views;

/// <summary>Dragging a row of the Errors tab into another app gives its name, address and message as text (LI33).</summary>
public partial class QueueView
{
    private Point? _errorPressPoint;
    private QueueErrorEntry? _pressedError;

    private void SetupErrorDragging()
    {
        ErrorEntriesControl.AddHandler(PointerPressedEvent, OnErrorPressed, RoutingStrategies.Tunnel);
        ErrorEntriesControl.AddHandler(PointerMovedEvent, OnErrorMoved, RoutingStrategies.Tunnel);
        ErrorEntriesControl.AddHandler(PointerReleasedEvent, (_, _) => _pressedError = null, RoutingStrategies.Tunnel);
    }

    private void OnErrorPressed(object? sender, PointerPressedEventArgs e)
    {
        _pressedError = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Source is Visual source
                        && !source.GetSelfAndVisualAncestors().OfType<Button>().Any()
            ? (source as StyledElement)?.DataContext as QueueErrorEntry
            : null;
        _errorPressPoint = e.GetPosition(this);
    }

    private void OnErrorMoved(object? sender, PointerEventArgs e)
    {
        if (_pressedError is not { } entry || _errorPressPoint is not { } start)
            return;
        var moved = e.GetPosition(this) - start;
        if (Math.Abs(moved.X) < LibraryView.DragThreshold && Math.Abs(moved.Y) < LibraryView.DragThreshold)
            return;

        _pressedError = null;
        _ = DragErrorOutAsync(e, entry);
    }

    private static async Task DragErrorOutAsync(PointerEventArgs e, QueueErrorEntry entry)
    {
        var logger = LoggerService.ForContext<QueueView>();
        try
        {
            var transfer = new DataTransfer();
            transfer.Add(DataTransferItem.CreateText(QueueViewModel.TextOf(entry)));
            var effect = await DragDrop.DoDragDropAsync(e, transfer, DragDropEffects.Copy);
            logger.LogInformation("Error message dragged out of Jo3ba: {Title}, result {Effect}", entry.Title, effect);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not drag an error message out of Jo3ba");
        }
    }
}
