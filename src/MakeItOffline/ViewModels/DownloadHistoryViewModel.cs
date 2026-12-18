using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>A length of bar as the download history's list shows it.</summary>
public sealed record HistoryPeriodOption(HistoryPeriod Period, string Label)
{
    public override string ToString() => Label;
}

/// <summary>What the bars of the download history count, as its list shows it.</summary>
public sealed record HistoryMeasureOption(bool ShowsSize, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// The download history graph of the whole library (Settings → Library &amp; storage) or of one channel
/// (its Details): videos downloaded, or their size, per day, week or month. Reads when first shown, never at start-up.
/// </summary>
public partial class DownloadHistoryViewModel : ViewModelBase
{
    private readonly IDownloadHistoryService _history;
    private readonly int? _channelId;
    private readonly VideoScope? _scope;
    private readonly ILoggerService _logger;
    private CancellationTokenSource? _loading;
    private bool _loaded;

    public DownloadHistoryViewModel(IDownloadHistoryService history, int? channelId)
    {
        _history = history;
        _channelId = channelId;
        _logger = LoggerService.ForContext<DownloadHistoryViewModel>();
        Periods =
        [
            new HistoryPeriodOption(HistoryPeriod.Day, Loc.T("DownloadHistory.PerDay")),
            new HistoryPeriodOption(HistoryPeriod.Week, Loc.T("DownloadHistory.PerWeek")),
            new HistoryPeriodOption(HistoryPeriod.Month, Loc.T("DownloadHistory.PerMonth"))
        ];
        Measures =
        [
            new HistoryMeasureOption(false, Loc.T("DownloadHistory.Videos")),
            new HistoryMeasureOption(true, Loc.T("DownloadHistory.Size"))
        ];
        SelectedPeriod = Periods[0];
        SelectedMeasure = Measures[0];
    }

    /// <summary>The download history of a playlist or a library folder (their Details).</summary>
    public DownloadHistoryViewModel(IDownloadHistoryService history, VideoScope scope)
        : this(history, channelId: null)
    {
        _scope = scope;
    }

    /// <summary>Which history this is, for the log.</summary>
    private string Scope => _scope?.Label ?? _channelId?.ToString(CultureInfo.InvariantCulture) ?? "all";

    public IReadOnlyList<HistoryPeriodOption> Periods { get; }

    public IReadOnlyList<HistoryMeasureOption> Measures { get; }

    [ObservableProperty]
    private HistoryPeriodOption _selectedPeriod = null!;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSize))]
    private HistoryMeasureOption _selectedMeasure = null!;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummaryText), nameof(IsEmpty))]
    private IReadOnlyList<HistoryBucket> _buckets = [];

    [ObservableProperty]
    private bool _isLoading;

    /// <summary>The bars show sizes instead of numbers of videos.</summary>
    public bool ShowsSize => SelectedMeasure.ShowsSize;

    /// <summary>Nothing was downloaded in the time shown.</summary>
    public bool IsEmpty => !IsLoading && Buckets.All(b => b.Videos == 0);

    /// <summary>The totals of the time shown, under the graph.</summary>
    public string SummaryText => Loc.F(SelectedPeriod.Period switch
    {
        HistoryPeriod.Week => "DownloadHistory.SummaryWeeks",
        HistoryPeriod.Month => "DownloadHistory.SummaryMonths",
        _ => "DownloadHistory.SummaryDays"
    },
        Buckets.Sum(b => b.Videos).ToString("N0", CultureInfo.CurrentCulture),
        DiskSpace.Format(Buckets.Sum(b => b.Bytes)),
        DownloadHistoryBuckets.BarCount(SelectedPeriod.Period));

    partial void OnSelectedPeriodChanged(HistoryPeriodOption value)
    {
        // Chosen before the graph was shown: the first read uses it
        if (!_loaded)
            return;
        _logger.LogInformation("Download history period chosen: {Period}, Channel={ChannelId}", value.Period, Scope);
        _ = LoadAsync();
    }

    partial void OnSelectedMeasureChanged(HistoryMeasureOption value)
    {
        if (_loaded)
            _logger.LogInformation("Download history shows {Measure}", value.ShowsSize ? "sizes" : "videos");
    }

    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(IsEmpty));

    /// <summary>Reads the history the first time the graph is shown.</summary>
    public Task EnsureLoadedAsync() => _loaded ? Task.CompletedTask : LoadAsync();

    /// <summary>Reads the history again, for the period chosen.</summary>
    [RelayCommand]
    public async Task LoadAsync()
    {
        _loaded = true;
        _loading?.Cancel();
        var loading = _loading = new CancellationTokenSource();
        IsLoading = true;
        try
        {
            var buckets = _scope != null
                ? await _history.GetForScopeAsync(_scope, SelectedPeriod.Period, loading.Token)
                : await _history.GetAsync(_channelId, SelectedPeriod.Period, loading.Token);
            if (!loading.IsCancellationRequested)
                Buckets = buckets;
        }
        catch (OperationCanceledException)
        {
            // A newer read replaced this one
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not read the download history: Channel={ChannelId}, Period={Period}", Scope, SelectedPeriod.Period);
            Buckets = [];
        }
        finally
        {
            if (ReferenceEquals(_loading, loading))
                IsLoading = false;
        }
    }
}
