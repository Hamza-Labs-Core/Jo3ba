using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Add Download opened by the user takes the video link that was copied and shows which video it is. Nothing else looks
/// at the clipboard, unless watching it is turned on in Settings → General.
/// </summary>
public partial class MainWindowViewModel
{
    /// <summary>The title of the copied link's video, or null while there is none to show.</summary>
    [ObservableProperty]
    private string? _linkPreviewTitle;

    /// <summary>Its channel and length.</summary>
    [ObservableProperty]
    private string? _linkPreviewDetails;

    /// <summary>Its picture; empty when it was looked up through the VPN, as pictures are loaded without it.</summary>
    [ObservableProperty]
    private string? _linkPreviewThumbnail;

    [ObservableProperty]
    private bool _isLoadingLinkPreview;

    private CancellationTokenSource? _linkPreview;
    private string? _previewedUrl;

    /// <summary>Done when the copied link is in the box and its video is shown.</summary>
    internal Task CopiedLinkTaken { get; private set; } = Task.CompletedTask;

    private async Task TakeCopiedLinkAsync()
    {
        if (_clipboardMonitorService == null)
            return;

        try
        {
            var link = await _clipboardMonitorService.ReadLinkAsync();
            // Something may have been typed, or the dialog closed, while the clipboard was read
            if (link == null || !IsAddDownloadDialogOpen || !string.IsNullOrEmpty(NewDownloadUrl))
                return;

            _logger.LogInformation("Add Download takes the copied link: {Type} - {Url}", link.UrlType, link.NormalizedUrl);
            NewDownloadUrl = link.NormalizedUrl;
            if (link.UrlType is UrlType.Video or UrlType.Short or UrlType.LiveStream)
                await PreviewLinkAsync(link.NormalizedUrl);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Add Download could not take the copied link: {Error}", ex.Message);
        }
    }

    private async Task PreviewLinkAsync(string url)
    {
        using var preview = new CancellationTokenSource();
        _linkPreview = preview;
        _previewedUrl = url;
        IsLoadingLinkPreview = true;
        try
        {
            var item = new DownloadItem { Url = url, VpnRoute = VpnRoutes.Selection(SelectedVpnRoute), SkipLibrary = SkipLibrary };
            var video = await _downloadService.FetchVideoInfoAsync(item, preview.Token);
            if (video == null || preview.IsCancellationRequested)
                return;

            LinkPreviewThumbnail = item.ThumbnailUrl;
            var length = video.Duration is > 0 and var seconds ? TimeSpan.FromSeconds((double)seconds) : (TimeSpan?)null;
            LinkPreviewDetails = string.Join(" · ", new[]
            {
                video.Uploader, length?.ToString(length.Value.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss")
            }.Where(part => !string.IsNullOrWhiteSpace(part)));
            LinkPreviewTitle = item.Title;
        }
        finally
        {
            if (_linkPreview == preview)
            {
                _linkPreview = null;
                IsLoadingLinkPreview = false;
            }
        }
    }

    private void ClearLinkPreview()
    {
        _linkPreview?.Cancel();
        _linkPreview = null;
        _previewedUrl = null;
        IsLoadingLinkPreview = false;
        LinkPreviewTitle = LinkPreviewDetails = LinkPreviewThumbnail = null;
    }

    partial void OnIsAddDownloadDialogOpenChanged(bool value)
    {
        if (!value)
            ClearLinkPreview();
    }
}
