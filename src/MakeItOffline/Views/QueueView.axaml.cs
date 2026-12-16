using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views;

public partial class QueueView : UserControl
{
    private QueueViewModel? _viewModel;

    public QueueView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel != null)
            _viewModel.RevealRequested -= Reveal;
        _viewModel = DataContext as QueueViewModel;
        if (_viewModel != null)
            _viewModel.RevealRequested += Reveal;
    }

    /// <summary>
    /// The way back from a terminal: once its tab is shown, scrolls to the download or operation and focuses its
    /// "Show terminal" button, so the keyboard is where the trip started.
    /// </summary>
    private void Reveal(object item)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var list = item is DownloadItem ? this.FindControl<ItemsControl>("QueueItemsControl") : this.FindControl<ItemsControl>("OperationsHistoryControl");
            if (list?.ContainerFromItem(item) is not Control row)
                return;
            row.BringIntoView();
            var button = row.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(b => AutomationProperties.GetName(b) == Loc.T("Queue.ShowTerminal"));
            (button as Control ?? row).Focus();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Plays a finished download with the player chosen in Settings.</summary>
    private async void PlayDownload_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: DownloadItem item } || DataContext is not QueueViewModel viewModel ||
            TopLevel.GetTopLevel(this) is not Window owner)
            return;
        var video = await viewModel.GetDownloadedVideoAsync(item);
        if (video != null)
            await VideoPlayback.PlayAsync(owner, video);
    }

    private void CloseTerminal_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is TerminalInstance terminal)
        {
            TerminalService.Instance.CloseTerminal(terminal);
        }
    }

    private async void CopyTerminalOutput_Click(object? sender, RoutedEventArgs e)
    {
        var output = TerminalService.Instance.SelectedTerminal?.Output;
        if (string.IsNullOrEmpty(output))
            return;

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard == null)
            return;

        await clipboard.SetTextAsync(output);

        if (sender is Button button)
        {
            button.Content = "Copied";
            await Task.Delay(1500);
            button.Content = Loc.T("Queue.CopyOutput");
        }
    }
}
