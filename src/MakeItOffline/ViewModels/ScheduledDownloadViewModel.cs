using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>A channel, playlist or library folder that can be ticked as one of a schedule's targets.</summary>
public partial class ScheduleTargetChoice : ShownObject
{
    public int? ChannelId { get; init; }

    public int? PlaylistId { get; init; }

    /// <summary>A library folder: every channel and playlist in it and in its subfolders.</summary>
    public int? FolderId { get; init; }

    public required string Name { get; init; }

    /// <summary>"Channel: Seeded channel", "Playlist: Lectures" or "Library folder: Music".</summary>
    public string Label => Loc.F("Common.KindAndName", FolderId.HasValue ? Loc.T("ScheduledDownload.LibraryFolder") : ChannelId.HasValue ? Loc.T("ClipboardNotification.Channel") : Loc.T("ClipboardNotification.Playlist"), Name);

    [ObservableProperty]
    private bool _isChosen;
}

/// <summary>A day a weekly schedule can run on.</summary>
public partial class WeekdayChoice : ShownObject
{
    public required DayOfWeek Day { get; init; }

    /// <summary>"Mon".</summary>
    public string Short => Loc.Culture.DateTimeFormat.AbbreviatedDayNames[(int)Day];

    /// <summary>"Monday".</summary>
    public string Long => Loc.Culture.DateTimeFormat.DayNames[(int)Day];

    [ObservableProperty]
    private bool _isChecked;
}

/// <summary>
/// The Schedules tab of Subscriptions: lists the schedules, and adds, edits, deletes and runs them.
/// Nothing is loaded until the tab is first shown.
/// </summary>
public partial class ScheduledDownloadViewModel : ViewModelBase
{
    private readonly IScheduledDownloadRepository _repository;
    private readonly IChannelRepository _channelRepository;
    private readonly IPlaylistRepository? _playlistRepository;
    private readonly IFolderRepository? _folderRepository;
    private readonly SchedulerService _schedulerService;
    private readonly ILoggerService _logger;
    private Task? _firstLoad;

    [ObservableProperty]
    private ObservableCollection<ScheduledDownload> _schedules = new();

    [ObservableProperty]
    private ObservableCollection<Channel> _availableChannels = new();

    /// <summary>The channels and playlists to tick as targets.</summary>
    [ObservableProperty]
    private ObservableCollection<ScheduleTargetChoice> _targetChoices = new();

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _isLoaded;

    // ===== The add/edit form =====

    /// <summary>The schedule being edited; null while adding one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormTitle), nameof(SaveLabel))]
    private ScheduledDownload? _editingSchedule;

    [ObservableProperty]
    private bool _isFormOpen;

    [ObservableProperty]
    private string _newScheduleName = string.Empty;

    /// <summary>What the schedule checks: chosen channels and playlists, all of them, or a URL.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChosenTarget), nameof(IsUrlTarget), nameof(IsModeShown))]
    private FormChoice<ScheduleTargetKind> _selectedTargetKind = TargetKinds[0];

    public bool IsChosenTarget => SelectedTargetKind.Value == ScheduleTargetKind.Chosen;

    public bool IsUrlTarget => SelectedTargetKind.Value == ScheduleTargetKind.Url;

