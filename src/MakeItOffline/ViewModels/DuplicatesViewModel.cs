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
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>Base marker for flattened virtualized rows in the Find duplicates list.</summary>
public abstract partial class DuplicateListItem : ShownObject;

/// <summary>Virtualized group header row in the Find duplicates list.</summary>
public sealed partial class DuplicateGroupHeaderItem : DuplicateListItem
{
    public DuplicateGroupHeaderItem(DuplicateGroupRow group)
    {
        Group = group;
        Reason = Loc.Shown(group.Reason);
        CountLabel = Loc.F("Duplicates.CopiesFormat", group.Videos.Count);
    }

    public DuplicateGroupRow Group { get; }
    public string Reason { get; }

    [ObservableProperty]
    private string _countLabel;
}

/// <summary>A video in a group, as the Find duplicates window shows it.</summary>
public sealed partial class DuplicateVideoRow : DuplicateListItem
{
    public DuplicateVideoRow(DuplicateVideo video)
    {
        Video = video;
        _fileExistsOnDisk = video.FileExistsOnDisk;
    }

    public DuplicateVideo Video { get; }

    public string Title => Video.Title;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DiskStatusLabel))]
    [NotifyPropertyChangedFor(nameof(IsOnDisk))]
    [NotifyPropertyChangedFor(nameof(IsMissingOnDisk))]
    [NotifyPropertyChangedFor(nameof(IsNotDownloaded))]
    [NotifyPropertyChangedFor(nameof(CanPlay))]
    private bool? _fileExistsOnDisk;

    public bool IsNotDownloaded => string.IsNullOrEmpty(Video.FilePath);
    public bool IsOnDisk => !IsNotDownloaded && FileExistsOnDisk == true;
    public bool IsMissingOnDisk => !IsNotDownloaded && FileExistsOnDisk == false;

    public string DiskStatusLabel => IsNotDownloaded
        ? Loc.T("Duplicates.DBOnly")
        : FileExistsOnDisk switch
        {
            true => Loc.T("Duplicates.OnDisk"),
            false => Loc.T("Duplicates.MissingOnDisk"),
            null => Loc.T("Duplicates.NotChecked")
        };

    public bool CanPlay => !IsNotDownloaded && FileExistsOnDisk != false;

    public string Details => string.Join("  ·  ", new[]
    {
        Video.Channel == null ? null : Loc.F("DownloadRules.Channel", Video.Channel),
        Video.Folder ?? Loc.T("Duplicates.NotDownloaded"),
        Video.SizeBytes is long size ? BackupService.FormatSize(size) : null
    }.Where(p => !string.IsNullOrEmpty(p)));

    public bool HasFolder => Video.Folder != null;

    public string PlayTip => Loc.F("Duplicates.Play", Video.Title);

    public string OpenFolderTip => Loc.F("Duplicates.OpenTheFolderOf", Video.Title);

    public string RemoveTip => Loc.F("Duplicates.RemoveFromTheLibrary", Video.Title);
}

/// <summary>A group of videos that are the same.</summary>
public sealed class DuplicateGroupRow(DuplicateGroup group) : ShownItem
{
    public string Reason { get; } = Loc.Shown(group.Reason);

    public ObservableCollection<DuplicateVideoRow> Videos { get; } = new(group.Videos.Select(v => new DuplicateVideoRow(v)));
}

/// <summary>
/// Library → Find duplicates: virtualized groups of the same video (by video ID, or by file contents),
/// disk-existence verification, Play, Show in Explorer (with file selected), and clear DB-only vs DB + file removal.
/// </summary>
public partial class DuplicatesViewModel : ViewModelBase
{
    private readonly LibraryDuplicateFinder _finder;
    private readonly ILoggerService _logger;
    private CancellationTokenSource? _search;
    private CancellationTokenSource? _diskCheckCts;

    public DuplicatesViewModel(LibraryDuplicateFinder finder)
    {
        _finder = finder;
        _logger = LoggerService.ForContext<DuplicatesViewModel>();
    }

