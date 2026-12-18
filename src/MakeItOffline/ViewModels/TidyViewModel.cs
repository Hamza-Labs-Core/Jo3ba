using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>A line of the Tidy files preview; a change can be left out before applying.</summary>
public sealed partial class TidyRow : ObservableObject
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
        TidyItemKind.FileMissing => Loc.T("Tidy.KindFileMissing"),
        TidyItemKind.NoThumbnail => Loc.T("Tidy.KindNoThumbnail"),
        TidyItemKind.NoMetadata => Loc.T("Tidy.KindNoMetadata"),
        TidyItemKind.DeleteFile => Loc.T("Tidy.KindDelete"),
        _ => Loc.T("Tidy.KindMove")
    };

    public string Detail => Item.Destination == null ? Item.Path : Loc.F("Tidy.MoveDetail", Item.Path, Item.Destination);
}

/// <summary>
/// Library → Tools → Tidy files (LI24): choose what to check and what to do with the files saved with the videos,
/// scan for a preview, leave out any change, then apply the rest.
/// </summary>
public sealed partial class TidyViewModel : ObservableObject
{
    private readonly LibraryTidyService _tidy;
    private readonly ILoggerService _logger = LoggerService.ForContext<TidyViewModel>();
    private CancellationTokenSource? _scan;

    public TidyViewModel(LibraryTidyService tidy)
    {
        _tidy = tidy;
        ActionChoices =
        [
            Loc.T("Tidy.ActionKeep"),
            Loc.T("Tidy.ActionDelete"),
            Loc.T("Tidy.ActionMoveToSubFolder"),
            Loc.T("Tidy.ActionMoveNextToVideo")
        ];
        CanCheckPlayable = tidy.CanCheckPlayable;
    }

    /// <summary>The choices for each kind of file, in the order of <see cref="TidyFileAction"/>.</summary>
    public IReadOnlyList<string> ActionChoices { get; }

    /// <summary>ffprobe is there: the playable check can be chosen.</summary>
    public bool CanCheckPlayable { get; }

    [ObservableProperty]
    private bool _checkPlayable;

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

    internal TidyOptions Options => new()
    {
        CheckPlayable = CheckPlayable && CanCheckPlayable,
        CheckMissingFiles = CheckMissingFiles,
        CheckThumbnails = CheckThumbnails,
        CheckMetadata = CheckMetadata,
        Thumbnails = ActionAt(ThumbnailAction),
        Descriptions = ActionAt(DescriptionAction),
        InfoFiles = ActionAt(InfoFileAction),
        DeleteAnnotations = DeleteAnnotations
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
        var progress = new Progress<TidyProgress>(p => ProgressText = Loc.F("Tidy.Progress", p.Checked, p.Total));
        try
        {
            var plan = await _tidy.ScanAsync(Options, progress, _scan.Token);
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
                : Loc.F("Tidy.ScanResult", plan.Videos, found, changes) +
                  (plan.Outside > 0 ? " " + Loc.F("Tidy.ScanOutside", plan.Outside) : string.Empty);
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
        ConfirmText = Loc.F("Tidy.ConfirmApply", changes.Count(c => c.Kind == TidyItemKind.DeleteFile),
            changes.Count(c => c.Kind == TidyItemKind.MoveFile));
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
            var result = await _tidy.ApplyAsync(changes);
            foreach (var row in Rows.Where(r => r.IsChange && r.IsSelected).ToList())
                Rows.Remove(row);
            StatusText = Loc.F("Tidy.Applied", result.Deleted, result.Moved) +
                         (result.Problems.Count > 0 ? Environment.NewLine + string.Join(Environment.NewLine, result.Problems) : string.Empty);
            LibraryChanged?.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Tidy files: applying the changes failed");
            StatusText = Loc.F("Tidy.ApplyFailed", ex.Message);
        }
        finally
        {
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
