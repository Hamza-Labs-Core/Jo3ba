using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>One discovered split video + audio pair shown in the Repair Split Downloads window.</summary>
public sealed partial class SplitDownloadRow : ShownObject
{
    public SplitDownloadRow(SplitDownloadPair pair)
    {
        Pair = pair;
        _isSelected = !pair.MergedFileAlreadyExists;
        _statusLabel = pair.MergedFileAlreadyExists ? Loc.T("SplitDownloadRepair.MergedExists") : Loc.T("Splash.Ready");
    }

    public SplitDownloadPair Pair { get; }

    public string Title => Pair.BaseStem;

    public string TargetLabel => $"→ {Path.GetFileName(Pair.OutputPath)}";

    public string SourceBadge => Pair.SourceKind != SplitPairSourceKind.SameStem ? Loc.T("SplitDownloadRepair.YtDlpParts") : Loc.T("SplitDownloadRepair.SameFileName");

    public string StreamDetails
    {
        get
        {
            var videoName = Path.GetFileName(Pair.VideoPath);
            var audioName = Path.GetFileName(Pair.AudioPath);
            var videoCodec = FormatVideoProbe(Pair.VideoProbe);
            var audioCodec = FormatAudioProbe(Pair.AudioProbe);
            var vSize = BackupService.FormatSize(Pair.VideoSizeBytes);
            var aSize = BackupService.FormatSize(Pair.AudioSizeBytes);

            var vPart = string.IsNullOrEmpty(videoCodec)
                ? Loc.F("SplitDownloadRepair.Video2", videoName, vSize)
                : Loc.F("SplitDownloadRepair.Video", videoName, videoCodec, vSize);
            var aPart = string.IsNullOrEmpty(audioCodec)
                ? Loc.F("SplitDownloadRepair.Audio2", audioName, aSize)
                : Loc.F("SplitDownloadRepair.Audio", audioName, audioCodec, aSize);

            if (Pair.SourceKind == SplitPairSourceKind.Leftover)
                return Pair.VideoPath.Length > 0 ? vPart : aPart;
            return $"{vPart}  +  {aPart}";
        }
    }

