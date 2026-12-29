using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>A line of the Tidy files preview; a change can be left out before applying.</summary>
public sealed partial class TidyRow : ShownObject
{
    public TidyRow(TidyItem item)
    {
        Item = item;
        _isSelected = item.IsChange;
    }

    public TidyItem Item { get; }

    /// <summary>Applied with the others (changes only).</summary>
    [ObservableProperty]
    private bool _isSelected;

    public bool IsChange => Item.IsChange;

    public string Title => Item.Title;

    public string What => Item.Kind switch
    {
        TidyItemKind.Unplayable => Loc.T("Tidy.KindUnplayable"),
        TidyItemKind.DeleteUnplayable => Loc.T("Tidy.KindDeleteUnplayable"),
        TidyItemKind.FileMissing => Loc.T("Tidy.KindFileMissing"),
        TidyItemKind.NoThumbnail => Loc.T("Tidy.KindNoThumbnail"),
        TidyItemKind.NoMetadata => Loc.T("Tidy.KindNoMetadata"),
        TidyItemKind.DeleteFile or TidyItemKind.DeleteArchive => Loc.T("Tidy.KindDelete"),
        TidyItemKind.ConvertFile => Loc.T("Tidy.KindConvert"),
        TidyItemKind.RemoveVideo => Loc.T("Tidy.KindRemove"),
        _ => Loc.T("Tidy.KindMove")
    };

    public string Detail => Item.Path.Length == 0 ? Loc.T("Tidy.NoFile") : Item.Destination == null ? Item.Path : Loc.F("Tidy.MoveDetail", Item.Path, Item.Destination);
}

/// <summary>
/// Library → Tools → Tidy files (LI24): choose what to check and what to do with the files saved with the videos,
/// scan for a preview, leave out any change, then apply the rest.
/// </summary>
public sealed partial class TidyViewModel : ShownObject
{
    private readonly LibraryTidyService _tidy;
    private readonly ILoggerService _logger = LoggerService.ForContext<TidyViewModel>();
    private CancellationTokenSource? _scan;

    /// <param name="scope">The channel, playlist or library folder whose menu opened the window; null for the whole library.</param>
    public TidyViewModel(LibraryTidyService tidy, TidyScope? scope = null)
    {
        _tidy = tidy;
        Scope = scope;
        ActionChoices =
        [
            Loc.T("Tidy.ActionKeep"),
            Loc.T("Tidy.ActionDelete"),
            Loc.T("Tidy.ActionMoveToSubFolder"),
            Loc.T("Tidy.ActionMoveNextToVideo")
        ];
        _canCheckPlayable = tidy.CanCheckPlayable;
        if (!_canCheckPlayable)
        {
            _logger.LogWarning(
                "Tidy files: ffprobe (FFmpeg) was not found, so the playable check is turned off and the window points to Settings → Tools & updates");
        }
    }

    public TidyScope? Scope { get; }

    public bool IsWholeLibrary => Scope == null;

    public string Heading => Scope?.Kind switch
    {
        null => Loc.T("Tidy.Heading"),
        TidyScopeKind.Channel => Loc.F("Tidy.HeadingChannel", Scope.Name),
        TidyScopeKind.Playlist => Loc.F("Tidy.HeadingPlaylist", Scope.Name),
        _ => Loc.F("Tidy.HeadingFolder", Scope.Name)
    };

    public string WindowTitle => Scope == null ? Loc.T("Tidy.WindowTitle") : $"{Heading} – Jo3ba";

    /// <summary>The choices for each kind of file, in the order of <see cref="TidyFileAction"/>.</summary>
    public IReadOnlyList<ShownLabel> ActionChoices { get; }

    /// <summary>ffprobe is there: the playable check can be chosen. Without it the check is off and the window says why.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayableCheckUnavailable), nameof(CanDeleteUnplayable))]
    private bool _canCheckPlayable;

