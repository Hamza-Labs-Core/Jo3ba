using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Drop zones (Tartube's drop zones of Classic Mode): places on the main window that queue the links dropped on
/// them at once, each with its own download profile and folder. Made in Settings → Downloads; shown while links are
/// dragged over the window.
/// </summary>
public partial class MainWindowViewModel
{
    /// <summary>The zones being edited in Settings → Downloads, one row each.</summary>
    public ObservableCollection<DropZoneRow> DropZoneRows { get; } = [];

    /// <summary>The profiles a zone can use: "Use settings", then every profile.</summary>
    [ObservableProperty]
    private IReadOnlyList<ProfileChoice> _dropZoneProfiles = [ProfileChoice.UseSettings];

    /// <summary>Whether the zones are shown on the drop overlay: links are dragged over the window and zones exist.</summary>
    public bool ShowDropZones => IsUrlDragOver && !IsFileDrag && DropZoneRows.Count > 0;

    /// <summary>What the last drop on a zone did, for the status line and the tests.</summary>
    [ObservableProperty]
    private string? _dropZoneMessage;

    partial void OnIsUrlDragOverChanged(bool value) => OnPropertyChanged(nameof(ShowDropZones));

    /// <summary>Reads the zones from Settings again (when Settings opens, and after its Downloads page is reset).</summary>
    internal void RefreshDropZones()
    {
        DropZoneRows.Clear();
        foreach (var zone in Settings.Download?.DropZones ?? [])
            DropZoneRows.Add(new DropZoneRow(this, zone));
        OnPropertyChanged(nameof(ShowDropZones));
        _ = LoadDropZoneProfilesAsync();
    }

    private async Task LoadDropZoneProfilesAsync()
    {
        DropZoneProfiles = await ProfileChoice.LoadAsync(_profilesService, _logger);
        foreach (var row in DropZoneRows)
            row.RefreshProfile();
    }

    /// <summary>Adds a zone named "Drop zone N", using Settings, into the download folder.</summary>
    [RelayCommand]
    private void AddDropZone()
    {
        Settings.Download ??= new DownloadSettings();
        var zone = new DropZone { Name = Loc.F("DropZones.DefaultName", DropZoneRows.Count + 1) };
        Settings.Download.DropZones.Add(zone);
        DropZoneRows.Add(new DropZoneRow(this, zone));
        OnPropertyChanged(nameof(ShowDropZones));
        _logger.LogInformation("Drop zone added: {Zone} ({ZoneId})", zone.Name, zone.Id);
        _ = SettingsScreen.CheckForChangesAsync();
    }

    [RelayCommand]
    private void RemoveDropZone(DropZoneRow? row)
    {
        if (row == null)
            return;
        Settings.Download?.DropZones.RemoveAll(z => z.Id == row.Id);
        DropZoneRows.Remove(row);
        OnPropertyChanged(nameof(ShowDropZones));
        _logger.LogInformation("Drop zone removed: {Zone} ({ZoneId})", row.Name, row.Id);
        _ = SettingsScreen.CheckForChangesAsync();
    }

    /// <summary>The zone in Settings with this id, or null when it was removed.</summary>
    internal DropZone? FindDropZone(string id) => Settings.Download?.DropZones.FirstOrDefault(z => z.Id == id);

    /// <summary>
    /// Links dropped on a zone: each is queued at once with the zone's profile and folder; the queue shows them.
    /// A zone whose profile was deleted queues with Settings.
    /// </summary>
    public async Task<int> DropOnZoneAsync(IReadOnlyList<string> urls, string zoneId)
    {
        IsUrlDragOver = false;
        var zone = FindDropZone(zoneId);
        if (zone == null || urls.Count == 0 || _downloadQueueManager == null)
        {
            _logger.LogWarning("Links dropped on a drop zone that is gone ({ZoneId}); {Count} links not queued", zoneId, urls.Count);
            return 0;
        }

        // Before the profiles are read (only "Use settings" is listed), the zone's profile is taken as it is
        var profilesKnown = DropZoneProfiles.Count > 1;
        var profileId = zone.ProfileId is { } id && (!profilesKnown || DropZoneProfiles.Any(p => p.Id == id)) ? zone.ProfileId : null;
        if (zone.ProfileId != null && profileId == null)
            _logger.LogWarning("Drop zone {Zone}: its profile {ProfileId} is gone; queueing with Settings", zone.Name, zone.ProfileId);
        var folder = string.IsNullOrWhiteSpace(zone.Folder) ? null : zone.Folder.Trim();
        var queued = 0;
        var there = 0;
        foreach (var url in urls)
        {
            try
            {
                if (_downloadQueueManager.IsInQueue(url))
                {
                    there++;
                    continue;
                }

                await _downloadQueueManager.RemoveEndedAsync(url);
                await _downloadQueueManager.AddToQueueAsync(url, DownloadPriority.Normal, null, profileId, null, false, folder);
                queued++;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Drop zone {Zone}: could not queue {Url}", zone.Name, url);
            }
        }

        _logger.LogInformation("Drop zone {Zone}: queued {Queued} of {Count} links, {There} were in the queue, Profile={ProfileId}, Folder={Folder}",
            zone.Name, queued, urls.Count, there, profileId?.ToString() ?? "settings", folder ?? "(download folder)");
        DropZoneMessage = Loc.Join(" ", new[]
        {
            queued > 0 || there == 0 ? Loc.F("DropZones.Queued", queued, zone.Name) + (there > 0 ? "." : string.Empty) : null,
            there == 1 && queued == 0 ? Loc.T("Queue.AlreadyInTheQueue") : there > 0 ? Loc.F("CustomDownloads.AlreadyQueued", there) : null
        }.OfType<string>());
        NavigateToQueue();
        return queued;
    }

    /// <summary>For the command line, which cannot drag: drops the links (one per line) on the zone with this name.</summary>
    [RelayCommand]
    private async Task DropLinksOnZoneAsync(string? request)
    {
        // "Zone name|https://a https://b"
        var parts = (request ?? string.Empty).Split('|', 2);
        var zone = DropZoneRows.FirstOrDefault(r => string.Equals(r.Name, parts[0].Trim(), StringComparison.OrdinalIgnoreCase));
        if (zone == null || parts.Length < 2)
            return;
        await DropOnZoneAsync(UrlDropParser.ExtractAll(parts[1], null), zone.Id);
    }
}

/// <summary>A drop zone as Settings → Downloads edits it; every change goes straight to the zone in Settings.</summary>
public partial class DropZoneRow : ShownObject
{
    private readonly MainWindowViewModel _owner;

    public DropZoneRow(MainWindowViewModel owner, DropZone zone)
    {
        _owner = owner;
        Id = zone.Id;
        _name = zone.Name;
        _folder = zone.Folder ?? string.Empty;
        _profile = owner.DropZoneProfiles.FirstOrDefault(p => p.Id == zone.ProfileId) ?? ProfileChoice.UseSettings;
    }

    public string Id { get; }

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private string _folder;

    [ObservableProperty]
    private ProfileChoice? _profile;

    /// <summary>The profiles to pick from.</summary>
    public IReadOnlyList<ProfileChoice> Profiles => _owner.DropZoneProfiles;

    /// <summary>Picks the zone's profile again once the profiles are loaded.</summary>
    internal void RefreshProfile()
    {
        OnPropertyChanged(nameof(Profiles));
        var id = _owner.FindDropZone(Id)?.ProfileId;
        // Only shows the profile: a zone whose profile is gone keeps its id until the user picks another
        _refreshing = true;
        try
        {
            Profile = _owner.DropZoneProfiles.FirstOrDefault(p => p.Id == id) ?? ProfileChoice.UseSettings;
        }
        finally
        {
            _refreshing = false;
        }
    }

    private bool _refreshing;

    partial void OnNameChanged(string value) => Edit(zone => zone.Name = value.Trim());

    partial void OnFolderChanged(string value) => Edit(zone => zone.Folder = string.IsNullOrWhiteSpace(value) ? null : value.Trim());

    partial void OnProfileChanged(ProfileChoice? value)
    {
        if (value != null && !_refreshing)
            Edit(zone => zone.ProfileId = value.Id);
    }

    private void Edit(Action<DropZone> change)
    {
        if (_owner.FindDropZone(Id) is { } zone)
        {
            change(zone);
            _ = _owner.SettingsScreen.CheckForChangesAsync();
        }
    }
}