    public ObservableCollection<DuplicateGroupRow> Groups { get; } = [];

    /// <summary>Flattened virtualized items (headers + video rows) bound to the ListBox so huge duplicate lists never freeze.</summary>
    public ObservableCollection<DuplicateListItem> DisplayItems { get; } = [];

    public event Action? CloseRequested;

    /// <summary>Raised after a video was removed, so the library list reads it again.</summary>
    public event Action? LibraryChanged;

    /// <summary>Also hash files of the same size to find copies under other addresses (slower; hashes are kept).</summary>
    [ObservableProperty]
    private bool _compareFiles;

    /// <summary>Verify on disk whether each duplicate's file still exists.</summary>
    [ObservableProperty]
    private bool _checkFilesExist = true;

    /// <summary>Remove from library also deletes the video's file and its side files, after a confirmation.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemoveActionLabel))]
    [NotifyPropertyChangedFor(nameof(RemoveModeHint))]
    private bool _alsoDeleteFiles;

    public string RemoveActionLabel => AlsoDeleteFiles ? Loc.T("Duplicates.DeleteDBFile") : Loc.T("Duplicates.RemoveDBOnly");

    public string RemoveModeHint => AlsoDeleteFiles
        ? Loc.T("Duplicates.DeletesTheDatabaseEntryAND")
        : Loc.T("Duplicates.RemovesTheDatabaseEntryOnly");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyCanExecuteChangedFor(nameof(FindCommand), nameof(RemoveNotDownloadedCommand), nameof(ConfirmRemoveNotDownloadedCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string? _progressText;

    /// <summary>What the last search or removal did, or what went wrong; shown with the log buttons.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string? _statusText;

    /// <summary>The video waiting for "Delete files" to be confirmed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConfirmingDelete), nameof(ConfirmText))]
    private DuplicateVideoRow? _pendingDelete;

    public bool IsNotBusy => !IsBusy;

    /// <summary>The question before the copies that are not downloaded are removed.</summary>
    [ObservableProperty]
    private bool _isConfirmingNotDownloaded;

    /// <summary>Copies without a file, each with a copy that has one. Marked copies are left to the user.</summary>
    private List<(DuplicateVideoRow Copy, DuplicateVideoRow Kept)> NotDownloadedCopies() => Groups
        .Select(g => (g.Videos, Kept: g.Videos.FirstOrDefault(v => v.IsOnDisk) ?? g.Videos.FirstOrDefault(v => v.CanPlay)))
        .Where(g => g.Kept != null)
        .SelectMany(g => g.Videos.Where(v => v.IsNotDownloaded && !v.Video.IsMarked).Select(v => (v, g.Kept!)))
        .ToList();

    public bool HasNotDownloadedCopies => NotDownloadedCopies().Count > 0;

    public string RemoveNotDownloadedLabel => Loc.F("Duplicates.RemoveNotDownloaded", NotDownloadedCopies().Count);

    public string RemoveNotDownloadedQuestion => Loc.F("Duplicates.RemoveNotDownloadedQuestion", NotDownloadedCopies().Count);

    private void NotDownloadedCopiesChanged()
    {
        IsConfirmingNotDownloaded = false;
        OnPropertyChanged(nameof(HasNotDownloadedCopies));
        OnPropertyChanged(nameof(RemoveNotDownloadedLabel));
        OnPropertyChanged(nameof(RemoveNotDownloadedQuestion));
    }

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private void RemoveNotDownloaded()
    {
        PendingDelete = null;
        IsConfirmingNotDownloaded = true;
    }

    [RelayCommand]
    private void CancelRemoveNotDownloaded() => IsConfirmingNotDownloaded = false;

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private async Task ConfirmRemoveNotDownloadedAsync()
    {
        IsConfirmingNotDownloaded = false;
        var copies = NotDownloadedCopies();
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "RemoveDuplicatesNotDownloaded", copies.Count });
        IsBusy = true;
        ProgressText = Loc.T("Library.RemovingVideosStatus");
        try
        {
            var result = await _finder.RemoveNotDownloadedAsync(copies.Select(c => (c.Copy.Video.Id, c.Kept.Video.Id)).ToList());
            var gone = result.RemovedIds.ToHashSet();
            foreach (var group in Groups.ToList())
            {
                foreach (var row in group.Videos.Where(v => gone.Contains(v.Video.Id)).ToList())
                    group.Videos.Remove(row);
                if (group.Videos.Count < 2)
                    Groups.Remove(group);
            }

            RebuildDisplayItems();
            StatusText = Loc.Join(" ", new[] { Loc.F("Duplicates.RemovedNotDownloaded", gone.Count) }.Concat(result.Problems));
            LibraryChanged?.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not remove the duplicates that are not downloaded");
            StatusText = Loc.F("Duplicates.CouldNotRemove", Loc.F("Duplicates.CopiesFormat", copies.Count), ex.Message);
        }
        finally
        {
            IsBusy = false;
            ProgressText = null;
        }
    }