    /// <summary>ffprobe was not found: the window shows why the playable check is off, and a way to Settings.</summary>
    public bool PlayableCheckUnavailable => !CanCheckPlayable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDeleteUnplayable))]
    private bool _checkPlayable;

    /// <summary>Delete the files that check finds; the videos stay, not downloaded.</summary>
    [ObservableProperty]
    private bool _deleteUnplayable;

    /// <summary>Only files the scan looks at can be found unplayable.</summary>
    public bool CanDeleteUnplayable => CanCheckPlayable && CheckPlayable;

    [ObservableProperty]
    private bool _checkMissingFiles = true;

    [ObservableProperty]
    private bool _checkThumbnails = true;

    [ObservableProperty]
    private bool _checkMetadata = true;

    [ObservableProperty]
    private int _thumbnailAction;

    [ObservableProperty]
    private int _descriptionAction;

    [ObservableProperty]
    private int _infoFileAction;

    [ObservableProperty]
    private bool _deleteAnnotations;

    [ObservableProperty]
    private bool _convertWebp;

    [ObservableProperty]
    private bool _deleteDownloadArchive;

    [ObservableProperty]
    private bool _removeWithoutAddress;

    public ObservableCollection<TidyRow> Rows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    private bool _isBusy;

    public bool IsNotBusy => !IsBusy;

    [ObservableProperty]
    private string _progressText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _statusText = string.Empty;

    public bool HasStatus => !string.IsNullOrEmpty(StatusText);

    [ObservableProperty]
    private bool _isConfirmingApply;

    [ObservableProperty]
    private string _confirmText = string.Empty;

    /// <summary>The window closes.</summary>
    public event Action? CloseRequested;

    /// <summary>Records of videos changed: the library shows them again.</summary>
    public event Action? LibraryChanged;

    /// <summary>Settings → Tools & updates opens, where FFmpeg can be installed or located.</summary>
    public event Action? OpenFFmpegSettingsRequested;

    /// <summary>
    /// The playable check is asked for as chosen; the scan says when it was skipped because ffprobe was not found.
    /// </summary>
    internal TidyOptions Options => new()
    {
        CheckPlayable = CheckPlayable,
        DeleteUnplayable = DeleteUnplayable && CheckPlayable,
        CheckMissingFiles = CheckMissingFiles,
        CheckThumbnails = CheckThumbnails,
        CheckMetadata = CheckMetadata,
        Thumbnails = ActionAt(ThumbnailAction),
        Descriptions = ActionAt(DescriptionAction),
        InfoFiles = ActionAt(InfoFileAction),
        DeleteAnnotations = DeleteAnnotations,
        ConvertWebp = ConvertWebp,
        DeleteDownloadArchive = DeleteDownloadArchive,
        RemoveWithoutAddress = RemoveWithoutAddress
    };

    private static TidyFileAction ActionAt(int index) =>
        Enum.IsDefined(typeof(TidyFileAction), index) ? (TidyFileAction)index : TidyFileAction.Keep;

    private IReadOnlyList<TidyItem> SelectedChanges => Rows.Where(r => r.IsChange && r.IsSelected).Select(r => r.Item).ToList();

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private async Task ScanAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "TidyScan", Options });
        _scan?.Dispose();
        _scan = new CancellationTokenSource();
        IsBusy = true;
        IsConfirmingApply = false;
        StatusText = string.Empty;
        Rows.Clear();
        CanCheckPlayable = _tidy.CanCheckPlayable;
        var progress = new Progress<TidyProgress>(p => ProgressText = Loc.F("Tidy.Progress", p.Checked, p.Total));
        try
        {
            var plan = await _tidy.ScanAsync(Options, progress, _scan.Token, Scope);
            foreach (var item in plan.Items)
            {
                var row = new TidyRow(item);
                row.PropertyChanged += (_, _) => ApplyCommand.NotifyCanExecuteChanged();
                Rows.Add(row);
            }
            var found = plan.Items.Count(i => !i.IsChange);
            var changes = plan.Items.Count - found;
            StatusText = plan.Folders.Count == 0
                ? Loc.T("Tidy.NoFolders")
                : Loc.Together(
                    Loc.F("Tidy.ScanResult", plan.Videos, found, changes),
                    plan.Outside > 0 ? Loc.Text($" {Loc.F("Tidy.ScanOutside", plan.Outside)}") : string.Empty);
            if (plan.PlayableSkipped)
            {
                CanCheckPlayable = false;
                StatusText = Loc.Together(StatusText, Environment.NewLine, Loc.T("Tidy.PlayableSkipped"));
            }
        }
        catch (OperationCanceledException)
        {
            StatusText = Loc.T("Tidy.ScanStopped");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Tidy files: the scan failed");
            StatusText = Loc.F("Tidy.ScanFailed", ex.Message);
        }
        finally
        {
            ProgressText = string.Empty;
            IsBusy = false;
            ApplyCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>
    /// Checks for ffprobe again when the window is shown again, so FFmpeg installed or located in Settings turns the
    /// playable check on. Only turns it on: a scan finds out when it is gone.
    /// </summary>
    public void RefreshPlayableCheck()
    {
        if (CanCheckPlayable || !_tidy.CanCheckPlayable)
            return;
        _logger.LogInformation("Tidy files: ffprobe (FFmpeg) is found now, so the playable check can be chosen");
        CanCheckPlayable = true;
    }

    /// <summary>Opens Settings → Tools & updates, where FFmpeg can be installed or located.</summary>
    [RelayCommand]
    private void OpenFFmpegSettings()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "TidyOpenFFmpegSettings" });
        OpenFFmpegSettingsRequested?.Invoke();
    }

    [RelayCommand]
    private void CancelScan()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "TidyStop" });
        _scan?.Cancel();
    }

    private bool CanApply() => !IsBusy && Rows.Any(r => r.IsChange && r.IsSelected);

    /// <summary>Asks first: the preview's chosen changes, counted.</summary>
    [RelayCommand(CanExecute = nameof(CanApply))]
    private void Apply()
    {
        var changes = SelectedChanges;
        var converts = changes.Count(c => c.Kind == TidyItemKind.ConvertFile);
        var lines = new List<string>();
        var removals = changes.Count(c => c.Kind == TidyItemKind.RemoveVideo);
        var unplayable = changes.Count(c => c.Kind == TidyItemKind.DeleteUnplayable);
        if (converts + removals + unplayable < changes.Count)
        {
            lines.Add(Loc.F("Tidy.ConfirmApply", changes.Count(c => c.Kind is TidyItemKind.DeleteFile or TidyItemKind.DeleteArchive),
                changes.Count(c => c.Kind == TidyItemKind.MoveFile)));
        }

        if (unplayable > 0)
            lines.Add(Loc.F("Tidy.ConfirmUnplayable", unplayable));
        if (converts > 0)
            lines.Add(Loc.F("Tidy.ConfirmConvert", converts));
        if (changes.Any(c => c.Kind == TidyItemKind.DeleteArchive))
            lines.Add(Loc.T("Tidy.ConfirmArchive"));
        if (removals > 0)
            lines.Add(Loc.F("Tidy.ConfirmRemove", removals));
        ConfirmText = string.Join(Environment.NewLine, lines);
        IsConfirmingApply = true;
    }

    [RelayCommand]
    private void CancelApply() => IsConfirmingApply = false;

    [RelayCommand]
    private async Task ConfirmApplyAsync()
    {
        IsConfirmingApply = false;
        var changes = SelectedChanges;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "TidyApply", Count = changes.Count });
        IsBusy = true;
        try
        {
            var result = await _tidy.ApplyAsync(changes, scope: Scope);
            foreach (var row in Rows.Where(r => r.IsChange && r.IsSelected).ToList())
                Rows.Remove(row);
            StatusText = Loc.Together(
                Loc.F("Tidy.Applied", result.Deleted, result.Moved),
                result.Converted > 0 ? Loc.Text($" {Loc.F("Tidy.Converted", result.Converted)}") : string.Empty,
                result.Removed > 0 ? Loc.Text($" {Loc.F("Tidy.Removed", result.Removed)}") : string.Empty,
                result.Problems.Count > 0 ? Environment.NewLine + string.Join(Environment.NewLine, result.Problems) : string.Empty);
            LibraryChanged?.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Tidy files: applying the changes failed");
            StatusText = Loc.F("Tidy.ApplyFailed", ex.Message);
        }
        finally
        {
            OperationNotices.Raise(Loc.T("OperationNotices.Tidy"), StatusText ?? string.Empty);
            IsBusy = false;
            ApplyCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Choose every change in the preview.</summary>
    [RelayCommand]
    private void SelectAllChanges() => SelectChanges(true);

    /// <summary>Leave out every change in the preview.</summary>
    [RelayCommand]
    private void SelectNoChanges() => SelectChanges(false);

    private void SelectChanges(bool select)
    {
        foreach (var row in Rows.Where(r => r.IsChange))
            row.IsSelected = select;
        ApplyCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void Close()
    {
        _scan?.Cancel();
        CloseRequested?.Invoke();
    }
}
