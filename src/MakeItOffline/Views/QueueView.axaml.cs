using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views;

public partial class QueueView : UserControl
{
    private QueueViewModel? _viewModel;
    private int _playRequest;

    public QueueView()
    {
        InitializeComponent();
        SetupErrorDragging();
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
        if (sender is not Control { DataContext: DownloadItem item } || DataContext is not QueueViewModel viewModel ||
            TopLevel.GetTopLevel(this) is not Window owner)
            return;
        _playRequest++;
        var video = await viewModel.GetDownloadedVideoAsync(item);
        if (video != null)
            await VideoPlayback.PlayAsync(owner, video);
    }

    /// <summary>Downloads it first in the queue, then plays it. Another Play in the meantime takes its place.</summary>
    private async void DownloadAndWatch_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: DownloadItem item } || DataContext is not QueueViewModel viewModel ||
            TopLevel.GetTopLevel(this) is not Window owner)
            return;
        var request = ++_playRequest;
        var video = await viewModel.DownloadAndWatchAsync(item);
        if (video != null && request == _playRequest)
            await VideoPlayback.PlayAsync(owner, video);
    }

    private async void BrowseMultipleFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is QueueViewModel viewModel && TopLevel.GetTopLevel(this) is { } topLevel &&
            await FilePickers.PickFolderAsync(topLevel, new FolderPickerOpenOptions { Title = Loc.T("Main.SaveTo") }) is { } folder)
            viewModel.MultipleSaveFolder = folder;
    }

    // Opening is raised only for a right-click, Opened also when a command opens the menu
    private void DownloadMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e) => FillMirrors(sender);

    private void DownloadMenu_Opened(object? sender, RoutedEventArgs e)
    {
        FillMirrors(sender);
        _ = FillSourcesAsync(sender);
    }

    /// <summary>Same channel or playlist: a submenu that selects or cancels all of it; hidden for a video of neither.</summary>
    private async Task FillSourcesAsync(object? sender)
    {
        if (sender is not ContextMenu { DataContext: DownloadItem item } menu ||
            menu.Items.OfType<MenuItem>().FirstOrDefault(m => m.Name == "SourceMenu") is not { } sources ||
            DataContext is not QueueViewModel viewModel)
            return;
        sources.IsVisible = false;
        var found = await viewModel.GetSourcesOfAsync(item);
        // The menu may be of another download by now
        if (menu.DataContext != item)
            return;
        sources.ItemsSource = found.SelectMany(source => new[]
        {
            Entry(Loc.F("Queue.SelectSource", source.Name, source.Items.Count), true, () => viewModel.SelectSource(source)),
            Entry(Loc.F("Queue.CancelSource", source.Name, source.ToCancel.Count), source.ToCancel.Count > 0, () => _ = viewModel.CancelSourceAsync(source))
        }).ToList();
        sources.IsVisible = found.Count > 0;
    }

    private static MenuItem Entry(string text, bool enabled, Action action)
    {
        // As a control, so that an underscore in a name is not taken for a shortcut
        var entry = new MenuItem { Header = new TextBlock { Text = text }, IsEnabled = enabled };
        entry.Click += (_, _) => action();
        return entry;
    }

    /// <summary>Open on: a submenu with every mirror of Settings; hidden when there is none.</summary>
    private void FillMirrors(object? sender)
    {
        if (sender is not ContextMenu { DataContext: DownloadItem item } menu || DataContext is not QueueViewModel viewModel ||
            menu.Items.OfType<MenuItem>().FirstOrDefault(m => m.Name == "MirrorMenu") is not { } mirrors)
            return;
        mirrors.ItemsSource = viewModel.Mirrors
            .Select(mirror =>
            {
                var entry = new MenuItem { Header = mirror.Name };
                entry.Click += (_, _) => viewModel.OpenOnMirror(item, mirror);
                return entry;
            })
            .ToList();
        mirrors.IsVisible = viewModel.Mirrors.Count > 0;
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
            button.Content = Loc.T("Subscriptions.Copied");
            await Task.Delay(1500);
            button.Bind(ContentControl.ContentProperty, button.GetResourceObservable("Loc.Queue.CopyOutput"));
        }
    }
}
