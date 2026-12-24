using System;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// "Refresh metadata of all videos" on a channel: asked with the count first, then run as one operation, then its
/// result.
/// </summary>
public partial class SubscriptionsViewModel
{
    private IVideoRepository? _refreshVideos;
    private IMetadataRefreshService? _metadataRefresh;
    private int[] _videosToRefresh = [];

    internal IVideoRepository? RefreshVideos
    {
        get => _refreshVideos ??= App.ServiceProvider?.GetService<IVideoRepository>();
        set => _refreshVideos = value;
    }

    internal IMetadataRefreshService? MetadataRefresh
    {
        get => _metadataRefresh ??= App.ServiceProvider?.GetService<IMetadataRefreshService>();
        set => _metadataRefresh = value;
    }

    /// <summary>The channel whose videos' metadata is refreshed (asked, running or done).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMetadataRefreshOpen))]
    private Channel? _metadataRefreshChannel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMetadataRefreshAsking))]
    [NotifyPropertyChangedFor(nameof(HasMetadataRefreshResult))]
    private bool _isMetadataRefreshRunning;

    /// <summary>"Refresh the metadata of all 37 videos of …?", "Refreshing…" or the result.</summary>
    [ObservableProperty]
    private string _metadataRefreshText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMetadataRefreshAsking))]
    [NotifyPropertyChangedFor(nameof(HasMetadataRefreshResult))]
    private string? _metadataRefreshResult;

    public bool IsMetadataRefreshOpen => MetadataRefreshChannel != null;

    public bool IsMetadataRefreshAsking => !IsMetadataRefreshRunning && MetadataRefreshResult == null;

    public bool HasMetadataRefreshResult => MetadataRefreshResult != null;

    [RelayCommand]
    private async Task RefreshChannelMetadataAsync(Channel? channel)
    {
        if (channel == null || RefreshVideos is not { } videos)
            return;

        var all = (await videos.GetByChannelIdAsync(channel.Id)).ToList();
        _videosToRefresh = all.Select(v => v.Id).ToArray();
        var downloaded = all.Count(v => !string.IsNullOrEmpty(v.FilePath));
        _logger.LogInformation("Refresh metadata of channel {Channel} asked: {Count} videos ({Downloaded} downloaded)", channel.Name, all.Count, downloaded);

        MetadataRefreshResult = null;
        MetadataRefreshText = all.Count == 0
            ? Loc.F("Subscriptions.HasNoVideosInTheLibrary", channel.Name)
            : Loc.F("Subscriptions.RefreshTheMetadataOfAll", all.Count, channel.Name, downloaded);
        MetadataRefreshChannel = channel;
    }

    [RelayCommand]
    private async Task ConfirmChannelMetadataRefreshAsync()
    {
        var channel = MetadataRefreshChannel;
        if (channel == null || _videosToRefresh.Length == 0 || IsMetadataRefreshRunning)
            return;

        if (MetadataRefresh is not { } refresh)
        {
            _logger.LogError("Metadata refresh is not available");
            return;
        }

        IsMetadataRefreshRunning = true;
        MetadataRefreshText = Loc.F("Subscriptions.RefreshingTheMetadataOfVideos", _videosToRefresh.Length, channel.Name);
        try
        {
            var result = await refresh.RefreshAsync(_videosToRefresh, channel.Name);
            await CacheAndPersistChannelMediaAsync(channel, forceRefresh: false);
            MetadataRefreshText = Loc.Shown(result.Summary);
            MetadataRefreshResult = Loc.Shown(result.Details);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Metadata refresh of channel {Channel} failed", channel.Name);
            MetadataRefreshText = Loc.F("Library.CouldNotRefreshTheMetadata", ex.Message);
            MetadataRefreshResult = ex.ToString();
        }
        finally
        {
            IsMetadataRefreshRunning = false;
        }
    }

    [RelayCommand]
    private void CloseChannelMetadataRefresh()
    {
        if (IsMetadataRefreshRunning)
            return;

        MetadataRefreshChannel = null;
        MetadataRefreshResult = null;
        _videosToRefresh = [];
    }
}
