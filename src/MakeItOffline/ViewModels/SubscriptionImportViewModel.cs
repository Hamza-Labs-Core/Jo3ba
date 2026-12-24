using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Import;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Import;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// One row of the import preview: a channel or playlist of the file and what importing it will do, or a line
/// of the file that could not be read.
/// </summary>
public partial class SubscriptionImportRow : ShownObject
{
    private readonly Action _selectionChanged;

    public SubscriptionImportRow(SubscriptionMatch? match, UnreadableLine? unreadable, Action selectionChanged)
    {
        _selectionChanged = selectionChanged;
        Match = match;
        if (match != null)
        {
            var candidate = match.Candidate;
            Title = string.IsNullOrWhiteSpace(candidate.Title) ? candidate.Url : candidate.Title;
            Url = candidate.Url;
            LineNumber = candidate.LineNumber;
            CanSelect = match.State is MatchState.New or MatchState.Merge or MatchState.Resubscribe;
            StateText = match.State switch
            {
                MatchState.New when match.PossibleDuplicateOf != null => Loc.F("SubscriptionImport.NewSameNameAsNot", match.PossibleDuplicateOf),
                MatchState.New => Loc.T("Library.New"),
                MatchState.Merge => Loc.F("SubscriptionImport.WillMergeInto", match.ExistingName),
                MatchState.Resubscribe => Loc.F("SubscriptionImport.WillSubscribeAgain", match.ExistingName),
                MatchState.AlreadySubscribed => Loc.T("SubscriptionImport.AlreadySubscribed"),
                _ => Loc.T("SubscriptionImport.NotAValidURL")
            };
        }
        else
        {
            Title = unreadable!.Text;
            Url = string.Empty;
            LineNumber = unreadable.LineNumber;
            CanSelect = false;
            StateText = Loc.F("SubscriptionImport.NotReadableLine", unreadable.LineNumber);
        }

        _isSelected = CanSelect;
    }

    public SubscriptionMatch? Match { get; }
    public string Title { get; }
    public string Url { get; }
    public int LineNumber { get; }
    public string StateText { get; }

    /// <summary>Rows that are already subscribed or not readable cannot be imported.</summary>
    public bool CanSelect { get; }

    private bool _isSelected;

    /// <summary>Ticked to be imported; stays unticked when the row cannot be imported.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value && CanSelect))
                _selectionChanged();
            else if (value != _isSelected)
                OnPropertyChanged(); // Puts the checkbox back
        }
    }

    /// <summary>Ticks or unticks the row, leaving rows that cannot be imported unticked.</summary>
    public void Select(bool selected) => IsSelected = selected && CanSelect;
}

/// <summary>
/// Imports YouTube subscriptions from Google Takeout's subscriptions.csv, an OPML export or a list of addresses:
/// shows what each row will do, lets the user untick rows, then adds the rest in one go.
/// </summary>
public partial class SubscriptionImportViewModel : ViewModelBase
{
    private readonly ISubscriptionService _subscriptionService;
    private readonly AppSettings? _settings;
    private readonly Func<Task<string?>> _pickFile;
    private readonly Func<IReadOnlyList<int>, Task> _checkChannels;
    private readonly Func<Task> _refresh;
    private readonly ILoggerService _logger = LoggerService.ForContext<SubscriptionImportViewModel>();

    public SubscriptionImportViewModel(
        ISubscriptionService subscriptionService,
        AppSettings? settings,
        Func<Task<string?>>? pickFile = null,
        Func<IReadOnlyList<int>, Task>? checkChannels = null,
        Func<Task>? refresh = null)
    {
        _subscriptionService = subscriptionService;
        _settings = settings;
        _pickFile = pickFile ?? PickFileAsync;
        _checkChannels = checkChannels ?? (_ => Task.CompletedTask);
        _refresh = refresh ?? (() => Task.CompletedTask);
    }

    /// <summary>Where the import writes what it does: an operation in the Queue by default; tests replace it.</summary>
    internal Func<string, IOperationLog> OperationLogFactory { get; init; } = QueueOperationLog.Start;

    /// <summary>The checks started after the last import; finished when there are none.</summary>
    internal Task ChecksAfterImport { get; private set; } = Task.CompletedTask;

    public ObservableCollection<SubscriptionImportRow> Rows { get; } = new();

    public List<FormChoice<string>> AvailableVpnRoutes => VpnRoutes.Choices(_settings?.VpnGateways);

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _fileName = string.Empty;

    /// <summary>What was read from the file, or why it could not be read.</summary>
    [ObservableProperty]
    private string _status = string.Empty;

    [ObservableProperty]
    private bool _autoDownload;

    [ObservableProperty]
    private string _selectedVpnRoute = VpnRoutes.Default;