    public string FolderDetails => Pair.MergedFileAlreadyExists && !string.IsNullOrEmpty(Pair.ExistingMergedPath)
        ? Loc.F("SplitDownloadRepair.FolderExisting", Pair.Folder, Path.GetFileName(Pair.ExistingMergedPath))
        : Pair.Folder;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMerge))]
    [NotifyPropertyChangedFor(nameof(CanDeleteOriginals))]
    [NotifyPropertyChangedFor(nameof(CanDeleteSplitFiles))]
    [NotifyPropertyChangedFor(nameof(CanSelect))]
    [NotifyPropertyChangedFor(nameof(CanRemove))]
    private bool _isMerging;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMerge))]
    [NotifyPropertyChangedFor(nameof(CanPlay))]
    [NotifyPropertyChangedFor(nameof(HasMergedFile))]
    [NotifyPropertyChangedFor(nameof(CanDeleteOriginals))]
    [NotifyPropertyChangedFor(nameof(CanDeleteSplitFiles))]
    [NotifyPropertyChangedFor(nameof(CanSelect))]
    [NotifyPropertyChangedFor(nameof(IsWarning))]
    private bool _isRepaired;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDeleteOriginals))]
    [NotifyPropertyChangedFor(nameof(CanDeleteSplitFiles))]
    [NotifyPropertyChangedFor(nameof(CanSelect))]
    [NotifyPropertyChangedFor(nameof(IsWarning))]
    private bool _originalsDeleted;

    public string? PreservedOriginalVideoPath { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWarning))]
    private bool _hasFailed;

    [ObservableProperty]
    private string _statusLabel;

    [ObservableProperty]
    private string? _statusDetail;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPlay))]
    private string? _repairedOutputPath;

    public bool IsWarning => !IsRepaired && !OriginalsDeleted && !HasFailed && Pair.MergedFileAlreadyExists;

    public bool CanMerge => !IsMerging && !IsRepaired && !Pair.MergedFileAlreadyExists;

    public bool HasMergedFile => IsRepaired || Pair.MergedFileAlreadyExists;

    public bool CanDeleteOriginals => !IsMerging && !OriginalsDeleted && HasMergedFile;

    public bool CanDeleteSplitFiles => !IsMerging && !OriginalsDeleted && !HasMergedFile;

    public bool CanSelect => CanMerge || CanDeleteOriginals || CanDeleteSplitFiles;

    public bool CanRemove => !IsMerging;

    public string? PlayPath => !string.IsNullOrEmpty(RepairedOutputPath)
        ? RepairedOutputPath
        : Pair.MergedFileAlreadyExists ? Pair.ExistingMergedPath : null;

    public bool CanPlay => !string.IsNullOrEmpty(PlayPath);

    public string MergeTip => Loc.F("SplitDownloadRepair.MergeInto", Title, Path.GetFileName(Pair.OutputPath));

    public string DeleteOriginalsTip => Loc.F("SplitDownloadRepair.VerifyMergedFileHasNo", Title);

    public string DeleteSplitsTip => Loc.F("SplitDownloadRepair.DeleteSplitVideoAndAudio", Title);

    public string RemoveTip => Loc.F("SplitDownloadRepair.RemoveFromThisListWithout", Title);

    public string ShowInFolderTip => Loc.F("SplitDownloadRepair.ShowFilesForInFolder", Title);

    public string PlayTip => Loc.F("Duplicates.Play", Title);

    private static string FormatVideoProbe(MediaStreamSummary? probe)
    {
        if (probe == null)
            return string.Empty;
        var parts = new List<string>();
        if (probe.Width is > 0 && probe.Height is > 0)
            parts.Add($"{probe.Width}×{probe.Height}");
        if (!string.IsNullOrEmpty(probe.VideoCodec))
            parts.Add(probe.VideoCodec);
        return string.Join(" ", parts);
    }

    private static string FormatAudioProbe(MediaStreamSummary? probe)
    {
        if (probe == null || string.IsNullOrEmpty(probe.AudioCodec))
            return string.Empty;
        return probe.AudioCodec;
    }
}

/// <summary>
/// Library → Repair Split Downloads: finds downloads split into separate video + audio files,
/// merges them losslessly via FFmpeg (-c copy), optionally deletes the split originals, and links the DB.
/// </summary>
public partial class SplitDownloadRepairViewModel : ViewModelBase
{
    private readonly SplitDownloadRepairService _service;
    private readonly ILoggerService _logger;
    private CancellationTokenSource? _workCts;

    public SplitDownloadRepairViewModel(SplitDownloadRepairService service, ILoggerService? logger = null)
    {
        _service = service;
        _logger = logger ?? LoggerService.ForContext<SplitDownloadRepairViewModel>();
        _isFFmpegAvailable = _service.IsFFmpegAvailable();
    }

    public ObservableCollection<SplitDownloadRow> Rows { get; } = [];

    public event Action? CloseRequested;

