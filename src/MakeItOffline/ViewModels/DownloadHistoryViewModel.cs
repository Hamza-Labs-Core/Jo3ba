using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>A length of bar as the download history's list shows it.</summary>
public sealed record HistoryPeriodOption(HistoryPeriod Period, string Label) : ShownRecord
{
    public override string ToString() => Label;
}

/// <summary>What the bars of the download history count, as its list shows it.</summary>
public sealed record HistoryMeasureOption(bool ShowsSize, string Label) : ShownRecord
{
    public override string ToString() => Label;
}

/// <summary>What a history graph shows, as its list shows it.</summary>
public sealed record HistoryGraphOption(HistoryGraph Graph, string Label) : ShownRecord
{
    public override string ToString() => Label;
}

/// <summary>How a history graph is drawn, as its list shows it.</summary>
public sealed record HistoryPlotOption(bool IsLine, string Label) : ShownRecord
{
    public override string ToString() => Label;
}

/// <summary>
/// The history graph of the whole library (Settings → Library &amp; storage), of one channel (its Details) or of a
/// playlist or library folder (Download history… in its menu): videos downloaded or uploaded per hour, day, week, month or quarter, or
/// how many videos have each range of file sizes or lengths; as bars or a line. Reads when first shown, never at start-up.
/// </summary>
public partial class DownloadHistoryViewModel : ViewModelBase
{
    private readonly IDownloadHistoryService _history;
    private readonly HistoryScope _scope;
    private readonly ILoggerService _logger;
    private CancellationTokenSource? _loading;
    private bool _loaded;

    public DownloadHistoryViewModel(IDownloadHistoryService history, int? channelId)
        : this(history, channelId is { } id ? HistoryScope.Channel(id) : HistoryScope.Library)
    {
    }

    public DownloadHistoryViewModel(IDownloadHistoryService history, HistoryScope scope)
    {
        _history = history;
        _scope = scope;
        _logger = LoggerService.ForContext<DownloadHistoryViewModel>();
        Graphs =
        [
            new HistoryGraphOption(HistoryGraph.Downloads, Loc.T("DownloadHistory.GraphDownloads")),
            new HistoryGraphOption(HistoryGraph.Uploads, Loc.T("DownloadHistory.GraphUploads")),
            new HistoryGraphOption(HistoryGraph.FileSize, Loc.T("DownloadHistory.GraphFileSize")),
            new HistoryGraphOption(HistoryGraph.Duration, Loc.T("DownloadHistory.GraphDuration"))
        ];
        Plots =
        [
            new HistoryPlotOption(false, Loc.T("DownloadHistory.PlotBars")),
            new HistoryPlotOption(true, Loc.T("DownloadHistory.PlotLine"))
        ];
        SelectedGraph = Graphs[0];
        SelectedPlot = Plots[0];
        Periods =
        [
            new HistoryPeriodOption(HistoryPeriod.Day, Loc.T("DownloadHistory.PerDay")),
            new HistoryPeriodOption(HistoryPeriod.Week, Loc.T("DownloadHistory.PerWeek")),
            new HistoryPeriodOption(HistoryPeriod.Month, Loc.T("DownloadHistory.PerMonth")),
            new HistoryPeriodOption(HistoryPeriod.Quarter, Loc.T("DownloadHistory.PerQuarter")),
            new HistoryPeriodOption(HistoryPeriod.Hour, Loc.T("DownloadHistory.PerHour"))
        ];
        Measures =
        [
            new HistoryMeasureOption(false, Loc.T("DownloadHistory.Videos")),
            new HistoryMeasureOption(true, Loc.T("DownloadHistory.Size"))
        ];
        SelectedPeriod = Periods[0];
        SelectedMeasure = Measures[0];
    }

    /// <summary>Whose videos this history counts.</summary>
    public HistoryScope Scope => _scope;

    public IReadOnlyList<HistoryGraphOption> Graphs { get; }

    public IReadOnlyList<HistoryPlotOption> Plots { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPeriod), nameof(SummaryText))]
    private HistoryGraphOption _selectedGraph = null!;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLine))]
    private HistoryPlotOption _selectedPlot = null!;

    /// <summary>The graph is drawn as a line.</summary>
    public bool IsLine => SelectedPlot.IsLine;

    /// <summary>Downloads and uploads are per stretch of time; sizes and lengths are per range.</summary>
    public bool HasPeriod => SelectedGraph.Graph is HistoryGraph.Downloads or HistoryGraph.Uploads;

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
    public string SummaryText => !HasPeriod
        ? Loc.F("DownloadHistory.SummaryAll", Loc.Text($"{Buckets.Sum(b => b.Videos):N0}"),
            DiskSpace.Format(Buckets.Sum(b => b.Bytes)))
        : Loc.F(SelectedPeriod.Period switch
        {
            HistoryPeriod.Week => "DownloadHistory.SummaryWeeks",
            HistoryPeriod.Month => "DownloadHistory.SummaryMonths",
            HistoryPeriod.Quarter => "DownloadHistory.SummaryQuarters",
            HistoryPeriod.Hour => "DownloadHistory.SummaryHours",
            _ => "DownloadHistory.SummaryDays"
        },
        Loc.Text($"{Buckets.Sum(b => b.Videos):N0}"),
        DiskSpace.Format(Buckets.Sum(b => b.Bytes)),
        DownloadHistoryBuckets.BarCount(SelectedPeriod.Period));

    partial void OnSelectedPeriodChanged(HistoryPeriodOption value)
    {
        // Chosen before the graph was shown: the first read uses it
        if (!_loaded)
            return;
        _logger.LogInformation("Download history period chosen: {Period}, Scope={Scope}", value.Period, Scope);
        _ = LoadAsync();
    }

    partial void OnSelectedGraphChanged(HistoryGraphOption value)
    {
        if (!_loaded)
            return;
        _logger.LogInformation("History graph chosen: {Graph}, Scope={Scope}", value.Graph, Scope);
        _ = LoadAsync();
    }

    partial void OnSelectedPlotChanged(HistoryPlotOption value)
    {
        if (_loaded)
            _logger.LogInformation("History drawn as {Plot}", value.IsLine ? "a line" : "bars");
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
            var buckets = await _history.GetAsync(_scope, SelectedGraph.Graph, SelectedPeriod.Period, loading.Token);
            if (!loading.IsCancellationRequested)
                Buckets = buckets;
        }
        catch (OperationCanceledException)
        {
            // A newer read replaced this one
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not read the history: Scope={Scope}, Graph={Graph}, Period={Period}", Scope, SelectedGraph.Graph, SelectedPeriod.Period);
            Buckets = [];
        }
        finally
        {
            if (ReferenceEquals(_loading, loading))
                IsLoading = false;
        }
    }
}
