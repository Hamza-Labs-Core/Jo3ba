using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Custom downloads (Tartube's custom downloads, DL58): named ways of downloading, made in Settings → Downloads and run
/// from the menus of channels, playlists and library folders. Running one opens a small chooser that lists them.
/// </summary>
public partial class MainWindowViewModel
{
    // ===== Settings → Downloads → Custom downloads =====

    /// <summary>The custom downloads being edited in Settings → Downloads, one row each.</summary>
    public ObservableCollection<CustomDownloadRow> CustomDownloadRows { get; } = [];

    /// <summary>The profiles a custom download can use: "Use settings", then every profile.</summary>
    [ObservableProperty]
    private IReadOnlyList<ProfileChoice> _customDownloadProfiles = [ProfileChoice.UseSettings];

    /// <summary>The mirrors a custom download can download from first: the active one, then each one of Settings → Network.</summary>
    [ObservableProperty]
    private IReadOnlyList<MirrorChoice> _customDownloadMirrors = [MirrorChoice.Active];

    /// <summary>Reads the custom downloads from Settings again (when Settings opens).</summary>
    internal void RefreshCustomDownloads()
    {
        CustomFileMessage = null;
        CustomDownloadMirrors = MirrorChoices();
        CustomDownloadRows.Clear();
        foreach (var set in Settings.CustomDownloads ?? [])
            CustomDownloadRows.Add(new CustomDownloadRow(this, set));
        _ = LoadCustomDownloadProfilesAsync();
    }

    private IReadOnlyList<MirrorChoice> MirrorChoices() =>
        [MirrorChoice.Active, .. (Settings.Mirror?.Instances ?? []).Select(m => new MirrorChoice(m.Id, m.Name))];

    /// <summary>Settings closed: the Schedules tab shows the custom downloads as they are now.</summary>
    partial void OnIsSettingsOverlayVisibleChanged(bool value)
    {
        if (!value)
            Schedules?.RefreshCustomDownloads();
    }

    [ObservableProperty]
    private string? _customFileMessage;

    [RelayCommand]
    private async Task ExportCustomDownloadAsync(CustomDownloadRow? row)
    {
        if (row == null || FindCustomDownload(row.Id) is not { } set)
            return;
        CustomFileMessage = null;
        try
        {
            var profile = set.ProfileId is { } id && _profilesService != null
                ? (await _profilesService.GetAllProfilesAsync()).FirstOrDefault(p => p.Id == id)
                : null;
            var mirror = Settings.Mirror?.Instances?.FirstOrDefault(m => m.Id == set.MirrorId);
            var json = SavedOptionFiles.Export(set, profile?.Name, mirror?.Name, profile, mirror);
            var path = await SavedOptionFiles.PickAsync(Loc.T("OptionFile.ExportCustom"), "custom-download.json");
            if (string.IsNullOrWhiteSpace(path))
                return;
            await SavedOptionFiles.SaveAsync(path, json);
            CustomFileMessage = Loc.F("OptionFile.Exported", set.Name);
            if (profile != null && ProfilePortabilityService.LeftOutOfExport([profile]) is { } leftOut)
                CustomFileMessage += Environment.NewLine + leftOut;
        }
        catch (Exception ex)
        {
            CustomFileMessage = Loc.F("Library.ExportFailed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ImportCustomDownloadAsync()
    {
        CustomFileMessage = null;
        try
        {
            var path = await SavedOptionFiles.PickAsync(Loc.T("OptionFile.ImportCustom"));
            if (string.IsNullOrWhiteSpace(path))
                return;
            var json = await SavedOptionFiles.LoadAsync(path);
            var (set, notes) = await SavedOptionFiles.ImportCustomAsync(json, Settings, _profilesService);
            // The lists have to have the new profile and mirror before the row picks them
            CustomDownloadMirrors = MirrorChoices();
            SettingsScreen.Mirrors.RefreshFromSettings();
            await LoadCustomDownloadProfilesAsync();
            await DownloadProfiles.LoadAsync();
            Settings.CustomDownloads ??= [];
            Settings.CustomDownloads.Add(set);
            CustomDownloadRows.Add(new CustomDownloadRow(this, set));
            await SettingsScreen.CheckForChangesAsync();
            CustomFileMessage = Loc.Join(Environment.NewLine, notes.Prepend(Loc.F("OptionFile.Imported", set.Name)));
            _logger.LogInformation("Custom download imported: {Name} ({Id}), Profile={Profile}, Mirror={Mirror}, Notes={Notes}",
                set.Name, set.Id, set.ProfileId?.ToString() ?? "(own)", set.MirrorId ?? "(none)", notes);
        }
        catch (Exception ex)
        {
            CustomFileMessage = Loc.F("DataTransfer.TheImportFailed", ex.Message);
        }
    }

    private async Task LoadCustomDownloadProfilesAsync()
    {
        CustomDownloadProfiles = await ProfileChoice.LoadAsync(_profilesService, _logger);
        foreach (var row in CustomDownloadRows)
            row.RefreshChoices();
    }

    /// <summary>Adds a custom download named "Custom download N" that checks first and downloads like Settings.</summary>
    [RelayCommand]
    private void AddCustomDownload()
    {
        Settings.CustomDownloads ??= [];
        var set = new CustomDownload { Name = Loc.F("CustomDownloads.DefaultName", CustomDownloadRows.Count + 1) };
        Settings.CustomDownloads.Add(set);
        CustomDownloadRows.Add(new CustomDownloadRow(this, set));
        _logger.LogInformation("Custom download added: {Name} ({Id})", set.Name, set.Id);
        _ = SettingsScreen.CheckForChangesAsync();
    }

    [RelayCommand]
    private void RemoveCustomDownload(CustomDownloadRow? row)
    {
        if (row == null)
            return;
        Settings.CustomDownloads?.RemoveAll(c => c.Id == row.Id);
        CustomDownloadRows.Remove(row);
        _logger.LogInformation("Custom download removed: {Name} ({Id})", row.Name, row.Id);
        _ = SettingsScreen.CheckForChangesAsync();
    }

    /// <summary>The custom download in Settings with this id, or null when it was removed.</summary>
    internal CustomDownload? FindCustomDownload(string id) => Settings.CustomDownloads?.FirstOrDefault(c => c.Id == id);

    // ===== Running one: the chooser =====

    private ISubscriptionService? _customDownloadSubscriptions;
    private IChannelCheckRunner? _customDownloadChecks;
    private CustomDownloadTargets? _customDownloadTargets;

    /// <summary>What runs a custom download; made when first needed. Tests set their own.</summary>
    internal CustomDownloadRunner? CustomDownloadRunner { get; set; }

    [ObservableProperty]
    private bool _isCustomDownloadOpen;

    /// <summary>What the chooser runs on: "Seeded channel", "3 channels and playlists" or a library folder's name.</summary>
    [ObservableProperty]
    private string _customDownloadTarget = string.Empty;

    /// <summary>The custom downloads to pick from.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoCustomDownloads))]
    private IReadOnlyList<CustomDownload> _customDownloadChoices = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCustomDownloadCommand))]
    private CustomDownload? _selectedCustomDownload;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCustomDownloadCommand))]
    private bool _isCustomDownloadRunning;

    /// <summary>What the last run did, or is doing.</summary>
    [ObservableProperty]
    private string? _customDownloadMessage;

    /// <summary>No custom download is made yet: the chooser says where to make one.</summary>
    public bool HasNoCustomDownloads => CustomDownloadChoices.Count == 0;

    /// <summary>Hooks the menus of Subscriptions and of the library folders to the chooser.</summary>
    private void HookCustomDownloads(ISubscriptionService subscriptions, IChannelCheckRunner? checks)
    {
        _customDownloadSubscriptions = subscriptions;
        _customDownloadChecks = checks;
        _subscriptionsViewModel.CustomDownloadRequested += OpenCustomDownload;
        _libraryViewModel.CustomDownloadRequested += OpenCustomDownload;
        if (_libraryViewModel.FolderTreeViewModel is { } tree)
            tree.CustomDownloadRequested += (_, folder) => OpenCustomDownload(CustomDownloadTargets.Folder(folder.Id), folder.Name);
    }

    /// <summary>
    /// Opens the chooser for these channels, playlists or library folders. While a custom download runs it shows that
    /// run, with its target and message, until it ends.
    /// </summary>
    public void OpenCustomDownload(CustomDownloadTargets targets, string name)
    {
        if (IsCustomDownloadRunning)
        {
            IsCustomDownloadOpen = true;
            _logger.LogInformation("Custom download chooser asked for {Target} while the one of {Running} runs", name, CustomDownloadTarget);
            return;
        }

        _customDownloadTargets = targets;
        CustomDownloadTarget = name;
        CustomDownloadChoices = (Settings.CustomDownloads ?? []).Where(c => !string.IsNullOrWhiteSpace(c.Name)).ToList();
        SelectedCustomDownload = CustomDownloadChoices.FirstOrDefault(c => c.Id == SelectedCustomDownload?.Id) ?? CustomDownloadChoices.FirstOrDefault();
        CustomDownloadMessage = null;
        IsCustomDownloadOpen = true;
        _logger.LogInformation("Custom download chooser opened for {Target}: All={All}, Channels={Channels}, Playlists={Playlists}, Folders={Folders}, Sets={Sets}",
            name, targets.IsAll, targets.ChannelIds.Count, targets.PlaylistIds.Count, targets.FolderIds.Count, CustomDownloadChoices.Count);
    }

    private bool CanRunCustomDownload() => SelectedCustomDownload != null && !IsCustomDownloadRunning;

    /// <summary>
    /// Runs the chosen custom download on what the chooser was opened for. Its cancel command is the chooser's Stop.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRunCustomDownload), IncludeCancelCommand = true)]
    private async Task RunCustomDownloadAsync(CancellationToken cancellationToken)
    {
        if (SelectedCustomDownload is not { } set || _customDownloadTargets is not { } targets)
            return;
        if (CustomDownloads.Problem(set) is { } problem)
        {
            CustomDownloadMessage = problem;
            _logger.LogWarning("Custom download {Name} not run: {Problem}", set.Name, problem);
            return;
        }

        var runner = CustomDownloadRunner ??= MakeCustomDownloadRunner();
        if (runner == null)
        {
            CustomDownloadMessage = Loc.T("CustomDownloads.CannotRun");
            _logger.LogWarning("Custom download {Name} not run: the download queue is not available", set.Name);
            return;
        }

        IsCustomDownloadRunning = true;
        CustomDownloadMessage = set.CheckFirst ? Loc.T("CustomDownloads.Checking") : Loc.T("CustomDownloads.Queueing");
        // The limits of Settings count over all of its checks and downloads
        var limits = BatchLimits.FromSettings(Settings);
        var limited = limits.IsOff ? null : new LimitedRun(limits, downloads: true);
        try
        {
            var outcome = await runner.RunAsync(set, targets, cancellationToken, new CustomDownloadRunOptions { Run = limited });
            CustomDownloadMessage = outcome.Describe(set);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogInformation("Custom download {Name} on {Target} was stopped", set.Name, CustomDownloadTarget);
            CustomDownloadMessage = Loc.T("CustomDownloads.Stopped");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Custom download {Name} failed", set.Name);
            CustomDownloadMessage = Loc.F("CustomDownloads.Failed", ex.Message);
        }
        finally
        {
            if (limited != null)
                await limited.CompleteAsync();
            IsCustomDownloadRunning = false;
        }
    }

    private CustomDownloadRunner? MakeCustomDownloadRunner() =>
        _downloadQueueManager == null || _customDownloadSubscriptions == null
            ? null
            : new CustomDownloadRunner(_customDownloadSubscriptions, _customDownloadChecks, _downloadQueueManager,
                App.ServiceProvider?.GetService<IFolderRepository>(), _logger, App.ServiceProvider?.GetService<ILivestreamRecorder>());

    [RelayCommand]
    private void CloseCustomDownload() => IsCustomDownloadOpen = false;

    /// <summary>Opens Settings → Downloads, where custom downloads are made.</summary>
    [RelayCommand]
    private void ManageCustomDownloads()
    {
        IsCustomDownloadOpen = false;
        OpenSettingsAt(SettingsSection.Downloads);
    }
}

