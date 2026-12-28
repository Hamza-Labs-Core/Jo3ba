using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

public partial class SubscriptionsViewModel
{
    private readonly IDownloadQueueManager? _queue;
    private readonly ISettingsService? _settingsService;
    private bool _suppressSelectionEvents;
    private CancellationTokenSource? _downloadPendingCts;
    public ObservableCollection<SubscriptionCheckProfile> CheckProfiles { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckProfile))]
    private SubscriptionCheckProfile? _selectedCheckProfile;

    [ObservableProperty] private string _checkProfileName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckSelected), nameof(CanExportSelected))]
    private int _selectedCheckCount;

    /// <summary>Ticked channels or playlists can be exported together, even while a check runs.</summary>
    public bool CanExportSelected => SelectedCheckCount > 0;

    public bool CanCheckSelected => SelectedCheckCount > 0 && !IsCheckingSubscriptions && !IsCheckingInProgress;

    public bool CanCheckProfile => SelectedCheckProfile != null && !IsCheckingSubscriptions && !IsCheckingInProgress;

    private void LogSelection(string action, object? source = null) =>
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = action, Source = source, SelectedCheckCount, ProfileId = SelectedCheckProfile?.Id });

    private void SyncCheckProfilesFromSettings()
    {
        if (_settings == null)
            return;

        var configured = _settings.SubscriptionCheckProfiles ?? [];
        if (configured.Count == CheckProfiles.Count &&
            configured.Zip(CheckProfiles).All(pair => pair.First.Id == pair.Second.Id && pair.First.Name == pair.Second.Name &&
                (pair.First.ChannelIds ?? []).SequenceEqual(pair.Second.ChannelIds ?? []) &&
                (pair.First.PlaylistIds ?? []).SequenceEqual(pair.Second.PlaylistIds ?? []) &&
                (pair.First.FolderIds ?? []).SequenceEqual(pair.Second.FolderIds ?? [])))
        {
            return;
        }

        var selectedId = SelectedCheckProfile?.Id;
        CheckProfiles.Clear();
        foreach (var profile in configured)
            CheckProfiles.Add(profile);

        SelectedCheckProfile = selectedId == null ? null : CheckProfiles.FirstOrDefault(p => p.Id == selectedId);
    }

    private void ReplaceRows(IEnumerable<Channel> channels, IEnumerable<Playlist> playlists, IReadOnlyList<Folder> folders)
    {
        var channelIds = Channels.Where(c => c.IsCheckedForRun).Select(c => c.Id).ToHashSet();
        var playlistIds = Playlists.Where(p => p.IsCheckedForRun).Select(p => p.Id).ToHashSet();
        foreach (var row in Channels.Cast<ObservableObject>().Concat(Playlists))
            row.PropertyChanged -= RowChanged;

        Channels = new(SubscriptionRows.KeepUnchanged(Channels, channels, c => c.Id));
        Playlists = new(SubscriptionRows.KeepUnchanged(Playlists, playlists, p => p.Id));
        foreach (var channel in Channels)
            channel.IsCheckedForRun = channelIds.Contains(channel.Id);
        foreach (var playlist in Playlists)
            playlist.IsCheckedForRun = playlistIds.Contains(playlist.Id);
        ReplaceFolderRows(folders);
        CountTicks();
        foreach (var row in Channels.Cast<ObservableObject>().Concat(Playlists))
            row.PropertyChanged += RowChanged;
    }

    private void RowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_suppressSelectionEvents || e.PropertyName != nameof(Channel.IsCheckedForRun))
            return;
        CountTicks();
    }

    private void CountTicks() => SelectedCheckCount = Channels.Count(c => c.IsCheckedForRun) + Playlists.Count(p => p.IsCheckedForRun)
        + LibraryFolderRows.Count(f => f.IsCheckedForRun);

    private bool _lastCheckProfileRestored;

    /// <summary>Chooses the check profile chosen last again, once the first rows are there to tick.</summary>
    private void RestoreLastCheckProfile()
    {
        if (_lastCheckProfileRestored)
            return;
        _lastCheckProfileRestored = true;
        if (SelectedCheckProfile == null && _settings?.LastCheckProfileId is { } id)
            SelectedCheckProfile = CheckProfiles.FirstOrDefault(p => p.Id == id);
    }

    [RelayCommand]
    private void SelectAll() => SetSelection(true);

    [RelayCommand]
    private void SelectNone() => SetSelection(false);

    private void SetSelection(bool select, SubscriptionCheckProfile? profile = null)
    {
        var channels = profile != null ? (profile.ChannelIds ?? []).ToHashSet() : null;
        var playlists = profile != null ? (profile.PlaylistIds ?? []).ToHashSet() : null;
        var folders = (profile?.FolderIds ?? []).ToHashSet();
        _suppressSelectionEvents = true;
        try
        {
            foreach (var channel in Channels)
                channel.IsCheckedForRun = channels?.Contains(channel.Id) ?? select;
            foreach (var playlist in Playlists)
                playlist.IsCheckedForRun = playlists?.Contains(playlist.Id) ?? select;
            // Tick All ticks every channel and playlist, so the folders they are in add nothing to it
            foreach (var folder in LibraryFolderRows)
                folder.IsCheckedForRun = folders.Contains(folder.Id);
        }
        finally
        {
            _suppressSelectionEvents = false;
        }

        CountTicks();
        LogSelection(profile != null ? "ApplyCheckProfile" : select ? "SelectAll" : "SelectNone");
    }

    partial void OnSelectedCheckProfileChanged(SubscriptionCheckProfile? value)
    {
        if (value == null)
            return;
        SetSelection(false, value);
        if (_settings != null && _settings.LastCheckProfileId != value.Id)
        {
            _settings.LastCheckProfileId = value.Id;
            _ = SaveLastCheckProfileAsync();
        }
    }

    private async Task SaveLastCheckProfileAsync()
    {
        try
        {
            if (_settingsService != null)
                await _settingsService.SaveSettingsAsync(_settings!);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not save which check profile was chosen last");
        }
    }

    [RelayCommand]
    private Task CheckSelectedAsync()
    {
        if (IsCheckingSubscriptions || IsCheckingInProgress)
        {
            _logger.LogWarning("CheckSelected ignored while a subscription check is already running.");
            return Task.CompletedTask;
        }

        LogSelection("CheckSelected");
        return RunTickedAsync(download: false);
    }

    /// <summary>
    /// Checks the ticked channels and playlists, and those in the ticked folders, and queues what each check finds (Tartube's "Download" of the
    /// channels marked for downloading). "Don't check" leaves one out; "Don't download" checks it without queueing.
    /// </summary>
    [RelayCommand]
    private Task DownloadSelectedAsync()
    {
        if (IsCheckingSubscriptions || IsCheckingInProgress)
        {
            _logger.LogWarning("DownloadSelected ignored while a subscription check is already running.");
            return Task.CompletedTask;
        }

        LogSelection("DownloadSelected");
        return RunTickedAsync(download: true);
    }

    [RelayCommand]
    private Task CheckProfileAsync()
    {
        if (SelectedCheckProfile == null)
            return Task.CompletedTask;

        if (IsCheckingSubscriptions || IsCheckingInProgress)
        {
            _logger.LogWarning("CheckProfile ignored while a subscription check is already running. ProfileId={ProfileId}",
                SelectedCheckProfile.Id);
            return Task.CompletedTask;
        }

        LogSelection("CheckProfile");
        SetSelection(false, SelectedCheckProfile);
        if (SelectedCheckCount == 0)
        {
            _logger.LogWarning("CheckProfile had no remaining subscribed items. ProfileId={ProfileId}, ProfileName={ProfileName}",
                SelectedCheckProfile.Id, SelectedCheckProfile.Name);
            _ = ShowCheckStatusAsync(Loc.T("Subscriptions.NoSubscriptionsFromThisProfile"));
            return Task.CompletedTask;
        }

        return CheckSelectedAsync();
    }

    [RelayCommand]
    private async Task SaveCheckProfileAsync()
    {
        var name = CheckProfileName.Trim();
        LogSelection("SaveCheckProfile");
        if (name.Length == 0 || SelectedCheckCount == 0)
        {
            _logger.LogWarning("SaveCheckProfile rejected: NameLength={NameLength}, SelectedCheckCount={Count}",
                name.Length, SelectedCheckCount);
            _ = ShowCheckStatusAsync(Loc.T("Subscriptions.SelectSubscriptionsAndEnterA"));
            return;
        }
        if (CheckProfiles.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            _logger.LogWarning("SaveCheckProfile rejected: duplicate profile name '{ProfileName}'", name);
            _ = ShowCheckStatusAsync(Loc.T("Subscriptions.ThatCheckProfileNameIs"));
            return;
        }
        var profile = new SubscriptionCheckProfile(Guid.NewGuid(), name,
            Channels.Where(c => c.IsCheckedForRun).Select(c => c.Id).ToList(),
            Playlists.Where(p => p.IsCheckedForRun).Select(p => p.Id).ToList(),
            TickedFolderIds());
        if (await PersistProfilesAsync([.. CheckProfiles, profile], profile.Id))
        {
            CheckProfiles.Add(profile);
            SelectedCheckProfile = profile;
            CheckProfileName = string.Empty;
            _logger.LogInformation("Saved check profile {ProfileId} ('{ProfileName}'): Channels={ChannelCount}, Playlists={PlaylistCount}, Folders={FolderCount}",
                profile.Id, profile.Name, profile.ChannelIds.Count, profile.PlaylistIds.Count, profile.FolderIds?.Count ?? 0);
        }
    }

    [RelayCommand]
    private async Task DeleteCheckProfileAsync()
    {
        if (SelectedCheckProfile is not { } profile)
            return;
        LogSelection("DeleteCheckProfile");
        if (await PersistProfilesAsync(CheckProfiles.Where(p => p.Id != profile.Id).ToList(), null))
        {
            SelectedCheckProfile = null;
            CheckProfiles.Remove(profile);
            _logger.LogInformation("Deleted check profile {ProfileId} ('{ProfileName}')", profile.Id, profile.Name);
        }
    }

    private async Task<bool> PersistProfilesAsync(List<SubscriptionCheckProfile> profiles, Guid? chosen)
    {
        if (_settings == null)
        {
            _logger.LogWarning("PersistProfilesAsync skipped: AppSettings unavailable.");
            return false;
        }
        var (previous, previouslyChosen) = (_settings.SubscriptionCheckProfiles, _settings.LastCheckProfileId);
        try
        {
            _settings.SubscriptionCheckProfiles = profiles;
            _settings.LastCheckProfileId = chosen;
            if (_settingsService != null)
                await _settingsService.SaveSettingsAsync(_settings);
            return true;
        }
        catch (Exception ex)
        {
            _settings.SubscriptionCheckProfiles = previous;
            _settings.LastCheckProfileId = previouslyChosen;
            _logger.LogError(ex, "Could not save check profiles");
            _ = ShowCheckStatusAsync(Loc.T("Subscriptions.CouldNotSaveCheckProfiles"));
            return false;
        }
    }

    [RelayCommand]
    private async Task DownloadPendingAsync(object? row)
    {
        if (_queue == null)
        {
            _logger.LogWarning("DownloadPending skipped: queue manager unavailable.");
            return;
        }

        var channelId = (row as Channel)?.Id;
        var playlistId = (row as Playlist)?.Id;
        LogSelection("DownloadPending", new { ChannelId = channelId, PlaylistId = playlistId });

        // "Don't download" works as in Tartube: nothing of it downloads until the switch is off again
        if (row is Channel { DontDownload: true } or Playlist { DontDownload: true })
        {
            var name = (row as Channel)?.Name ?? (row as Playlist)?.Name;
            _logger.LogInformation("DownloadPending skipped for {Name}: Don't download is on", name ?? "(unknown)");
            _ = ShowCheckStatusAsync(Loc.F("Subscriptions.DontDownloadIsOnFor", name));
            return;
        }

        // Videos of a source that adds none to the library are not pending: it is listed, and what it has is queued
        var unlisted = await DownloadUnlistedAsync(row);

        _downloadPendingCts?.Cancel();
        _downloadPendingCts?.Dispose();
        var cts = new CancellationTokenSource();
        _downloadPendingCts = cts;
        var ct = cts.Token;

        try
        {
            var items = row is FolderRows folder
                ? await GetPendingOfFolderAsync(folder)
                : await _subscriptionService.GetPendingDownloadsAsync(channelId, playlistId);
            ct.ThrowIfCancellationRequested();

            var limits = _settings == null ? BatchLimits.None : BatchLimits.FromSettings(_settings);
            if (items.Count == 0 && unlisted)
                return;
            if (items.Count == 0)
            {
                await RefreshAsync();
                _logger.LogInformation("DownloadPending found 0 pending videos for ChannelId={ChannelId}, PlaylistId={PlaylistId}",
                    channelId ?? 0, playlistId ?? 0);
                _ = ShowCheckStatusAsync(Loc.T("Subscriptions.NoDownloadsPending"));
                return;
            }
            if (!limits.IsOff)
            {
                var batch = await _queue.AddBatchToQueueAsync(items, limits);
                _logger.LogInformation("DownloadPending batch queued {Queued} of {Total} videos ({Limits})",
                    batch.Queued, items.Count, limits.Describe());
                _ = ShowCheckStatusAsync(Loc.F("Subscriptions.QueuedOfVideos", batch.Queued, items.Count, limits.Describe()));
                return;
            }

            var activeUrls = (_queue.QueueItems ?? [])
                .Where(q => q.Status is Models.DownloadStatus.Queued or Models.DownloadStatus.Downloading or Models.DownloadStatus.Paused)
                .Select(q => q.Url)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var queued = 0;
            var alreadyQueued = 0;
            var failed = 0;
            foreach (var item in items)
            {
                ct.ThrowIfCancellationRequested();
                if (!activeUrls.Add(item.Url))
                {
                    alreadyQueued++;
                    continue;
                }

                try
                {
                    await _queue.RemoveEndedAsync(item.Url);
                    await _queue.AddToQueueAsync(item.Url, Models.DownloadPriority.Normal, item.VpnRoute, item.ProfileId);
                    queued++;
                }
                catch (Exception ex)
                {
                    failed++;
                    _logger.LogError(ex, "Could not queue pending video {Url}", item.Url);
                }
            }

            _logger.LogInformation("DownloadPending finished: Queued={Queued}, AlreadyQueued={AlreadyQueued}, Failed={Failed}, Total={Total}",
                queued, alreadyQueued, failed, items.Count);

            var summary = alreadyQueued > 0
                ? Loc.F("Subscriptions.QueuedOfPendingVideosAlready", queued, items.Count, alreadyQueued)
                : Loc.F("Subscriptions.QueuedOfPendingVideos", queued, items.Count);
            _ = ShowCheckStatusAsync(summary);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("DownloadPending cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not queue pending subscription downloads");
            _ = ShowCheckStatusAsync(Loc.T("Subscriptions.CouldNotQueueAllPending"));
        }
        finally
        {
            if (ReferenceEquals(_downloadPendingCts, cts))
                _downloadPendingCts = null;
            cts.Dispose();
        }
    }
}
