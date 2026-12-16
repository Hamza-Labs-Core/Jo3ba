using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>A Failed entry whose file is complete, as the preview shows it.</summary>
public sealed partial class FailedRepairRow(FailedRepairCandidate candidate) : ObservableObject
{
    public FailedRepairCandidate Candidate { get; } = candidate;

    public string Title => Candidate.Title;

    public string FilePath => Candidate.FilePath;

    public string Details => $"{BackupService.FormatSize(Candidate.SizeBytes)}  ·  {Candidate.Reason}";

    /// <summary>Only checked rows are repaired.</summary>
    [ObservableProperty]
    private bool _isSelected = true;
}

/// <summary>
/// Library → Tools → Repair failed: checks entries marked Failed, shows the ones whose file is complete, and marks
/// them downloaded only after the user confirms. The scan writes nothing.
/// </summary>
public partial class FailedDownloadRepairViewModel : ViewModelBase
{
    private readonly FailedDownloadRepairService _service;
    private readonly ILoggerService _logger;
    private CancellationTokenSource? _work;

    public FailedDownloadRepairViewModel(FailedDownloadRepairService service, ILoggerService? logger = null)
    {
        _service = service;
        _logger = logger ?? LoggerService.ForContext<FailedDownloadRepairViewModel>();
    }

    public ObservableCollection<FailedRepairRow> Rows { get; } = [];

    public event Action? CloseRequested;

    /// <summary>Raised after entries were marked downloaded, so the library list reads them again.</summary>
    public event Action? LibraryChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    [NotifyCanExecuteChangedFor(nameof(AskRepairCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string? _progressText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string? _statusText;

    [ObservableProperty]
    private string? _skippedText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConfirmText))]
    private bool _isConfirming;

    public bool IsNotBusy => !IsBusy;

    public bool HasStatus => !string.IsNullOrEmpty(StatusText);

    public bool HasRows => Rows.Count > 0;

    public string ConfirmText
    {
        get
        {
            var count = Rows.Count(r => r.IsSelected);
            return $"Mark {count} {(count == 1 ? "entry" : "entries")} as downloaded? Entries that changed since the check, " +
                   "or that are in the download queue, are left as they are. No file is deleted.";
        }
    }

    /// <summary>Checks every Failed entry. Nothing is written.</summary>
    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private async Task ScanAsync()
    {
        _work?.Dispose();
        _work = new CancellationTokenSource();
        IsBusy = true;
        IsConfirming = false;
        Rows.Clear();
        OnPropertyChanged(nameof(HasRows));
        SkippedText = null;
        StatusText = null;
        try
        {
            // Progress is created here, so its reports come back to the window; the scan itself (file checks,
            // database reads, ffprobe output) runs off the window's thread
            var progress = new Progress<string>(text => ProgressText = text);
            var token = _work.Token;
            var scan = await Task.Run(() => _service.ScanAsync(progress, token), CancellationToken.None);
            foreach (var candidate in scan.Ready)
            {
                var row = new FailedRepairRow(candidate);
                row.PropertyChanged += (_, _) => AskRepairCommand.NotifyCanExecuteChanged();
                Rows.Add(row);
            }
            OnPropertyChanged(nameof(HasRows));

            SkippedText = scan.Skipped.Count == 0
                ? null
                : string.Join("\n", scan.Skipped.Select(s => $"{s.Title}: {s.Reason}"));
            StatusText = (scan.Cancelled ? "Stopped. " : string.Empty) +
                         $"Checked {scan.Checked} failed {(scan.Checked == 1 ? "entry" : "entries")}. " +
                         $"{scan.Ready.Count} {(scan.Ready.Count == 1 ? "has" : "have")} a complete file; " +
                         $"{scan.Skipped.Count} stay failed.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed download scan failed");
            StatusText = $"The check failed: {ex.Message}";
        }
        finally
        {
            ProgressText = null;
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Stop() => _work?.Cancel();

    private bool CanAskRepair() => IsNotBusy && Rows.Any(r => r.IsSelected);

    /// <summary>Shows what will be written and asks to confirm.</summary>
    [RelayCommand(CanExecute = nameof(CanAskRepair))]
    private void AskRepair()
    {
        OnPropertyChanged(nameof(ConfirmText));
        IsConfirming = true;
    }

    [RelayCommand]
    private void CancelRepair() => IsConfirming = false;

    /// <summary>Marks the checked rows downloaded, each only if it is still as the check saw it.</summary>
    [RelayCommand]
    private async Task ConfirmRepairAsync()
    {
        IsConfirming = false;
        var chosen = Rows.Where(r => r.IsSelected).Select(r => r.Candidate).ToList();
        if (chosen.Count == 0)
            return;

        _work?.Dispose();
        _work = new CancellationTokenSource();
        IsBusy = true;
        try
        {
            var token = _work.Token;
            var result = await Task.Run(() => _service.RepairAsync(chosen, token), token);
            foreach (var row in Rows.Where(r => result.Repaired.Contains(r.Candidate)).ToList())
                Rows.Remove(row);
            OnPropertyChanged(nameof(HasRows));

            StatusText = $"Marked {result.Repaired.Count} as downloaded." +
                         (result.Skipped.Count == 0
                             ? string.Empty
                             : $" Left {result.Skipped.Count} as they were: " +
                               string.Join("; ", result.Skipped.Select(s => $"{s.Title} ({s.Reason})")));
            if (result.Repaired.Count > 0)
                LibraryChanged?.Invoke();
        }
        catch (OperationCanceledException)
        {
            StatusText = "Stopped.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed download repair failed");
            StatusText = $"The repair failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            AskRepairCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand]
    private void Close()
    {
        _work?.Cancel();
        CloseRequested?.Invoke();
    }
}