    /// <summary>Check and download, check only, or a custom download; a URL is always downloaded.</summary>
    public bool IsModeShown => !IsUrlTarget;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomDownloadMode))]
    private FormChoice<ScheduleMode> _selectedMode = Modes[0];

    /// <summary>It runs a custom download: the form asks which one.</summary>
    public bool IsCustomDownloadMode => SelectedMode?.Value == ScheduleMode.CustomDownload;

    /// <summary>The custom downloads of Settings → Downloads, by id, as they are when the form opens or Settings closes.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoCustomDownloads))]
    private IReadOnlyList<FormChoice<string>> _customDownloadChoices = [];

    [ObservableProperty]
    private FormChoice<string>? _selectedCustomDownload;

    partial void OnSelectedCustomDownloadChanged(FormChoice<string>? value)
    {
        if (value != null)
            IsCustomDownloadRemoved = false;
    }

    /// <summary>No custom download is made yet: the form says where to make one.</summary>
    public bool HasNoCustomDownloads => CustomDownloadChoices.Count == 0;

    /// <summary>The custom download of the schedule being edited was removed: the form says what happens until another is chosen.</summary>
    [ObservableProperty]
    private bool _isCustomDownloadRemoved;

    private List<FormChoice<string>> ReadCustomDownloadChoices() =>
        (GetSettings()?.CustomDownloads ?? []).Where(c => !string.IsNullOrWhiteSpace(c.Name))
        .Select(c => new FormChoice<string>(c.Id, c.Name)).ToList();

    [ObservableProperty]
    private string _newScheduleUrl = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWeekly), nameof(IsInterval), nameof(HasTime), nameof(IsAtStartup))]
    private ScheduleType _newScheduleType = ScheduleType.Daily;

    /// <summary>The repeat shown in the form; it sets <see cref="NewScheduleType"/>.</summary>
    public FormChoice<ScheduleType> SelectedRepeat
    {
        get => RepeatChoices.FirstOrDefault(r => r.Value == NewScheduleType) ?? RepeatChoices[1];
        set
        {
            if (value != null && value.Value != NewScheduleType)
            {
                NewScheduleType = value.Value;
                OnPropertyChanged();
            }
        }
    }

    partial void OnNewScheduleTypeChanged(ScheduleType value) => OnPropertyChanged(nameof(SelectedRepeat));

    public bool IsWeekly => NewScheduleType == ScheduleType.Weekly;

    public bool IsInterval => NewScheduleType == ScheduleType.Interval;

    /// <summary>Every repeat but At startup has a date and time: for Every N, when it starts.</summary>
    public bool HasTime => NewScheduleType != ScheduleType.AtStartup;

    /// <summary>At startup: it can wait some minutes after the app starts.</summary>
    public bool IsAtStartup => NewScheduleType == ScheduleType.AtStartup;

    /// <summary>For At startup: minutes after the app starts before it runs; 0 runs at once.</summary>
    [ObservableProperty]
    private decimal? _startDelayMinutes = 0;

    /// <summary>For Every N: how many.</summary>
    [ObservableProperty]
    private decimal? _intervalValue = 6;


    /// <summary>
    /// A unit for "Every N", named in the interface language. Its <see cref="Value"/> is what is compared and
    /// saved: "minutes", "hours" or "days".
    /// </summary>
    public sealed record IntervalUnitItem(string Value) : ShownRecord
    {
        public string Name => Value switch
        {
            "days" => Loc.T("Common.Days"),
            "hours" => Loc.T("Common.Hours"),
            _ => Loc.T("Common.Minutes")
        };

        public override string ToString() => Name;
    }

    /// <summary>For Every N: the unit the form shows. <see cref="IntervalUnit"/> is its value.</summary>
    [ObservableProperty]
    private IntervalUnitItem _intervalUnitChoice = IntervalUnits[1];

    /// <summary>For Every N: minutes, hours or days.</summary>
    public string IntervalUnit
    {
        get => IntervalUnitChoice.Value;
        set => IntervalUnitChoice = IntervalUnits.First(unit => unit.Value == value);
    }

    /// <summary>For Weekly: the days it runs on; none ticked runs on the day of its date.</summary>
    public ObservableCollection<WeekdayChoice> WeekdayChoices { get; } = new(
        new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday }
            .Select(d => new WeekdayChoice { Day = d }));

    /// <summary>Advanced > Limits: stop each of its batches after this many videos; empty uses Settings.</summary>
    [ObservableProperty]
    private decimal? _limitVideos;

    /// <summary>Advanced > Limits: stop each of its batches after this many MB; empty uses Settings.</summary>
    [ObservableProperty]
    private decimal? _limitMegabytes;

    /// <summary>Advanced > Limits: stop each of its batches after this many minutes; empty uses Settings.</summary>
    [ObservableProperty]
    private decimal? _limitMinutes;

    /// <summary>Advanced > Limits: the speed limit of its downloads in KB/s; empty uses Settings → Network.</summary>
    [ObservableProperty]
    private decimal? _speedLimitKbps;

    /// <summary>Advanced > Limits: at most this many of its downloads at once; empty uses the queue's number.</summary>
    [ObservableProperty]
    private decimal? _maxDownloadsAtOnce;

    /// <summary>Advanced > Limits: the priority of its downloads, and of its runs when schedules are due together.</summary>
    [ObservableProperty]
    private FormChoice<SchedulePriority> _selectedPriority = Priorities[0];

    /// <summary>Advanced > Limits: wait for its next time when downloads are still running or waiting.</summary>
    [ObservableProperty]
    private bool _skipWhenBusy;

    /// <summary>Advanced > Limits: when exclusive schedules are due together, only one of them runs.</summary>
    [ObservableProperty]
    private bool _exclusive;

    /// <summary>Advanced > Limits: its checks do not stop after known videos.</summary>
    [ObservableProperty]
    private bool _readWholeList;

    /// <summary>Advanced: quit Jo3ba when a run has finished (its checks and downloads).</summary>
    [ObservableProperty]
    private bool _quitWhenFinished;

    [ObservableProperty]
    private DateTimeOffset? _newScheduleDate;

    [ObservableProperty]
    private TimeSpan? _newScheduleTime;

    /// <summary>Use a cron expression instead of the repeat, date and time (Advanced).</summary>
    [ObservableProperty]
    private bool _useCronExpression;

    [ObservableProperty]
    private string _newScheduleCronExpression = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasValidationMessage))]
    private string _validationMessage = string.Empty;

    public bool HasValidationMessage => ValidationMessage.Length > 0;

    public string FormTitle => EditingSchedule == null ? Loc.T("ScheduledDownload.AddSchedule") : Loc.T("SchedulesTab.EditSchedule");

    public string SaveLabel => EditingSchedule == null ? Loc.T("ScheduledDownload.AddSchedule") : Loc.T("SchedulesTab.SaveSchedule");

    /// <summary>The repeats offered in the form; cron is under Advanced.</summary>
    public static IReadOnlyList<FormChoice<ScheduleType>> RepeatChoices { get; } =
    [
        new(ScheduleType.Once, Loc.T("ScheduledDownload.Once")),
        new(ScheduleType.Daily, Loc.T("Common.Daily")),
        new(ScheduleType.Weekly, Loc.T("ScheduledDownload.Weekly")),
        new(ScheduleType.Monthly, Loc.T("ScheduledDownload.Monthly")),
        new(ScheduleType.AtStartup, Loc.T("ScheduledDownload.AtStartup")),
        new(ScheduleType.Interval, Loc.T("ScheduledDownload.Every"))
    ];

    public static IReadOnlyList<FormChoice<ScheduleTargetKind>> TargetKinds { get; } =
    [
        new(ScheduleTargetKind.Chosen, Loc.T("ScheduledDownload.ChosenChannelsAndPlaylists")),
        new(ScheduleTargetKind.All, Loc.T("DownloadRules.AllChannelsAndPlaylists")),
        new(ScheduleTargetKind.Url, Loc.T("ScheduledDownload.AURLToDownload"))
    ];

    public static IReadOnlyList<FormChoice<ScheduleMode>> Modes { get; } =
    [
        new(ScheduleMode.CheckAndDownload, Loc.T("ScheduledDownload.CheckAndDownload")),
        new(ScheduleMode.CheckOnly, Loc.T("ScheduledDownload.CheckOnly")),
        new(ScheduleMode.CustomDownload, Loc.T("ScheduledDownload.CustomDownload"))
    ];

    /// <summary>The units of "Every N".</summary>
    public static IReadOnlyList<IntervalUnitItem> IntervalUnits { get; } = [new("minutes"), new("hours"), new("days")];

    /// <summary>The priorities a schedule can have, normal first.</summary>
    public static IReadOnlyList<FormChoice<SchedulePriority>> Priorities { get; } =
    [
        new(SchedulePriority.Normal, Loc.T("ScheduledDownload.PriorityNormal")),
        new(SchedulePriority.High, Loc.T("ScheduledDownload.PriorityHigh")),
        new(SchedulePriority.Low, Loc.T("ScheduledDownload.PriorityLow"))
    ];

    // ===== Delete, run now =====

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDeleteConfirmOpen))]
    private ScheduledDownload? _pendingDelete;

    public bool IsDeleteConfirmOpen => PendingDelete != null;

    [ObservableProperty]
    private bool _isRunning;

    /// <summary>What the last "Run now" did; shown with the log actions until closed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRunResult))]
    private string _runResult = string.Empty;

    public bool HasRunResult => RunResult.Length > 0;

    public ScheduledDownloadViewModel(
        IScheduledDownloadRepository repository,
        IChannelRepository channelRepository,
        SchedulerService schedulerService,
        IPlaylistRepository? playlistRepository = null,
        IFolderRepository? folderRepository = null)
    {
        _logger = LoggerService.ForContext<ScheduledDownloadViewModel>();
        _repository = repository;
        _channelRepository = channelRepository;
        _playlistRepository = playlistRepository;
        _folderRepository = folderRepository;
        _schedulerService = schedulerService;
    }

    /// <summary>Ends the checks of the schedules that run now.</summary>
    internal void StopChecks() => _schedulerService.StopChecks();

    /// <summary>Loads the schedules the first time the tab is shown; later calls wait for that same load.</summary>
    internal Task ReloadDatabaseAsync() => _firstLoad = LoadAsync();

    public Task EnsureLoadedAsync()
    {
        if (_firstLoad == null)
            return _firstLoad = LoadAsync();
        RefreshCustomDownloads();
        return _firstLoad;
    }

    /// <summary>
    /// Shows the custom downloads as they are in Settings now, in the list and in an open form: they may have been
    /// added, renamed or removed there. Called when Settings closes and when the tab is shown again.
    /// </summary>
    public void RefreshCustomDownloads()
    {
        if (FillCustomDownloadNames(Schedules))
            Schedules = new ObservableCollection<ScheduledDownload>(Schedules);
        if (!IsFormOpen)
            return;

        var chosen = SelectedCustomDownload?.Value;
        CustomDownloadChoices = ReadCustomDownloadChoices();
        SelectedCustomDownload = CustomDownloadChoices.FirstOrDefault(c => c.Value == chosen);
        if (chosen != null && SelectedCustomDownload == null && chosen == EditingSchedule?.CustomDownloadId)
            IsCustomDownloadRemoved = true;
    }

    /// <summary>Gives each schedule its custom download's name as it is now. Returns whether one changed.</summary>
    private bool FillCustomDownloadNames(IEnumerable<ScheduledDownload> schedules)
    {
        var changed = false;
        var settings = GetSettings();
        foreach (var schedule in schedules)
        {
            var name = CustomDownloads.Find(settings, schedule.CustomDownloadId)?.Name;
            changed |= name != schedule.CustomDownloadName;
            schedule.CustomDownloadName = name;
        }

        return changed;
    }

    /// <summary>Reloads the schedules and the channels to choose from.</summary>
    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            IsLoading = true;
            await LoadSchedulesAsync();
            await LoadTargetChoicesAsync();
            IsLoaded = true;
            _logger.LogDebug("Schedules tab loaded: {Schedules} schedule(s), {Targets} channel(s) and playlist(s)", Schedules.Count, TargetChoices.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading scheduled downloads");
            RunResult = Loc.F("ScheduledDownload.CouldNotLoadTheSchedules", ex.Message);
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>The channels, playlists and library folders to choose from, as they are now; ticks stay.</summary>
    private async Task LoadTargetChoicesAsync()
    {
        var channels = await _channelRepository.GetAllAsync();
        AvailableChannels = new ObservableCollection<Channel>(channels.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase));
        var playlists = _playlistRepository == null ? [] : await _playlistRepository.GetAllAsync();
        var folders = _folderRepository == null ? [] : await _folderRepository.GetAllAsync();
        var chosen = TargetChoices.Where(c => c.IsChosen).Select(c => (c.ChannelId, c.PlaylistId, c.FolderId)).ToHashSet();
        TargetChoices = new ObservableCollection<ScheduleTargetChoice>(
            AvailableChannels.Select(c => new ScheduleTargetChoice { ChannelId = c.Id, Name = c.Name, IsChosen = chosen.Contains((c.Id, null, null)) })
                .Concat(playlists.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(p => new ScheduleTargetChoice { PlaylistId = p.Id, Name = p.Name, IsChosen = chosen.Contains((null, p.Id, null)) }))
                .Concat(FolderChoices(folders, chosen)));
    }

    /// <summary>The library folders as choices, by their path ("Music/Rock"), in order.</summary>
    private static IEnumerable<ScheduleTargetChoice> FolderChoices(IEnumerable<Folder> folders, HashSet<(int?, int?, int?)> chosen)
    {
        var byId = folders.ToDictionary(f => f.Id);
        string PathOf(Folder folder)
        {
            var names = new List<string>();
            var seen = new HashSet<int>();
            for (Folder? current = folder; current != null && seen.Add(current.Id);
                 current = current.ParentFolderId is int parent ? byId.GetValueOrDefault(parent) : null)
                names.Insert(0, current.Name);
            return string.Join("/", names);
        }

        return byId.Values.Select(f => new ScheduleTargetChoice { FolderId = f.Id, Name = PathOf(f), IsChosen = chosen.Contains((null, null, f.Id)) })
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase);
    }

    private async Task LoadSchedulesAsync()
    {
        var schedules = (await _repository.GetAllAsync()).ToList();
        FillCustomDownloadNames(schedules);
        Schedules = new ObservableCollection<ScheduledDownload>(schedules);
    }

    // ===== Form =====

    [RelayCommand]
    private async Task ShowAddDialogAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "AddSchedule" });
        await EnsureLoadedAsync();
        try
        {
            // Channels and playlists added since the tab was first shown can be chosen too
            await LoadTargetChoicesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not load the channels and playlists for the schedule form");
        }

        OpenForm(null);
    }

    /// <summary>Opens the form to add a schedule for this channel.</summary>
    public async Task ShowAddForChannelAsync(Channel channel)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "ScheduleChannel", ChannelId = channel.Id, ChannelName = channel.Name });
        await EnsureLoadedAsync();
        OpenForm(null);
        var choice = TargetChoices.FirstOrDefault(c => c.ChannelId == channel.Id);
        if (choice == null)
        {
            AvailableChannels.Add(channel);
            choice = new ScheduleTargetChoice { ChannelId = channel.Id, Name = channel.Name };
            TargetChoices.Insert(0, choice);
        }

        choice.IsChosen = true;
        NewScheduleName = Loc.F("ScheduledDownload.Check", channel.Name);
        OfferExistingSchedules(choice);
    }

    /// <summary>Opens the form to add a schedule for this playlist.</summary>
    public async Task ShowAddForPlaylistAsync(Playlist playlist)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "SchedulePlaylist", PlaylistId = playlist.Id, PlaylistName = playlist.Name });
        await ShowAddForAsync(new ScheduleTargetChoice { PlaylistId = playlist.Id, Name = playlist.Name },
            c => c.PlaylistId == playlist.Id);
    }

    /// <summary>Opens the form to add a schedule for this library folder: its channels and playlists, subfolders too.</summary>
    public async Task ShowAddForFolderAsync(int folderId, string folderName)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "ScheduleLibraryFolder", FolderId = folderId, FolderName = folderName });
        await ShowAddForAsync(new ScheduleTargetChoice { FolderId = folderId, Name = folderName }, c => c.FolderId == folderId);
    }

    /// <summary>Opens a new form with one target ticked, listed first when it was not listed yet.</summary>
    private async Task ShowAddForAsync(ScheduleTargetChoice target, Func<ScheduleTargetChoice, bool> isTarget)
    {
        await EnsureLoadedAsync();
        try
        {
            // Added since the tab was first shown: it can be chosen too
            await LoadTargetChoicesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not load the channels, playlists and library folders for the schedule form");
        }

        OpenForm(null);
        var choice = TargetChoices.FirstOrDefault(isTarget);
        if (choice == null)
        {
            choice = target;
            TargetChoices.Insert(0, choice);
        }

        choice.IsChosen = true;
        NewScheduleName = Loc.F("ScheduledDownload.Check", target.Name);
        OfferExistingSchedules(choice);
    }

    // ===== Adding to a schedule there is =====

    /// <summary>What the form was opened for from a menu; null when it was not.</summary>
    private ScheduleTargetChoice? _openedFor;

    /// <summary>The schedules that do not check it yet; those that check everything or a URL are left out.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAddToExisting))]
    private IReadOnlyList<FormChoice<ScheduledDownload>> _existingSchedules = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddToExistingCommand))]
    private FormChoice<ScheduledDownload>? _selectedExistingSchedule;

    public bool CanAddToExisting => ExistingSchedules.Count > 0;

    private void OfferExistingSchedules(ScheduleTargetChoice target)
    {
        _openedFor = target;
        ExistingSchedules = Schedules
            .Where(s => s.EffectiveTargetKind == ScheduleTargetKind.Chosen && !Checks(s, target))
            .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(s => new FormChoice<ScheduledDownload>(s, Loc.F("Common.KindAndName", s.Name, s.Description)))
            .ToList();
    }

    private static bool Checks(ScheduledDownload schedule, ScheduleTargetChoice target) => target.FolderId is int folder
        ? schedule.ChosenFolders.Contains(folder)
        : schedule.ChosenTargets.Contains((target.ChannelId, target.PlaylistId));

    private bool HasExistingSchedule => SelectedExistingSchedule != null;

    /// <summary>Adds what the form was opened for to the chosen schedule, instead of making a new one.</summary>
    [RelayCommand(CanExecute = nameof(HasExistingSchedule))]
    private async Task AddToExistingAsync()
    {
        if (_openedFor is not { } target || SelectedExistingSchedule?.Value is not { } schedule)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "AddToSchedule", ScheduleId = schedule.Id, ScheduleName = schedule.Name, Target = target.Label });
        try
        {
            var added = await _schedulerService.AddTargetAsync(schedule.Id,
                new ScheduledDownloadTarget { ChannelId = target.ChannelId, PlaylistId = target.PlaylistId, FolderId = target.FolderId });
            await LoadSchedulesAsync();
            if (!added)
            {
                ValidationMessage = Loc.Text($"{schedule.Name}: {Loc.T("Schedules.NoLongerExists")}");
                OfferExistingSchedules(target);
                return;
            }

            CloseForm();
            RunResult = Loc.F("ScheduledDownload.AddedTo", target.Name, schedule.Name);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding to schedule: {ScheduleName}", schedule.Name);
            ValidationMessage = Loc.F("DownloadRules.CouldNotSave", ex.Message);
        }
    }

    [RelayCommand]
    private void ShowEditDialog(ScheduledDownload? schedule)
    {
        if (schedule == null)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "EditSchedule", ScheduleId = schedule.Id, ScheduleName = schedule.Name });
        OpenForm(schedule);
        NewScheduleName = schedule.Name;
        NewScheduleUrl = schedule.Url ?? string.Empty;
        SelectedTargetKind = TargetKinds.First(k => k.Value == schedule.EffectiveTargetKind);
        foreach (var (channelId, playlistId) in schedule.ChosenTargets)
        {
            var choice = TargetChoices.FirstOrDefault(c => c.FolderId == null && c.ChannelId == channelId && c.PlaylistId == playlistId);
            if (choice != null)
                choice.IsChosen = true;
        }

        foreach (var folderId in schedule.ChosenFolders)
        {
            var choice = TargetChoices.FirstOrDefault(c => c.FolderId == folderId);
            if (choice != null)
                choice.IsChosen = true;
        }

        SelectedMode = Modes.First(m => m.Value == schedule.Mode);
        SelectedCustomDownload = CustomDownloadChoices.FirstOrDefault(c => c.Value == schedule.CustomDownloadId);
        IsCustomDownloadRemoved = IsCustomDownloadMode && SelectedCustomDownload == null;
        UseCronExpression = schedule.ScheduleType == ScheduleType.Custom;
        NewScheduleType = UseCronExpression ? ScheduleType.Daily : schedule.ScheduleType;
        NewScheduleCronExpression = schedule.CronExpression ?? string.Empty;
        if (schedule.ScheduleType == ScheduleType.Interval)
        {
            (IntervalValue, IntervalUnit) = schedule.IntervalMinutes % 1440 == 0 ? (schedule.IntervalMinutes / 1440m, "days")
                : schedule.IntervalMinutes % 60 == 0 ? (schedule.IntervalMinutes / 60m, "hours")
                : (schedule.IntervalMinutes, "minutes");
        }

        foreach (var day in WeekdayChoices)
            day.IsChecked = schedule.Weekdays.HasFlag(ScheduledDownload.ToFlag(day.Day));
        LimitVideos = schedule.LimitVideos;
        LimitMegabytes = schedule.LimitMegabytes;
        LimitMinutes = schedule.LimitMinutes;
        QuitWhenFinished = schedule.QuitWhenFinished;
        StartDelayMinutes = schedule.StartDelayMinutes;
        SpeedLimitKbps = schedule.SpeedLimitKbps;
        MaxDownloadsAtOnce = schedule.MaxDownloadsAtOnce;
        SelectedPriority = Priorities.FirstOrDefault(p => p.Value == schedule.Priority) ?? Priorities[0];
        SkipWhenBusy = schedule.SkipWhenBusy;
        Exclusive = schedule.Exclusive;
        ReadWholeList = schedule.ReadWholeList;
        if (schedule.ScheduleType != ScheduleType.AtStartup)
        {
            var local = schedule.LocalNextRunTime;
            NewScheduleDate = new DateTimeOffset(local.Date);
            NewScheduleTime = local.TimeOfDay;
        }
    }

    private void OpenForm(ScheduledDownload? editing)
    {
        EditingSchedule = editing;
        _openedFor = null;
        ExistingSchedules = [];
        SelectedExistingSchedule = null;
        var inAnHour = DateTime.Now.AddHours(1);
        NewScheduleName = string.Empty;
        foreach (var choice in TargetChoices)
            choice.IsChosen = false;
        SelectedTargetKind = TargetKinds[0];
        SelectedMode = Modes[0];
        CustomDownloadChoices = ReadCustomDownloadChoices();
        SelectedCustomDownload = null;
        IsCustomDownloadRemoved = false;
        NewScheduleUrl = string.Empty;
        NewScheduleType = ScheduleType.Daily;
        IntervalValue = 6;
        IntervalUnit = "hours";
        foreach (var day in WeekdayChoices)
            day.IsChecked = false;
        LimitVideos = null;
        LimitMegabytes = null;
        LimitMinutes = null;
        QuitWhenFinished = false;
        StartDelayMinutes = 0;
        SpeedLimitKbps = null;
        MaxDownloadsAtOnce = null;
        SelectedPriority = Priorities[0];
        SkipWhenBusy = false;
        Exclusive = false;
        ReadWholeList = false;
        NewScheduleDate = new DateTimeOffset(inAnHour.Date);
        NewScheduleTime = new TimeSpan(inAnHour.Hour, 0, 0);
        UseCronExpression = false;
        NewScheduleCronExpression = string.Empty;
        ValidationMessage = string.Empty;
        IsFormOpen = true;
    }

    /// <summary>Unticks every channel and playlist.</summary>
    [RelayCommand]
    private void ClearTargets()
    {
        foreach (var choice in TargetChoices)
            choice.IsChosen = false;
    }

    /// <summary>The ticked channels and playlists.</summary>
    public IReadOnlyList<ScheduleTargetChoice> ChosenTargets => TargetChoices.Where(c => c.IsChosen).ToList();

    /// <summary>For Every N: the minutes between runs, or 0 when not given.</summary>
    internal int IntervalInMinutes => IntervalValue is not { } value || value <= 0 ? 0 : IntervalUnit switch
    {
        "days" => (int)Math.Round(value * 1440),
        "hours" => (int)Math.Round(value * 60),
        _ => (int)Math.Round(value)
    };

    /// <summary>The ticked weekdays.</summary>
    internal ScheduleWeekdays ChosenWeekdays => WeekdayChoices.Where(d => d.IsChecked)
        .Aggregate(ScheduleWeekdays.None, (days, d) => days | ScheduledDownload.ToFlag(d.Day));

    [RelayCommand]
    private void CloseForm()
    {
        IsFormOpen = false;
        EditingSchedule = null;
        ValidationMessage = string.Empty;
    }

    /// <summary>
    /// Why the form cannot be saved, or null when it can. <paramref name="nextRunUtc"/> is when it runs first.
    /// </summary>
    internal string? Validate(DateTime nowUtc, out DateTime nextRunUtc)
    {
        nextRunUtc = default;
        if (string.IsNullOrWhiteSpace(NewScheduleName))
            return Loc.T("ScheduledDownload.GiveTheScheduleAName");

        var url = NewScheduleUrl.Trim();
        switch (SelectedTargetKind.Value)
        {
            case ScheduleTargetKind.Chosen when ChosenTargets.Count == 0:
                return Loc.T("ScheduledDownload.ChooseAtLeastOneChannel");
            case ScheduleTargetKind.Url when url.Length == 0:
                return Loc.T("ScheduledDownload.EnterAURLToDownload");
            case ScheduleTargetKind.Url when !(Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)):
                return Loc.F("ScheduledDownload.NotAWebAddress", url);
        }

        if (IsModeShown && IsCustomDownloadMode && SelectedCustomDownload == null)
            return Loc.T("ScheduledDownload.ChooseACustomDownload");

        if (!UseCronExpression && NewScheduleType == ScheduleType.AtStartup)
        {
            nextRunUtc = ScheduledDownload.NotByTheClock;
            return null;
        }

        if (!UseCronExpression && NewScheduleType == ScheduleType.Interval && IntervalInMinutes <= 0)
            return Loc.T("ScheduledDownload.EnterHowOftenItRuns");

        if (UseCronExpression)
        {
            if (!IsCronExpression(NewScheduleCronExpression))
                return Loc.T("ScheduledDownload.NotACronExpressionUse");
            var nextLocal = SchedulerService.ParseCronExpression(NewScheduleCronExpression.Trim(), nowUtc.ToLocalTime());
            nextRunUtc = DateTime.SpecifyKind(nextLocal, DateTimeKind.Local).ToUniversalTime();
            return null;
        }

        if (NewScheduleDate is not { } date || NewScheduleTime is not { } time)
            return Loc.T("ScheduledDownload.ChooseADateAndA");

        var chosenUtc = DateTime.SpecifyKind(date.Date + time, DateTimeKind.Local).ToUniversalTime();
        if (chosenUtc > nowUtc && !(NewScheduleType == ScheduleType.Weekly && ChosenWeekdays != ScheduleWeekdays.None))
        {
            nextRunUtc = chosenUtc;
            return null;
        }

        if (NewScheduleType == ScheduleType.Weekly && ChosenWeekdays != ScheduleWeekdays.None)
        {
            // The first ticked day from the chosen date on, at the chosen time
            nextRunUtc = SchedulerService.NextWeekdayAfter(chosenUtc, ChosenWeekdays, chosenUtc > nowUtc ? chosenUtc.AddMinutes(-1) : nowUtc);
            return null;
        }

        if (NewScheduleType == ScheduleType.Once)
            return Loc.T("ScheduledDownload.ThatTimeHasPassedChoose");

        // A repeating schedule starts at its next time from now
        nextRunUtc = SchedulerService.NextRunAfter(new ScheduledDownload
        {
            Name = NewScheduleName,
            ScheduleType = NewScheduleType,
            NextRunTime = chosenUtc,
            IntervalMinutes = IntervalInMinutes,
            Weekdays = NewScheduleType == ScheduleType.Weekly ? ChosenWeekdays : ScheduleWeekdays.None
        }, nowUtc);
        return null;
    }

    /// <summary>Whether <see cref="CronSchedule"/> can run by it.</summary>
    internal static bool IsCronExpression(string? expression) => CronSchedule.TryParse(expression, out _);

    /// <summary>Adds the schedule, or saves the one being edited. Shows why when it cannot.</summary>
    [RelayCommand]
    private async Task SaveScheduleAsync()
    {
        var editing = EditingSchedule;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new
        {
            Action = editing == null ? "SaveNewSchedule" : "SaveSchedule",
            ScheduleId = editing?.Id,
            Name = NewScheduleName,
            Target = SelectedTargetKind.Value,
            Targets = ChosenTargets.Select(c => c.Label).ToArray(),
            Url = NewScheduleUrl,
            Type = UseCronExpression ? ScheduleType.Custom : NewScheduleType,
            Mode = SelectedMode.Value,
            CustomDownload = SelectedCustomDownload?.Label,
            SpeedLimitKbps,
            MaxDownloadsAtOnce,
            Priority = SelectedPriority.Value,
            SkipWhenBusy,
            Exclusive,
            ReadWholeList
        });

        var problem = Validate(DateTime.UtcNow, out var nextRun);
        if (problem != null)
        {
            ValidationMessage = problem;
            _logger.LogWarning("Schedule not saved: {Problem}", problem);
            return;
        }

        var schedule = editing ?? new ScheduledDownload { Name = NewScheduleName.Trim(), CreatedAt = DateTime.UtcNow };
        var kind = SelectedTargetKind.Value;
        schedule.Name = NewScheduleName.Trim();
        schedule.TargetKind = kind;
        schedule.Url = kind == ScheduleTargetKind.Url ? NewScheduleUrl.Trim() : null;
        schedule.ChannelId = null;
        schedule.Channel = null;
        schedule.Targets = kind == ScheduleTargetKind.Chosen
            ? ChosenTargets.Select(c => new ScheduledDownloadTarget
            {
                ChannelId = c.FolderId == null ? c.ChannelId : null,
                PlaylistId = c.FolderId == null ? c.PlaylistId : null,
                FolderId = c.FolderId,
                FolderName = c.FolderId == null ? null : c.Name
            }).ToList()
            : new List<ScheduledDownloadTarget>();
        schedule.Mode = kind == ScheduleTargetKind.Url ? ScheduleMode.CheckAndDownload : SelectedMode.Value;
        schedule.CustomDownloadId = schedule.Mode == ScheduleMode.CustomDownload ? SelectedCustomDownload!.Value : null;
        schedule.ScheduleType = UseCronExpression ? ScheduleType.Custom : NewScheduleType;
        schedule.CronExpression = UseCronExpression ? NewScheduleCronExpression.Trim() : null;
        schedule.IntervalMinutes = schedule.ScheduleType == ScheduleType.Interval ? IntervalInMinutes : 0;
        schedule.Weekdays = schedule.ScheduleType == ScheduleType.Weekly ? ChosenWeekdays : ScheduleWeekdays.None;
        schedule.LimitVideos = ToLimit(LimitVideos);
        schedule.LimitMegabytes = ToLimit(LimitMegabytes);
        schedule.LimitMinutes = ToLimit(LimitMinutes);
        schedule.QuitWhenFinished = QuitWhenFinished;
        schedule.SpeedLimitKbps = ToLimit(SpeedLimitKbps) is int kbps && kbps > 0 ? kbps : null;
        schedule.MaxDownloadsAtOnce = ToLimit(MaxDownloadsAtOnce) is int atOnce && atOnce > 0 ? atOnce : null;
        schedule.Priority = SelectedPriority.Value;
        schedule.SkipWhenBusy = SkipWhenBusy;
        schedule.Exclusive = Exclusive;
        schedule.ReadWholeList = ReadWholeList;
        schedule.StartDelayMinutes = schedule.ScheduleType == ScheduleType.AtStartup
            ? (int)Math.Clamp(Math.Round(StartDelayMinutes ?? 0), 0, 1440)
            : 0;
        schedule.NextRunTime = nextRun;
        // The queue has no download profiles, so schedules do not offer one
        schedule.DownloadProfileId = null;
        if (editing == null)
            schedule.IsEnabled = true;

        try
        {
            if (editing == null)
            {
                await _schedulerService.CreateScheduleAsync(schedule);
            }
            else
            {
                await _schedulerService.UpdateScheduleAsync(schedule);
            }

            CloseForm();
            await LoadSchedulesAsync();
            _logger.LogInformation("Schedule saved: {ScheduleName} (ID: {ScheduleId}), next run {NextRunTime:u}",
                schedule.Name, schedule.Id, schedule.NextRunTime);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving schedule: {ScheduleName}", schedule.Name);
            ValidationMessage = Loc.F("DownloadRules.CouldNotSave", ex.Message);
        }
    }

    private static int? ToLimit(decimal? value) => value is { } v ? Math.Max(0, (int)Math.Round(v)) : null;

    // ===== Row actions =====

    /// <summary>Ask before deleting a schedule, unless Settings → General says not to.</summary>
    [RelayCommand]
    private async Task RequestDeleteScheduleAsync(ScheduledDownload? schedule)
    {
        PendingDelete = schedule;
        if (schedule != null && GetSettings()?.ConfirmBeforeDeleteRuleOrSchedule == false)
        {
            _logger.LogInformation("Deleting schedule {ScheduleId} without asking (confirmation turned off)", schedule.Id);
            await ConfirmDeleteAsync();
        }
    }

    /// <summary>The app's settings, for whether deleting asks first; replaced in tests.</summary>
    internal Func<AppSettings?> GetSettings { get; set; } = () => App.ServiceProvider?.GetService(typeof(AppSettings)) as AppSettings;

    [RelayCommand]
    private void CancelDelete() => PendingDelete = null;

    [RelayCommand]
    private async Task ConfirmDeleteAsync()
    {
        var schedule = PendingDelete;
        PendingDelete = null;
        if (schedule == null)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "DeleteSchedule", ScheduleId = schedule.Id, ScheduleName = schedule.Name });
        try
        {
            await _schedulerService.DeleteScheduleAsync(schedule.Id);
            Schedules.Remove(schedule);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting schedule: {ScheduleName}", schedule.Name);
            RunResult = Loc.F("DownloadRules.CouldNotDelete", schedule.Name, ex.Message);
        }
    }

    [RelayCommand]
    private async Task ToggleScheduleAsync(ScheduledDownload? schedule)
    {
        if (schedule == null)
            return;

        schedule.IsEnabled = !schedule.IsEnabled;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "ToggleSchedule", ScheduleId = schedule.Id, ScheduleName = schedule.Name, schedule.IsEnabled });
        try
        {
            if (schedule.IsEnabled && schedule.NextRunTime <= DateTime.UtcNow)
            {
                // Switched back on: it runs at its next time from now, not straight away for every missed time
                if (schedule.ScheduleType == ScheduleType.Once)
                {
                    schedule.IsEnabled = false;
                    RunResult = Loc.F("ScheduledDownload.TimeHasPassed", schedule.Name);
                    return;
                }

                schedule.NextRunTime = schedule.ScheduleType == ScheduleType.Custom && schedule.CronExpression is { } cron
                    ? DateTime.SpecifyKind(SchedulerService.ParseCronExpression(cron, DateTime.Now), DateTimeKind.Local).ToUniversalTime()
                    : SchedulerService.NextRunAfter(schedule, DateTime.UtcNow);
            }

            await _schedulerService.UpdateScheduleAsync(schedule);
            await LoadSchedulesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error toggling schedule: {ScheduleName}", schedule.Name);
            schedule.IsEnabled = !schedule.IsEnabled;
            RunResult = Loc.F("DownloadRules.CouldNotSwitch", schedule.Name, ex.Message);
        }
    }

    /// <summary>Runs the schedule now. A channel's check shows in Queue → Operations with its own Download All.</summary>
    [RelayCommand]
    private async Task ExecuteNowAsync(ScheduledDownload? schedule)
    {
        if (schedule == null || IsRunning)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "RunScheduleNow", ScheduleId = schedule.Id, ScheduleName = schedule.Name });
        IsRunning = true;
        RunResult = Loc.F("ScheduledDownload.IsRunning", schedule.Name);
        try
        {
            var result = await Task.Run(() => _schedulerService.ExecuteScheduleAsync(schedule.Id, runNow: true));
            RunResult = Loc.Text($"{schedule.Name}: {(result == null ? Loc.T("Schedules.NoLongerExists") : Loc.Shown(result))}");
            _logger.LogInformation("Schedule run by the user: {ScheduleName}: {Result}", schedule.Name, result ?? "not run");
            await LoadSchedulesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error executing schedule: {ScheduleName}", schedule.Name);
            RunResult = Loc.F("ScheduledDownload.FailedWith", schedule.Name, ex.Message);
        }
        finally
        {
            IsRunning = false;
        }
    }

    [RelayCommand]
    private void CloseRunResult() => RunResult = string.Empty;
}