    /// <summary>Check each new channel right after the import, one after another like Check All.</summary>
    [ObservableProperty]
    private bool _checkAfterImport;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanImport))]
    private bool _isImporting;

    [ObservableProperty]
    private int _importDone;

    [ObservableProperty]
    private int _importTotal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult), nameof(CanImport), nameof(ResultText))]
    private string _resultSummary = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResultText))]
    private string _resultDetails = string.Empty;

    public bool HasRows => Rows.Count > 0;
    public bool HasResult => !string.IsNullOrEmpty(ResultSummary);
    public int SelectedCount => Rows.Count(r => r.IsSelected);
    public int SelectableCount => Rows.Count(r => r.CanSelect);
    public string SelectionText => Loc.F("SubscriptionImport.OfFileSelected", SelectedCount, SelectableCount);
    public bool CanImport => SelectedCount > 0 && !IsImporting && !HasResult;

    /// <summary>What "Copy result" copies.</summary>
    public string ResultText => string.IsNullOrEmpty(ResultDetails) ? ResultSummary : ResultSummary + Environment.NewLine + ResultDetails;

    [RelayCommand]
    private void Open()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "OpenSubscriptionImport" });
        Reset();
        OnPropertyChanged(nameof(AvailableVpnRoutes));
        IsOpen = true;
    }

    [RelayCommand]
    private void Close()
    {
        if (IsImporting)
            return;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "CloseSubscriptionImport", HadResult = HasResult });
        IsOpen = false;
        Reset();
    }

    private void Reset()
    {
        Rows.Clear();
        FileName = string.Empty;
        Status = string.Empty;
        AutoDownload = false;
        CheckAfterImport = false;
        SelectedVpnRoute = VpnRoutes.Default;
        ResultSummary = string.Empty;
        ResultDetails = string.Empty;
        SelectionChanged();
    }

    [RelayCommand]
    private async Task ChooseFileAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "ChooseSubscriptionFile" });
        var path = await _pickFile();
        if (string.IsNullOrEmpty(path))
        {
            _logger.LogDebug("Subscription file not chosen");
            return;
        }

        await LoadFileAsync(path);
    }

    /// <summary>Reads the file and shows what importing each row will do.</summary>
    internal async Task LoadFileAsync(string path)
    {
        Rows.Clear();
        ResultSummary = string.Empty;
        ResultDetails = string.Empty;
        FileName = Path.GetFileName(path);
        try
        {
            var list = await Task.Run(() => SubscriptionListParser.ReadFileAsync(path));
            var matches = await _subscriptionService.MatchManyAsync(list.Candidates);
            var rows = matches.Select(m => new SubscriptionImportRow(m, null, SelectionChanged))
                .Concat(list.Unreadable.Select(u => new SubscriptionImportRow(null, u, SelectionChanged)))
                .OrderBy(r => r.LineNumber)
                .ToList();
            foreach (var row in rows)
                Rows.Add(row);

            var channels = list.Candidates.Count(c => c.Kind == SubscriptionKind.Channel);
            var playlists = list.Candidates.Count - channels;
            Status = Loc.Together(
                Loc.F("SubscriptionImport.ChannelsAndPlaylistsIn", channels, playlists, FileName),
                list.Unreadable.Count > 0 ? Loc.F("SubscriptionImport.LinesNotReadable", list.Unreadable.Count) : string.Empty);
            _logger.LogInformation("Subscription file previewed: File={File}, Channels={Channels}, Playlists={Playlists}, Unreadable={Unreadable}, Selectable={Selectable}",
                path, channels, playlists, list.Unreadable.Count, SelectableCount);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not read the subscription file {File}", path);
            Status = Loc.F("SubscriptionImport.CouldNotRead", path, ex.Message);
        }

        SelectionChanged();
    }

    [RelayCommand]
    private void SelectAll()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "SelectAllSubscriptionsToImport" });
        foreach (var row in Rows)
            row.Select(true);
    }

    [RelayCommand]
    private void SelectNone()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "SelectNoSubscriptionsToImport" });
        foreach (var row in Rows)
            row.Select(false);
    }

    private void SelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectableCount));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(CanImport));
        OnPropertyChanged(nameof(HasRows));
    }

    /// <summary>Adds the ticked rows as one operation in the Queue, then shows what happened.</summary>
    [RelayCommand]
    private async Task ImportAsync()
    {
        if (!CanImport)
            return;
        var candidates = Rows.Where(r => r.IsSelected && r.Match != null).Select(r => r.Match!.Candidate).ToList();
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "ImportSubscriptions", File = FileName, Count = candidates.Count, AutoDownload, Route = SelectedVpnRoute, CheckAfterImport });

        IsImporting = true;
        ImportDone = 0;
        ImportTotal = candidates.Count;
        IOperationLog? log = null;
        try
        {
            log = OperationLogFactory(Loc.F("SubscriptionImport.ImportSubscriptionSFrom", candidates.Count, FileName));
            var result = await _subscriptionService.AddManyAsync(candidates, AutoDownload, _settings == null ? null : SelectedVpnRoute,
                new Progress<int>(done =>
                {
                    ImportDone = done;
                    log.Progress(done, candidates.Count);
                }));
            foreach (var line in result.Lines)
                log.Line(line.Message);
            log.Finish(result.Failed == 0, result.Summary);

            ResultDetails = Loc.Shown(result.Details);
            ResultSummary = Loc.Shown(result.Summary);
            _logger.LogInformation("Subscriptions imported: File={File}, {Summary}", FileName, result.Summary);
            await _refresh();

            var added = result.AddedChannelIds;
            if (CheckAfterImport && added.Count > 0)
            {
                _logger.LogInformation("Checking imported channels now: Count={Count}", added.Count);
                ChecksAfterImport = _checkChannels(added);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Importing subscriptions from {File} failed", FileName);
            log?.Finish(false, Loc.F("SubscriptionImport.ImportStopped", ex.Message));
            ResultDetails = string.Empty;
            ResultSummary = Loc.F("SubscriptionImport.ImportStoppedWhatWasAdded", ex.Message);
        }
        finally
        {
            IsImporting = false;
        }
    }

    private static async Task<string?> PickFileAsync()
    {
        var window = global::Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
        if (window == null)
            return null;

        return await FilePickers.PickFileAsync(window, new FilePickerOpenOptions
        {
            Title = Loc.T("SubscriptionImport.ChooseASubscriptionList"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(Loc.T("SubscriptionImport.SubscriptionLists")) { Patterns = ["*.csv", "*.opml", "*.xml", "*.txt"] },
                new FilePickerFileType(Loc.T("SubscriptionImport.AllFiles")) { Patterns = ["*.*"] }
            ]
        });
    }
}