/// <summary>A mirror a custom download can use: <see cref="Active"/> (Id null) or one of Settings → Network.</summary>
public sealed record MirrorChoice(string? Id, string Name) : ShownRecord
{
    public static MirrorChoice Active { get; } = new(null, Loc.T("CustomDownloads.ActiveMirror"));

    public override string ToString() => Name;
}

/// <summary>A custom download as Settings → Downloads edits it; every change goes straight to it in Settings.</summary>
public partial class CustomDownloadRow : ShownObject
{
    private readonly MainWindowViewModel _owner;
    private bool _refreshing;

    public CustomDownloadRow(MainWindowViewModel owner, CustomDownload set)
    {
        _owner = owner;
        Id = set.Id;
        _name = set.Name;
        _profile = owner.CustomDownloadProfiles.FirstOrDefault(p => p.Id == set.ProfileId) ?? ProfileChoice.UseSettings;
        _checkFirst = set.CheckFirst;
        _fromMirror = set.FromMirror;
        _mirror = owner.CustomDownloadMirrors.FirstOrDefault(m => m.Id == set.MirrorId) ?? MirrorChoice.Active;
        _minWaitSeconds = set.MinWaitSeconds;
        _maxWaitSeconds = set.MaxWaitSeconds;
        _onlyWithSubtitles = set.OnlyWithSubtitles;
        _subtitleLanguages = set.SubtitleLanguages ?? string.Empty;
        _livestreamsIndex = (int)set.Livestreams;
        _splitIntoClips = set.SplitIntoClips;
        _problem = CustomDownloads.Problem(set);
    }