    /// <summary>Raised after at least one split download was repaired so the library refreshes.</summary>
    public event Action? LibraryChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFFmpegWarning))]
    private bool _isFFmpegAvailable;

    public bool ShowFFmpegWarning => !IsFFmpegAvailable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    [NotifyCanExecuteChangedFor(nameof(RepairSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(VerifyAndDeleteAllOriginalsCommand))]
    private bool _isBusy;

    public bool IsNotBusy => !IsBusy;

    [ObservableProperty]
    private bool _useCustomFolder;

    [ObservableProperty]
    private string _customFolderPath = string.Empty;

    [ObservableProperty]
    private bool _probeStreams = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OriginalsModeHint))]
    private bool _deleteOriginals;

    [ObservableProperty]
    private bool _updateDatabase = true;

    [ObservableProperty]
    private string? _progressText;

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private bool _isIndeterminateProgress = true;

    [ObservableProperty]
    private string _statusText = Loc.T("SplitDownloadRepair.ChooseAFolderOrKeep");

    public int SelectedCount => Rows.Count(r => r.IsSelected && r.CanMerge);

    public int CleanupEligibleCount => Rows.Count(r => r.CanDeleteOriginals);

    public int SelectedCleanupCount => Rows.Count(r => r.IsSelected && r.CanDeleteOriginals);

    public string RepairSelectedLabel => SelectedCount > 0
        ? Loc.F("SplitDownloadRepair.RepairSelected2", SelectedCount)
        : Loc.T("SplitDownloadRepair.RepairSelected");

    public string CleanupAllLabel => SelectedCleanupCount > 0
        ? Loc.F("SplitDownloadRepair.VerifyDeleteSelected2", SelectedCleanupCount)
        : Loc.T("SplitDownloadRepair.VerifyDeleteSelected");

    public string OriginalsModeHint => DeleteOriginals
        ? Loc.T("SplitDownloadRepair.OriginalsModeDeleteHint")
        : Loc.T("SplitDownloadRepair.OriginalsModeKeepHint");

    partial void OnIsBusyChanged(bool value) => NotifySelectionChanged();

    /// <summary>
    /// Pre-selects a specific library (channel/playlist) folder when Repair Split is opened from that library,
    /// or resets to scanning all library folders when opened from All Videos.
    /// </summary>
    public void ConfigureTargetFolder(string? folderPath, string? sourceLabel = null)
    {
        if (IsBusy)
            return;

        var normalized = string.IsNullOrWhiteSpace(folderPath) ? string.Empty : folderPath.Trim();
        var useCustom = !string.IsNullOrEmpty(normalized);
        var changed = UseCustomFolder != useCustom ||
                      !string.Equals(CustomFolderPath, normalized, StringComparison.OrdinalIgnoreCase);

        UseCustomFolder = useCustom;
        CustomFolderPath = normalized;

        if (changed)
            Rows.Clear();

        if (useCustom)
        {
            var label = string.IsNullOrWhiteSpace(sourceLabel) ? normalized : $"{sourceLabel} ({normalized})";
            StatusText = Loc.F("SplitDownloadRepair.ReadyToScanClickScan", label);
        }
        else
        {
            StatusText = Loc.T("SplitDownloadRepair.ChooseAFolderOrKeep");
        }

        NotifySelectionChanged();
    }

    private void NotifySelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(CleanupEligibleCount));
        OnPropertyChanged(nameof(SelectedCleanupCount));
        OnPropertyChanged(nameof(RepairSelectedLabel));
        OnPropertyChanged(nameof(CleanupAllLabel));
        RepairSelectedCommand.NotifyCanExecuteChanged();
        VerifyAndDeleteAllOriginalsCommand.NotifyCanExecuteChanged();
    }

    private bool CanRepairSelected() => IsNotBusy && IsFFmpegAvailable && SelectedCount > 0;

    private bool CanVerifyAndDeleteAllOriginals() => IsNotBusy && SelectedCleanupCount > 0;

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private async Task ScanAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "ScanSplitDownloads", UseCustomFolder, CustomFolderPath, ProbeStreams });

        _workCts = new CancellationTokenSource();
        IsBusy = true;
        IsIndeterminateProgress = true;
        ProgressPercent = 0;
        ProgressText = Loc.T("SplitDownloadRepair.ScanningFoldersForSplitVideo");
        IsFFmpegAvailable = _service.IsFFmpegAvailable();

        try
        {
            IReadOnlyList<string> folders;
            if (UseCustomFolder)
            {
                if (string.IsNullOrWhiteSpace(CustomFolderPath))
                {
                    StatusText = Loc.T("SplitDownloadRepair.ChooseAFolderToScan");
                    return;
                }

                folders = [CustomFolderPath.Trim()];
            }
            else
            {
                folders = await _service.GetLibraryScanFoldersAsync(_workCts.Token);
            }

            var progress = new Progress<SplitScanProgress>(p =>
            {
                ProgressText = Loc.Join(" · ",
                [
                    Loc.F(p.FoldersScanned == 1 ? "SplitDownloadRepair.Scanned1Folder" : "SplitDownloadRepair.ScannedFolders", p.FoldersScanned),
                    Loc.F("SplitDownloadRepair.FilesExamined", p.FilesExamined),
                    Loc.F(p.PairsFound == 1 ? "SplitDownloadRepair.OneSplitPairFound" : "SplitDownloadRepair.SplitPairsFound", p.PairsFound)
                ]);
            });

            var result = await Task.Run(
                () => _service.ScanAsync(folders, ProbeStreams, progress, _workCts.Token),
                _workCts.Token);

            IsFFmpegAvailable = result.FFmpegAvailable;
            ClearRows();
            foreach (var pair in result.Pairs)
            {
                var row = new SplitDownloadRow(pair);
                row.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(SplitDownloadRow.IsSelected))
                        NotifySelectionChanged();
                };
                Rows.Add(row);
            }

            NotifySelectionChanged();

            if (!string.IsNullOrEmpty(result.ErrorMessage))
            {
                StatusText = Loc.Shown(result.ErrorMessage);
            }
            else if (result.Pairs.Count == 0)
            {
                var skippedNote = result.PartialFilesSkipped > 0
                    ? Loc.F(result.PartialFilesSkipped == 1 ? "SplitDownloadRepair.OneIncompleteFileSkipped" : "SplitDownloadRepair.IncompleteFilesSkipped",
                        result.PartialFilesSkipped)
                    : string.Empty;
                StatusText = Loc.Together(
                    Loc.F(result.FoldersScanned.Count == 1 ? "SplitDownloadRepair.NoSplitsAcross1Folder" : "SplitDownloadRepair.NoSplitsAcrossFolders",
                        result.FoldersScanned.Count),
                    skippedNote,
                    ".");
            }
            else
            {
                var readyCount = result.Pairs.Count(p => !p.MergedFileAlreadyExists);
                var existingCount = result.Pairs.Count - readyCount;
                var existingNote = existingCount > 0 ? Loc.F("SplitDownloadRepair.AlreadyHaveAMergedFile", existingCount) : string.Empty;
                StatusText = Loc.Together(
                    Loc.F(result.Pairs.Count == 1 ? "SplitDownloadRepair.Found1SplitDownload" : "SplitDownloadRepair.FoundNSplitDownloads", result.Pairs.Count),
                    ": ",
                    Loc.F(readyCount == 1 ? "SplitDownloadRepair.OneReadyToMerge" : "SplitDownloadRepair.NReadyToMerge", readyCount),
                    existingNote,
                    ".");
            }
        }
        catch (OperationCanceledException)
        {
            StatusText = Loc.T("SplitDownloadRepair.ScanStopped");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Split download scan failed");
            StatusText = Loc.F("SplitDownloadRepair.ScanFailed", ex.Message);
        }
        finally
        {
            IsBusy = false;
            ProgressText = null;
            _workCts?.Dispose();
            _workCts = null;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRepairSelected))]
    private async Task RepairSelectedAsync()
    {
        var targets = Rows.Where(r => r.IsSelected && r.CanMerge).ToList();
        if (targets.Count == 0)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "RepairSelectedSplitDownloads", Count = targets.Count, DeleteOriginals, UpdateDatabase });

        await RepairRowsAsync(targets);
    }

    [RelayCommand]
    private async Task RepairRowAsync(SplitDownloadRow? row)
    {
        if (row == null || !row.CanMerge || IsBusy)
            return;

        if (!IsFFmpegAvailable)
        {
            IsFFmpegAvailable = _service.IsFFmpegAvailable();
            if (!IsFFmpegAvailable)
            {
                StatusText = Loc.T("SplitDownloadRepair.FFmpegWasNotFoundConfigure");
                return;
            }
        }

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "RepairSingleSplitDownload", Stem = row.Title, DeleteOriginals, UpdateDatabase });

        await RepairRowsAsync([row]);
    }

    private async Task RepairRowsAsync(IReadOnlyList<SplitDownloadRow> targets)
    {
        _workCts = new CancellationTokenSource();
        IsBusy = true;
        IsIndeterminateProgress = false;
        ProgressPercent = 0;

        var succeeded = 0;
        var failed = 0;

        try
        {
            for (var i = 0; i < targets.Count; i++)
            {
                _workCts.Token.ThrowIfCancellationRequested();
                var row = targets[i];
                row.IsMerging = true;
                row.HasFailed = false;
                row.StatusLabel = Loc.T("SplitDownloadRepair.Merging");
                row.StatusDetail = null;
                ProgressText = Loc.F("SplitDownloadRepair.MergingOf", i + 1, targets.Count, row.Title);
                ProgressPercent = (double)i / targets.Count * 100.0;

                var result = await Task.Run(
                    () => _service.RepairPairAsync(row.Pair, DeleteOriginals, UpdateDatabase, _workCts.Token),
                    _workCts.Token);

                row.IsMerging = false;
                if (result.Success)
                {
                    succeeded++;
                    row.IsRepaired = true;
                    row.IsSelected = false;
                    row.RepairedOutputPath = result.OutputPath;
                    row.PreservedOriginalVideoPath = result.PreservedOriginalVideoPath;
                    row.OriginalsDeleted = result.DeletedOriginals;
                    row.StatusLabel = result.DeletedOriginals ? Loc.T("SplitDownloadRepair.RepairedCleaned") : Loc.T("SplitDownloadRepair.Repaired");
                    var sizeText = BackupService.FormatSize(result.OutputSizeBytes);
                    var dbNote = result.LinkedVideoId != null ? Loc.T("SplitDownloadRepair.LinkedInLibrary") : string.Empty;
                    var cleanNote = result.DeletedOriginals ? Loc.T("SplitDownloadRepair.OriginalsRemoved") : Loc.T("SplitDownloadRepair.SplitFilesKeptClickCheck");
                    row.StatusDetail = Loc.F("SplitDownloadRepair.Saved", Path.GetFileName(result.OutputPath), sizeText, dbNote, cleanNote);
                }
                else
                {
                    failed++;
                    row.HasFailed = true;
                    row.StatusLabel = Loc.T("Common.Failed");
                    row.StatusDetail = Loc.Shown(result.ErrorMessage);
                }

                ProgressPercent = (double)(i + 1) / targets.Count * 100.0;
            }

            if (succeeded > 0)
                LibraryChanged?.Invoke();

            StatusText = failed == 0
                ? Loc.F(succeeded == 1 ? "SplitDownloadRepair.Repaired1SplitDownload" : "SplitDownloadRepair.RepairedNSplitDownloads", succeeded)
                : Loc.F("SplitDownloadRepair.RepairedFailedCheckIndividualRows", succeeded, failed);
        }
        catch (OperationCanceledException)
        {
            foreach (var row in targets.Where(r => r.IsMerging))
            {
                row.IsMerging = false;
                row.StatusLabel = Loc.T("Splash.Ready");
            }

            if (succeeded > 0)
                LibraryChanged?.Invoke();

            StatusText = Loc.F(targets.Count == 1 ? "SplitDownloadRepair.StoppedAfterRepairing1" : "SplitDownloadRepair.StoppedAfterRepairingN",
                succeeded, targets.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Batch split repair failed");
            StatusText = Loc.F("SplitDownloadRepair.RepairStoppedWithAnError", ex.Message);
        }
        finally
        {
            IsBusy = false;
            ProgressText = null;
            IsIndeterminateProgress = true;
            NotifySelectionChanged();
            _workCts?.Dispose();
            _workCts = null;
        }
    }

    [RelayCommand]
    private async Task VerifyAndDeleteOriginalsAsync(SplitDownloadRow? row)
    {
        if (row == null || !row.CanDeleteOriginals || IsBusy)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "VerifyAndDeleteSingleSplitOriginals", Stem = row.Title });

        await CleanupRowsAsync([row]);
    }

    [RelayCommand(CanExecute = nameof(CanVerifyAndDeleteAllOriginals))]
    private async Task VerifyAndDeleteAllOriginalsAsync()
    {
        var targets = Rows.Where(r => r.IsSelected && r.CanDeleteOriginals).ToList();
        if (targets.Count == 0)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "VerifyAndDeleteSelectedSplitOriginals", Count = targets.Count });

        await CleanupRowsAsync(targets);
    }

    private async Task CleanupRowsAsync(IReadOnlyList<SplitDownloadRow> targets)
    {
        _workCts = new CancellationTokenSource();
        IsBusy = true;
        IsIndeterminateProgress = false;
        ProgressPercent = 0;

        var cleaned = 0;
        var refused = 0;
        long totalReclaimed = 0;

        try
        {
            for (var i = 0; i < targets.Count; i++)
            {
                _workCts.Token.ThrowIfCancellationRequested();
                var row = targets[i];
                row.IsMerging = true;
                row.HasFailed = false;
                row.StatusLabel = Loc.T("SplitDownloadRepair.Verifying");
                row.StatusDetail = null;
                ProgressText = Loc.F("SplitDownloadRepair.VerifyingMergedFileOf", i + 1, targets.Count, row.Title);
                ProgressPercent = (double)i / targets.Count * 100.0;

                var result = await Task.Run(
                    () => _service.VerifyAndDeleteOriginalsAsync(
                        row.Pair,
                        row.PlayPath,
                        row.PreservedOriginalVideoPath,
                        UpdateDatabase,
                        _workCts.Token),
                    _workCts.Token);

                row.IsMerging = false;
                if (result.Success)
                {
                    cleaned++;
                    totalReclaimed += result.ReclaimedBytes;
                    row.OriginalsDeleted = true;
                    row.IsRepaired = true;
                    row.IsSelected = false;
                    row.StatusLabel = Loc.T("SplitDownloadRepair.VerifiedCleaned");
                    var freedText = BackupService.FormatSize(result.ReclaimedBytes);
                    var probeNote = result.MergedProbe != null ? Loc.T("SplitDownloadRepair.MergedFilePassedFfprobeCheck") : Loc.T("SplitDownloadRepair.MergedFileVerified");
                    row.StatusDetail = result.DeletedFileCount > 0
                        ? Loc.Together(probeNote, " · ", Loc.F(result.DeletedFileCount == 1 ? "SplitDownloadRepair.Deleted1SplitFile" : "SplitDownloadRepair.DeletedNSplitFiles",
                            result.DeletedFileCount, freedText))
                        : Loc.Together(probeNote, " · ", Loc.T("SplitDownloadRepair.SplitFilesWereAlreadyGone"));
                }
                else
                {
                    refused++;
                    row.HasFailed = true;
                    row.StatusLabel = Loc.T("SplitDownloadRepair.CheckFailed");
                    row.StatusDetail = Loc.Shown(result.ErrorMessage);
                }

                ProgressPercent = (double)(i + 1) / targets.Count * 100.0;
            }

            if (cleaned > 0)
                LibraryChanged?.Invoke();

            var freedSummary = BackupService.FormatSize(totalReclaimed);
            StatusText = refused == 0
                ? Loc.F(cleaned == 1 ? "SplitDownloadRepair.VerifiedCleaned1" : "SplitDownloadRepair.VerifiedCleanedN", cleaned, freedSummary)
                : Loc.F("SplitDownloadRepair.CleanedFreedKeptWhoseMerged", cleaned, freedSummary, refused);
        }
        catch (OperationCanceledException)
        {
            foreach (var row in targets.Where(r => r.IsMerging))
            {
                row.IsMerging = false;
                row.StatusLabel = row.Pair.MergedFileAlreadyExists ? Loc.T("SplitDownloadRepair.MergedExists") : Loc.T("SplitDownloadRepair.Repaired");
            }

            if (cleaned > 0)
                LibraryChanged?.Invoke();

            StatusText = Loc.F(targets.Count == 1 ? "SplitDownloadRepair.StoppedAfterCleaning1" : "SplitDownloadRepair.StoppedAfterCleaningN",
                cleaned, targets.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Split originals verification/cleanup failed");
            StatusText = Loc.F("SplitDownloadRepair.CleanupStoppedWithAnError", ex.Message);
        }
        finally
        {
            IsBusy = false;
            ProgressText = null;
            IsIndeterminateProgress = true;
            NotifySelectionChanged();
            _workCts?.Dispose();
            _workCts = null;
        }
    }

    [RelayCommand]
    private async Task DeleteSplitFilesAsync(SplitDownloadRow? row)
    {
        if (row == null || !row.CanDeleteSplitFiles || IsBusy)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "DeleteSplitFiles", Stem = row.Title, VideoPath = row.Pair.VideoPath, AudioPath = row.Pair.AudioPath });

        IsBusy = true;
        row.IsMerging = true;
        row.StatusLabel = Loc.T("SplitDownloadRepair.Deleting");

        try
        {
            var result = await Task.Run(() => _service.DeleteSplitFiles(row.Pair, row.PreservedOriginalVideoPath));
            row.IsMerging = false;

            if (result.Success)
            {
                Rows.Remove(row);
                var freedText = BackupService.FormatSize(result.ReclaimedBytes);
                StatusText = result.DeletedFileCount > 0
                    ? Loc.F(result.DeletedFileCount == 1 ? "SplitDownloadRepair.Deleted1SplitFileFor" : "SplitDownloadRepair.DeletedNSplitFilesFor",
                        result.DeletedFileCount, row.Title, freedText)
                    : Loc.F("SplitDownloadRepair.SplitFilesForWereAlready", row.Title);
            }
            else
            {
                row.HasFailed = true;
                row.StatusLabel = Loc.T("Library.DeleteFailed");
                row.StatusDetail = Loc.Shown(result.ErrorMessage);
                StatusText = Loc.Shown(result.ErrorMessage) ?? Loc.F("SplitDownloadRepair.CouldNotDeleteSplitFiles2", row.Title);
            }
        }
        catch (Exception ex)
        {
            row.IsMerging = false;
            row.HasFailed = true;
            row.StatusLabel = Loc.T("Library.DeleteFailed");
            row.StatusDetail = Loc.Shown(ex.Message);
            _logger.LogError(ex, "Could not delete split files for {Stem}", row.Title);
            StatusText = Loc.F("SplitDownloadRepair.CouldNotDeleteSplitFiles", ex.Message);
        }
        finally
        {
            IsBusy = false;
            NotifySelectionChanged();
        }
    }

    [RelayCommand]
    private void RemoveRow(SplitDownloadRow? row)
    {
        if (row == null || IsBusy || row.IsMerging)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "RemoveSplitDownloadRow", Stem = row.Title });

        if (Rows.Remove(row))
        {
            StatusText = Loc.F("SplitDownloadRepair.RemovedFromTheListFiles", row.Title);
            NotifySelectionChanged();
        }
    }

    [RelayCommand]
    private void SelectAll()
    {
        foreach (var row in Rows)
        {
            if (row.CanSelect)
                row.IsSelected = true;
        }

        NotifySelectionChanged();
    }

    [RelayCommand]
    private void SelectNone()
    {
        foreach (var row in Rows)
            row.IsSelected = false;

        NotifySelectionChanged();
    }

    [RelayCommand]
    private void CancelWork()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "CancelSplitRepair" });
        _workCts?.Cancel();
    }

    [RelayCommand]
    private void ShowInFolder(SplitDownloadRow? row)
    {
        if (row == null)
            return;

        var target = !string.IsNullOrEmpty(row.RepairedOutputPath) && File.Exists(row.RepairedOutputPath)
            ? row.RepairedOutputPath
            : File.Exists(row.Pair.VideoPath)
                ? row.Pair.VideoPath
                : row.Pair.AudioPath;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "ShowSplitDownloadInFolder", Target = target, Folder = row.Pair.Folder });

        try
        {
            SystemShell.RevealFile(target, row.Pair.Folder);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not reveal split download file {Target}", target);
            StatusText = Loc.F("SplitDownloadRepair.CouldNotOpenFolder", ex.Message);
        }
    }

    [RelayCommand]
    private void Close()
    {
        _workCts?.Cancel();
        CloseRequested?.Invoke();
    }

    private void ClearRows()
    {
        Rows.Clear();
    }
}
