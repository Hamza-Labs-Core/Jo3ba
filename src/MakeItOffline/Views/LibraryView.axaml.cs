using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MakeItOffline.Avalonia.Models.Data;
using WatchStateFilter = MakeItOffline.Avalonia.Models.WatchStateFilter;
using LibraryShow = MakeItOffline.Avalonia.Models.LibraryShow;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.Views;

public partial class LibraryView : UserControl
{
    private const double ContinuousScrollPrefetchThresholdPx = 300.0;
    private const int HoverPreviewDecodeWidth = 320;

    private ListBox? _listBox;
    private ScrollViewer? _scrollViewer;
    private ScrollViewer? _galleryScrollViewer;
    private bool _isShowingFilters;
    private LibraryViewModel? _watched;
    private int _playRequest;

    // Active hover preview state (at most one hovered thumbnail at a time)
    private CancellationTokenSource? _activeHoverCts;
    private Image? _activeHoverImage;
    private Panel? _activeHoverPanel;
    private int? _activeHoverVideoId;
    private Dictionary<string, Bitmap>? _activeHoverBitmaps;

    public LibraryView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            CancelActiveHoverPreview();
            WatchShowChoice();
            ShowFilters();
            if (DataContext is LibraryViewModel viewModel)
            {
                // A saved search puts back Show; the list shows it
                viewModel.FiltersRestored -= OnFiltersRestored;
                viewModel.FiltersRestored += OnFiltersRestored;
                viewModel.PageLoaded -= OnPageLoaded;
                viewModel.PageLoaded += OnPageLoaded;
                viewModel.DownloadsAdding -= OnDownloadsAdding;
                viewModel.DownloadsAdding += OnDownloadsAdding;
                viewModel.DownloadsAdded -= OnDownloadsAdded;
                viewModel.DownloadsAdded += OnDownloadsAdded;
                viewModel.IsListInUse = () => IsListInUse;
                UpdateGalleryWidth();
            }
        };
        SetupDragAndDrop();
        WatchListUse();

        // Subscribe to loaded/unloaded events to hook up virtualization and hover preview cleanup
        this.AttachedToLogicalTree += OnAttachedToLogicalTree;
        this.DetachedFromLogicalTree += (_, _) => CancelActiveHoverPreview();
    }

    /// <summary>
    /// The main window keeps this view between visits and only hides it: a visit shows the filters set while it was
    /// hidden (a channel opened from Subscriptions), and a hidden view stops its hover preview.
    /// </summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != IsVisibleProperty)
            return;

        if (change.GetNewValue<bool>())
            ShowFilters();
        else
            CancelActiveHoverPreview();
    }

    private async void PlayVideo(object? sender, RoutedEventArgs e) =>
        await PlayLibraryVideoAsync((sender as Button)?.DataContext as Video);

    private async void PlayFeaturedVideo(object? sender, RoutedEventArgs e) =>
        await PlayLibraryVideoAsync((DataContext as LibraryViewModel)?.FeaturedVideo);

    private async void PlayInspectorVideo(object? sender, RoutedEventArgs e) =>
        await PlayLibraryVideoAsync((DataContext as LibraryViewModel)?.InspectorVideo);

    private async Task PlayLibraryVideoAsync(Video? video, bool builtIn = false)
    {
        if (video is not { CanPlay: true } || DataContext is not LibraryViewModel library ||
            TopLevel.GetTopLevel(this) is not Window owner)
            return;
        var request = ++_playRequest;
        try
        {
            if (video.PlayOnline)
            {
                await PlayerWindow.ShowOnlineAsync(owner, video);
            }
            else
            {
                var (queue, startIndex) = await library.BuildPlaybackQueueAsync(video);
                if (request != _playRequest)
                    return;
                if (builtIn)
                    await PlayerWindow.ShowQueueAsync(owner, queue, startIndex, shuffle: false);
                else
                    await VideoPlayback.PlayAsync(owner, queue, startIndex);
            }
            if (request == _playRequest)
                await library.UpdatePlayedRowsAsync();
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Failed to play library video {VideoId}", video.Id);
        }
    }

    private async void PlayAllVideos(object? sender, RoutedEventArgs e)
    {
        await PlayCurrentViewQueueAsync(shuffle: false);
    }

    private async void ExportSelectedVideos(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (DataContext is not LibraryViewModel library || library.SelectedCount == 0 || TopLevel.GetTopLevel(this) is not TopLevel topLevel)
                return;

            var path = await FilePickers.PickSaveFileAsync(topLevel, new FilePickerSaveOptions
            {
                Title = Loc.T("Library.ExportSelectedVideosMetadata"),
                SuggestedFileName = "selected-videos.json",
                DefaultExtension = "json",
                FileTypeChoices =
                [
                    new FilePickerFileType(Loc.T("Common.JSONFiles")) { Patterns = ["*.json"] }
                ]
            });
            if (!string.IsNullOrWhiteSpace(path))
            {
                await library.ExportSelectedCommand.ExecuteAsync(path);
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Failed to export selected videos");
        }
    }

    private async void ShuffleAllVideos(object? sender, RoutedEventArgs e)
    {
        await PlayCurrentViewQueueAsync(shuffle: true);
    }

    private async Task PlayCurrentViewQueueAsync(bool shuffle)
    {
        try
        {
            if (DataContext is LibraryViewModel library && TopLevel.GetTopLevel(this) is Window owner)
            {
                var request = ++_playRequest;
                var (queue, _) = await library.BuildPlaybackQueueAsync();
                if (queue.Count == 0 || request != _playRequest)
                    return;

                await VideoPlayback.PlayAsync(owner, queue, startIndex: 0, shuffle: shuffle, playAll: true);
                if (request == _playRequest)
                    await library.UpdatePlayedRowsAsync();
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Failed to start continuous playback (Shuffle={Shuffle})", shuffle);
        }
    }

    private void GalleryCard_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: Video video } && DataContext is LibraryViewModel library)
        {
            library.SelectedVideo = video;
        }
    }

    /// <summary>
    /// A video's menu opens: its Tag with entry lists the tags, each ticked when the video has it; a click ticks or
    /// unticks it (<see cref="LibraryViewModel.ToggleVideoTagCommand"/>).
    /// </summary>
    private void VideoContextMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e) => FillQuickTags(sender);

    /// <summary>
    /// The same when the menu is opened without a right-click (as commands open it): Opening is raised only for a
    /// right-click.
    /// </summary>
    private void VideoContextMenu_Opened(object? sender, RoutedEventArgs e)
    {
        _openVideoMenu = sender as ContextMenu;
        FillQuickTags(sender);
    }

    private void FillQuickTags(object? sender)
    {
        if (sender is not ContextMenu { DataContext: Video video } menu || DataContext is not LibraryViewModel library)
            return;
        FillMirrors(menu.Items.OfType<MenuItem>().FirstOrDefault(m => m.Name == "MirrorMenu"), library, video);
        var quickTags = menu.Items.OfType<MenuItem>().FirstOrDefault(m => m.Name == "QuickTagMenu");
        if (quickTags == null)
            return;
        quickTags.ItemsSource = library.QuickTagChoices(video)
            .Select(choice => new MenuItem
            {
                Header = choice.Name,
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = choice.IsOn,
                Command = library.ToggleVideoTagCommand,
                CommandParameter = choice
            })
            .ToList();
    }

    /// <summary>Open on: a submenu with every mirror of Settings, for one video or (null) the selected ones.</summary>
    private static void FillMirrors(MenuItem? menu, LibraryViewModel library, Video? video)
    {
        if (menu == null)
            return;
        menu.ItemsSource = library.Mirrors
            .Select(mirror => new MenuItem
            {
                Header = mirror.Name,
                Command = library.OpenOnMirrorCommand,
                CommandParameter = new MirrorTarget(mirror, video)
            })
            .ToList();
    }

    private void WatchSelectedMenu_Opened(object? sender, EventArgs e)
    {
        if (sender is MenuFlyout menu && DataContext is LibraryViewModel library)
            FillMirrors(menu.Items.OfType<MenuItem>().FirstOrDefault(m => m.Name == "SelectionMirrorMenu"), library, null);
    }

    /// <summary>Plays the selected videos, in the order they were selected.</summary>
    private async void PlaySelectedVideos(object? sender, RoutedEventArgs e) =>
        await PlayListAsync((library, owner, _) => VideoPlayback.PlayAsync(owner, library.SelectedForPlayback(), playAll: true));

    /// <summary>Downloads the selected videos that have no file, and plays each one when it is ready.</summary>
    private async void DownloadAndWatchSelected(object? sender, RoutedEventArgs e) =>
        await WatchSelectedAsync(temporary: false);

    /// <summary>The same with the files in the Temporary folder.</summary>
    private async void DownloadSelectedTemporarilyAndWatch(object? sender, RoutedEventArgs e) =>
        await WatchSelectedAsync(temporary: true);

    private Task WatchSelectedAsync(bool temporary) => PlayListAsync(async (library, owner, stillWanted) =>
    {
        if (await library.DownloadAndWatchSelectedAsync(temporary) is { } watch)
            await VideoPlayback.PlayAsTheyComeAsync(owner, watch, stillWanted);
    });

    private async Task PlayListAsync(Func<LibraryViewModel, Window, Func<bool>, Task> play)
    {
        try
        {
            if (DataContext is not LibraryViewModel library || TopLevel.GetTopLevel(this) is not Window owner)
                return;

            var request = ++_playRequest;
            // Another video may be played while the downloads run
            await play(library, owner, () => request == _playRequest);
            if (request == _playRequest)
                await library.UpdatePlayedRowsAsync();
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Failed to play the selected videos");
        }
    }

    private async void PlayFromMenu(object? sender, RoutedEventArgs e) =>
        await PlayLibraryVideoAsync((sender as MenuItem)?.CommandParameter as Video);

    private async void OpenInBuiltInPlayer(object? sender, RoutedEventArgs e) =>
        await PlayLibraryVideoAsync((sender as MenuItem)?.CommandParameter as Video, builtIn: true);

    /// <summary>Download and watch: queued first, then played while it downloads (or once it is downloaded).</summary>
    private async void DownloadAndWatchFromMenu(object? sender, RoutedEventArgs e) => await DownloadAndWatchAsync(sender, temporary: false);

    /// <summary>The same with the file in the Temporary folder.</summary>
    private async void DownloadTemporarilyAndWatch(object? sender, RoutedEventArgs e) => await DownloadAndWatchAsync(sender, temporary: true);

    private async Task DownloadAndWatchAsync(object? sender, bool temporary)
    {
        try
        {
            if (sender is not MenuItem { CommandParameter: Video video } || DataContext is not LibraryViewModel library ||
                TopLevel.GetTopLevel(this) is not Window owner)
                return;

            var request = ++_playRequest;
            var start = await library.DownloadAndWatchAsync(video, temporary: temporary);
            if (request != _playRequest)
                return;
            if (start?.Stream is { } stream)
                await PlayerWindow.ShowStreamAsync(owner, video, stream);
            else if (start?.Downloaded is { } downloaded)
                await PlayerWindow.ShowAsync(owner, downloaded);
            if (request == _playRequest)
                await library.UpdatePlayedRowsAsync();
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Download and watch failed");
        }
    }

    private void OnAttachedToLogicalTree(object? sender, LogicalTreeAttachmentEventArgs e)
    {
        // Find the ListBox and ScrollViewers in the visual tree
        _listBox = this.FindControl<ListBox>("VideoListBox");
        _galleryScrollViewer = this.FindControl<ScrollViewer>("GalleryScrollViewer");

        if (_listBox != null)
        {
            // Hook up container events for optimized recycling and hover preview cleanup
            _listBox.ContainerPrepared -= OnContainerPrepared;
            _listBox.ContainerPrepared += OnContainerPrepared;
            _listBox.ContainerClearing -= OnContainerClearing;
            _listBox.ContainerClearing += OnContainerClearing;
            _listBox.TemplateApplied -= OnListBoxTemplateApplied;
            _listBox.TemplateApplied += OnListBoxTemplateApplied;

            if (_listBox.Scroll is ScrollViewer existingScrollViewer)
            {
                AttachListScrollViewer(existingScrollViewer);
            }
        }

        if (_galleryScrollViewer != null)
        {
            // Monitor scroll position for continuous scroll (Gallery view)
            _galleryScrollViewer.ScrollChanged -= OnScrollChanged;
            _galleryScrollViewer.ScrollChanged += OnScrollChanged;
            // As many cards go in a gallery row as fit across
            _galleryScrollViewer.SizeChanged -= OnGallerySizeChanged;
            _galleryScrollViewer.SizeChanged += OnGallerySizeChanged;
            UpdateGalleryWidth();
        }
    }

    private void OnListBoxTemplateApplied(object? sender, TemplateAppliedEventArgs e)
    {
        var scrollViewer = e.NameScope.Find<ScrollViewer>("PART_ScrollViewer")
                           ?? _listBox?.Scroll as ScrollViewer;
        if (scrollViewer != null)
        {
            AttachListScrollViewer(scrollViewer);
        }
    }

    private void AttachListScrollViewer(ScrollViewer scrollViewer)
    {
        if (ReferenceEquals(_scrollViewer, scrollViewer))
            return;

        if (_scrollViewer != null)
            _scrollViewer.ScrollChanged -= OnScrollChanged;

        _scrollViewer = scrollViewer;
        _scrollViewer.ScrollChanged += OnScrollChanged;
    }

    /// <summary>
    /// Called when a container is being prepared for display (recycled or new)
    /// </summary>
    private void OnContainerPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        // Reset any stale hover preview image on recycled containers, and cancel active hover if recycled to another video
        if (e.Container is Visual container)
        {
            if (_activeHoverPanel != null &&
                container.GetVisualDescendants().Any(v => ReferenceEquals(v, _activeHoverPanel)) &&
                (e.Container.DataContext is not Video video || video.Id != _activeHoverVideoId))
            {
                CancelActiveHoverPreview();
            }

            var previewImage = container.GetVisualDescendants().OfType<Image>()
                .FirstOrDefault(img => img.Name == "HoverPreviewImage");
            if (previewImage != null && !ReferenceEquals(previewImage, _activeHoverImage))
            {
                previewImage.IsVisible = false;
                previewImage.Source = null;
            }
        }
    }

    /// <summary>
    /// Called when a container is being cleared (scrolled out of view)
    /// </summary>
    private void OnContainerClearing(object? sender, ContainerClearingEventArgs e)
    {
        if (e.Container is Visual container && _activeHoverPanel != null)
        {
            if (container.GetVisualDescendants().Any(v => ReferenceEquals(v, _activeHoverPanel)))
            {
                CancelActiveHoverPreview();
            }
        }
    }

    /// <summary>
    /// Automatically loads the next chunk when scrolling near the bottom in Continuous Scroll Mode.
    /// </summary>
    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (sender is not ScrollViewer scrollViewer || DataContext is not LibraryViewModel viewModel)
            return;

        // The gallery's rows are virtualised like the list, so it loads more as it scrolls too
        if (ReferenceEquals(scrollViewer, _galleryScrollViewer) && e.ViewportDelta.X != 0)
            UpdateGalleryWidth();

        if (!viewModel.ContinuousScrollMode)
            return;

        var extentHeight = scrollViewer.Extent.Height;
        var viewportHeight = scrollViewer.Viewport.Height;
        if (extentHeight <= 0 || viewportHeight <= 0)
            return;

        if (viewModel.HasTrimmedHead && !viewModel.IsLoadingMore && scrollViewer.Offset.Y <= ContinuousScrollPrefetchThresholdPx)
        {
            _ = viewModel.LoadPreviousChunkAsync();
            return;
        }

        if (!viewModel.CanLoadMoreChunks)
            return;

        var distanceFromBottom = extentHeight - (scrollViewer.Offset.Y + viewportHeight);
        if (distanceFromBottom <= ContinuousScrollPrefetchThresholdPx)
        {
            _ = viewModel.LoadNextChunkAsync();
        }
    }

    private void OnGallerySizeChanged(object? sender, SizeChangedEventArgs e) => UpdateGalleryWidth();

    /// <summary>Tells the Library how wide the gallery is, so its rows hold as many cards as fit.</summary>
    private void UpdateGalleryWidth()
    {
        if (_galleryScrollViewer is not { } gallery || DataContext is not LibraryViewModel library)
            return;

        var width = gallery.Viewport.Width > 0 ? gallery.Viewport.Width : gallery.Bounds.Width;
        if (width > 0)
            library.SetGalleryWidth(width);
    }

    private void ThumbnailPanel_PointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is not Panel panel || panel.DataContext is not Video video)
            return;

        if (DataContext is not LibraryViewModel viewModel)
            return;

        var hoverService = viewModel.HoverPreviewService;
        if (!hoverService.IsEnabled || string.IsNullOrWhiteSpace(video.FilePath))
            return;

        var previewImage = panel.Children.OfType<Image>()
            .FirstOrDefault(img => img.Name == "HoverPreviewImage");
        if (previewImage == null)
            return;

        CancelActiveHoverPreview();

        var cts = new CancellationTokenSource();
        var sessionBitmaps = new Dictionary<string, Bitmap>(StringComparer.Ordinal);
        _activeHoverCts = cts;
        _activeHoverImage = previewImage;
        _activeHoverPanel = panel;
        _activeHoverVideoId = video.Id;
        _activeHoverBitmaps = sessionBitmaps;

        _ = RunHoverPreviewAsync(hoverService, video, previewImage, sessionBitmaps, cts);
    }

    private void ThumbnailPanel_PointerExited(object? sender, PointerEventArgs e)
    {
        if (sender is Panel panel && ReferenceEquals(panel, _activeHoverPanel))
        {
            CancelActiveHoverPreview();
        }
    }

    private void ThumbnailPanel_DetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is Panel panel && ReferenceEquals(panel, _activeHoverPanel))
        {
            CancelActiveHoverPreview();
        }
    }

    private async Task RunHoverPreviewAsync(
        IHoverPreviewService hoverService,
        Video video,
        Image previewImage,
        Dictionary<string, Bitmap> sessionBitmaps,
        CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            await hoverService.RunHoverPreviewSessionAsync(
                video,
                framePath => _ = ApplyHoverPreviewFrameAsync(previewImage, framePath, sessionBitmaps, token),
                token);
        }
        catch (OperationCanceledException)
        {
            // Pointer exited
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "Hover preview error for VideoId={VideoId}", video.Id);
        }
        finally
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_activeHoverCts, cts))
                {
                    CancelActiveHoverPreview();
                }
                else
                {
                    DisposeBitmaps(sessionBitmaps);
                }
                try { cts.Dispose(); } catch { }
            });
        }
    }

    private async Task ApplyHoverPreviewFrameAsync(
        Image previewImage,
        string? framePath,
        Dictionary<string, Bitmap> sessionBitmaps,
        CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(framePath) || token.IsCancellationRequested)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_activeHoverImage, previewImage))
                {
                    previewImage.IsVisible = false;
                    previewImage.Source = null;
                }
            });
            return;
        }

        Bitmap? bitmap = null;
        lock (sessionBitmaps)
        {
            sessionBitmaps.TryGetValue(framePath, out bitmap);
        }

        if (bitmap == null)
        {
            try
            {
                bitmap = await Task.Run(() => DecodePreviewBitmap(framePath), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (bitmap == null)
                return;

            if (token.IsCancellationRequested)
            {
                bitmap.Dispose();
                return;
            }

            Bitmap? replaced = null;
            lock (sessionBitmaps)
            {
                if (token.IsCancellationRequested)
                {
                    bitmap.Dispose();
                    return;
                }
                if (sessionBitmaps.TryGetValue(framePath, out var existing))
                {
                    replaced = bitmap;
                    bitmap = existing;
                }
                else
                {
                    sessionBitmaps[framePath] = bitmap;
                }
            }
            replaced?.Dispose();
        }

        var frameBitmap = bitmap;
        Dispatcher.UIThread.Post(() =>
        {
            if (!token.IsCancellationRequested && ReferenceEquals(_activeHoverImage, previewImage))
            {
                previewImage.Source = frameBitmap;
                previewImage.IsVisible = true;
            }
        });
    }

    private static Bitmap? DecodePreviewBitmap(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Bitmap.DecodeToWidth(stream, HoverPreviewDecodeWidth);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Serilog.Log.Debug("Could not decode hover preview frame {Path}: {Message}", path, ex.Message);
            return null;
        }
    }

    private void CancelActiveHoverPreview()
    {
        var cts = _activeHoverCts;
        _activeHoverCts = null;
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
        }

        var image = _activeHoverImage;
        _activeHoverImage = null;
        _activeHoverPanel = null;
        _activeHoverVideoId = null;

        if (image != null)
        {
            image.IsVisible = false;
            image.Source = null;
        }

        var bitmaps = _activeHoverBitmaps;
        _activeHoverBitmaps = null;
        if (bitmaps != null)
        {
            Dispatcher.UIThread.Post(() => DisposeBitmaps(bitmaps), DispatcherPriority.Background);
        }
    }

    private static void DisposeBitmaps(Dictionary<string, Bitmap> bitmaps)
    {
        lock (bitmaps)
        {
            foreach (var bmp in bitmaps.Values)
            {
                try { bmp.Dispose(); } catch { }
            }
            bitmaps.Clear();
        }
    }

    private void SidebarHandle_DragDelta(object? sender, VectorEventArgs e)
    {
        SidebarPanel.Width = Math.Clamp(SidebarPanel.Bounds.Width + e.Vector.X, SidebarPanel.MinWidth, SidebarPanel.MaxWidth);
    }

    /// <summary>
    /// A system view in the sidebar changes "Show" too: keep the combo in step.
    /// </summary>
    private void WatchShowChoice()
    {
        if (_watched != null)
            _watched.PropertyChanged -= OnViewModelPropertyChanged;

        _watched = DataContext as LibraryViewModel;
        if (_watched != null)
            _watched.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LibraryViewModel.Show))
            ShowFilters();
    }

    /// <summary>
    /// Shows the filters of the view model in the combos, when the view gets its view model and on every visit.
    /// </summary>
    private void ShowFilters()
    {
        if (DataContext is not LibraryViewModel viewModel)
            return;

        var filter = viewModel switch
        {
            { Show: not LibraryShow.All } => viewModel.Show.ToString(),
            { WatchFilter: not WatchStateFilter.Any } => viewModel.WatchFilter.ToString(),
            { IsFavoritesFilter: true } => "Favorites",
            { IsArchivedFilter: true } => "Archived",
            { IsDownloadedFilter: true } => "Downloaded",
            { IsNotDownloadedFilter: true } => "NotDownloaded",
            { IsLivestreamsFilter: true } => "Livestreams",
            { StatusFilter: { } status } => status.ToString(),
            _ => "All"
        };

        _isShowingFilters = true;
        SelectByTag(StatusFilterComboBox, filter);
        SelectByTag(PageSizeComboBox, viewModel.PageSize.ToString());
        _isShowingFilters = false;
    }

    private void OnFiltersRestored(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, DataContext))
            ShowFilters();
    }

    private void OnPageLoaded(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(sender, DataContext))
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (_scrollViewer != null)
                _scrollViewer.Offset = Vector.Zero;
            if (_galleryScrollViewer != null)
                _galleryScrollViewer.Offset = Vector.Zero;

            if (DataContext is LibraryViewModel { ContinuousScrollMode: true, CanLoadMoreChunks: true } vm &&
                _scrollViewer is { Extent.Height: > 0, Viewport.Height: > 0 } sv &&
                sv.Extent.Height <= sv.Viewport.Height + ContinuousScrollPrefetchThresholdPx)
            {
                _ = vm.LoadNextChunkAsync();
            }
        }, DispatcherPriority.Loaded);
    }

    private static void SelectByTag(ComboBox comboBox, string tag)
    {
        comboBox.SelectedItem = comboBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, tag));
    }

    /// <summary>
    /// Handle status filter selection changes
    /// </summary>
    private void StatusFilterComboBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isShowingFilters || sender is not ComboBox comboBox || DataContext is not LibraryViewModel viewModel)
            return;

        if (comboBox.SelectedItem is not ComboBoxItem selectedItem)
            return;

        // One choice for the combo and the sidebar's system views
        if (System.Enum.TryParse<LibraryShow>(selectedItem.Tag as string, out var show))
            viewModel.ChooseShow(show);
    }

    /// <summary>
    /// Handle page size selection changes
    /// </summary>
    private void PageSizeComboBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isShowingFilters || sender is not ComboBox comboBox || DataContext is not LibraryViewModel viewModel)
            return;

        if (comboBox.SelectedItem is not ComboBoxItem selectedItem)
            return;

        var tag = selectedItem.Tag?.ToString();
        if (!string.IsNullOrEmpty(tag) && int.TryParse(tag, out var pageSize))
        {
            viewModel.PageSize = pageSize;
        }
    }
}