    public string Id { get; }

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private ProfileChoice? _profile;

    [ObservableProperty]
    private bool _checkFirst;

    [ObservableProperty]
    private bool _fromMirror;

    [ObservableProperty]
    private MirrorChoice? _mirror;

    [ObservableProperty]
    private int? _minWaitSeconds;

    [ObservableProperty]
    private int? _maxWaitSeconds;

    [ObservableProperty]
    private bool _onlyWithSubtitles;

    [ObservableProperty]
    private string _subtitleLanguages;

    [ObservableProperty]
    private int _livestreamsIndex;

    [ObservableProperty]
    private bool _splitIntoClips;

    /// <summary>What is wrong with it (no name, waits out of range), or null.</summary>
    [ObservableProperty]
    private string? _problem;

    public IReadOnlyList<ProfileChoice> Profiles => _owner.CustomDownloadProfiles;

    public IReadOnlyList<MirrorChoice> Mirrors => _owner.CustomDownloadMirrors;

    /// <summary>Picks the profile and mirror again once the profiles are loaded; a missing one keeps its id until another is picked.</summary>
    internal void RefreshChoices()
    {
        OnPropertyChanged(nameof(Profiles));
        OnPropertyChanged(nameof(Mirrors));
        var set = _owner.FindCustomDownload(Id);
        _refreshing = true;
        try
        {
            Profile = _owner.CustomDownloadProfiles.FirstOrDefault(p => p.Id == set?.ProfileId) ?? ProfileChoice.UseSettings;
            Mirror = _owner.CustomDownloadMirrors.FirstOrDefault(m => m.Id == set?.MirrorId) ?? MirrorChoice.Active;
        }
        finally
        {
            _refreshing = false;
        }
    }