    public bool HasStatus => !string.IsNullOrEmpty(StatusText);

    public bool IsConfirmingDelete => PendingDelete != null;

    public string ConfirmText => PendingDelete == null
        ? string.Empty
        : Loc.F("Duplicates.DeleteAndItsThumbnailSubtitles", PendingDelete.Video.FilePath);

    partial void OnCheckFilesExistChanged(bool value)
    {
        if (Groups.Count == 0)
            return;

        if (!value)
        {
            _diskCheckCts?.Cancel();
            foreach (var row in Groups.SelectMany(g => g.Videos))
                row.FileExistsOnDisk = null;
            NotDownloadedCopiesChanged();
            return;
        }

        _ = RefreshDiskStatusAsync();
    }

    private async Task RefreshDiskStatusAsync()
    {
        _diskCheckCts?.Cancel();
        _diskCheckCts?.Dispose();
        var cts = new CancellationTokenSource();
        _diskCheckCts = cts;

        var rows = Groups.SelectMany(g => g.Videos).ToList();
        try
        {
            var results = await Task.Run(() =>
            {
                var map = new Dictionary<DuplicateVideoRow, bool?>();
                foreach (var row in rows)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    map[row] = string.IsNullOrEmpty(row.Video.FilePath)
                        ? null
                        : File.Exists(row.Video.FilePath);
                }
                return map;
            }, cts.Token);

            foreach (var (row, exists) in results)
                row.FileExistsOnDisk = exists;
            NotDownloadedCopiesChanged();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Could not refresh disk status for duplicates: {Error}", ex.Message);
        }
    }

    private void RebuildDisplayItems()
    {
        DisplayItems.Clear();
        foreach (var group in Groups)
        {
            DisplayItems.Add(new DuplicateGroupHeaderItem(group));
            foreach (var video in group.Videos)
                DisplayItems.Add(video);
        }

        NotDownloadedCopiesChanged();
    }

    public Task<Video?> LoadVideoForPlaybackAsync(DuplicateVideoRow? row) =>
        row == null ? Task.FromResult<Video?>(null) : _finder.GetVideoAsync(row.Video.Id);

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private async Task FindAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "FindDuplicates", CompareFiles, CheckFilesExist });
        _search = new CancellationTokenSource();
        IsBusy = true;
        ProgressText = Loc.T("Duplicates.LookingForDuplicates");
        try
        {
            var progress = new Progress<(int Done, int Total)>(p =>
                ProgressText = p.Total == 0 ? Loc.T("Duplicates.Comparing") : Loc.F("Duplicates.ComparingFilesOf", p.Done, p.Total));
            var groups = await _finder.FindAsync(CompareFiles, progress, _search.Token, CheckFilesExist);
            Groups.Clear();
            foreach (var group in groups)
                Groups.Add(new DuplicateGroupRow(group));
            RebuildDisplayItems();
            StatusText = groups.Count == 0
                ? Loc.T("Duplicates.NoDuplicatesFound")
                : Loc.F(groups.Count == 1 ? "Duplicates.Found1Group" : "Duplicates.FoundGroups", groups.Count,
                    groups.Sum(g => g.Videos.Count));
        }
        catch (OperationCanceledException)
        {
            StatusText = Loc.T("Duplicates.StoppedTheFilesComparedSo");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Finding duplicates failed");
            StatusText = Loc.F("Duplicates.CouldNotFinishLookingFor", ex.Message);
        }
        finally
        {
            IsBusy = false;
            ProgressText = null;
            _search.Dispose();
            _search = null;
        }
    }

    [RelayCommand]
    private void CancelFind()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "CancelFindDuplicates" });
        _search?.Cancel();
    }

    [RelayCommand]
    private void OpenFolder(DuplicateVideoRow? row)
    {
        var filePath = row?.Video.FilePath;
        var folder = row?.Video.Folder;
        var existing = folder == null ? null : SubscriptionsViewModel.ExistingFolder(folder);
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "OpenDuplicateFolder", FilePath = filePath, Folder = folder });
        if (existing == null && (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)))
        {
            StatusText = Loc.F("Duplicates.IsNotAvailable", folder ?? Loc.T("Duplicates.ItsFolder"));
            return;
        }

        try
        {
            SystemShell.RevealFile(filePath, existing);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not reveal {FilePath}", filePath ?? existing ?? string.Empty);
            StatusText = Loc.F("Library.CouldNotOpen", folder ?? filePath, ex.Message);
        }
    }

    [RelayCommand]
    private async Task RemoveAsync(DuplicateVideoRow? row)
    {
        if (row == null)
            return;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "RemoveDuplicate", row.Video.Id, AlsoDeleteFiles });
        if (AlsoDeleteFiles && row.Video.FilePath != null)
        {
            PendingDelete = row;
            return;
        }

        await RemoveNowAsync(row, deleteFiles: false);
    }

    [RelayCommand]
    private async Task ConfirmDeleteAsync()
    {
        if (PendingDelete is { } row)
        {
            PendingDelete = null;
            await RemoveNowAsync(row, deleteFiles: true);
        }
    }

    [RelayCommand]
    private void CancelDelete() => PendingDelete = null;

    private async Task RemoveNowAsync(DuplicateVideoRow row, bool deleteFiles)
    {
        try
        {
            var shared = deleteFiles ? (await _finder.PlanRemovalAsync(row.Video.Id)).SharedFiles : 0;
            var result = await Task.Run(() => _finder.RemoveAsync(row.Video.Id, deleteFiles));
            if (result.Problems.Count > 0)
            {
                StatusText = Loc.F("Duplicates.CouldNotRemove", row.Title, Loc.Join("; ", result.Problems));
                return;
            }

            var deleted = result.FilesTrashed + result.FilesDeleted;
            foreach (var group in Groups.ToList())
            {
                if (!group.Videos.Remove(row))
                    continue;

                if (group.Videos.Count < 2)
                    Groups.Remove(group);
            }
            RebuildDisplayItems();

            StatusText = deleteFiles
                ? Loc.Join(" ", new[]
                {
                    Loc.F(deleted == 1 ? "Duplicates.RemovedAndDeleted1File" : "Duplicates.RemovedAndDeletedFiles", row.Title, deleted),
                    shared == 0 ? null : shared == 1 ? Loc.T("Library.OneSharedFileKept") : Loc.F("Library.SharedFilesKept", shared)
                }.Where(part => part != null))
                : Loc.F("Duplicates.RemovedFromTheLibraryIts", row.Title);
            LibraryChanged?.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not remove duplicate {VideoId}", row.Video.Id);
            StatusText = Loc.F("Duplicates.CouldNotRemove", row.Title, ex.Message);
        }
    }

    [RelayCommand]
    private void Close()
    {
        _search?.Cancel();
        _diskCheckCts?.Cancel();
        CloseRequested?.Invoke();
    }
}