    partial void OnNameChanged(string value) => Edit(set => set.Name = value.Trim());

    partial void OnProfileChanged(ProfileChoice? value)
    {
        if (value != null && !_refreshing)
            Edit(set => set.ProfileId = value.Id);
    }

    partial void OnCheckFirstChanged(bool value) => Edit(set => set.CheckFirst = value);

    partial void OnFromMirrorChanged(bool value) => Edit(set => set.FromMirror = value);

    partial void OnMirrorChanged(MirrorChoice? value)
    {
        if (value != null && !_refreshing)
            Edit(set => set.MirrorId = value.Id);
    }

    partial void OnMinWaitSecondsChanged(int? value) => Edit(set => set.MinWaitSeconds = value is > 0 ? value : null);

    partial void OnMaxWaitSecondsChanged(int? value) => Edit(set => set.MaxWaitSeconds = value is > 0 ? value : null);

    partial void OnOnlyWithSubtitlesChanged(bool value) => Edit(set => set.OnlyWithSubtitles = value);

    partial void OnSubtitleLanguagesChanged(string value) =>
        Edit(set => set.SubtitleLanguages = string.IsNullOrWhiteSpace(value) ? null : value.Trim());

    partial void OnSplitIntoClipsChanged(bool value) => Edit(set => set.SplitIntoClips = value);

    partial void OnLivestreamsIndexChanged(int value)
    {
        if (Enum.IsDefined(typeof(CustomDownloadLivestreams), value))
            Edit(set => set.Livestreams = (CustomDownloadLivestreams)value);
    }

    private void Edit(Action<CustomDownload> change)
    {
        if (_owner.FindCustomDownload(Id) is { } set)
        {
            change(set);
            Problem = CustomDownloads.Problem(set);
            _ = _owner.SettingsScreen.CheckForChangesAsync();
        }
    }
}
