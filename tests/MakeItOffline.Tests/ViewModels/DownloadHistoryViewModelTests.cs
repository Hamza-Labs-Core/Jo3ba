using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Xunit;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>The download history graph's choices: read when first shown, again for another period, not for the measure.</summary>
public sealed class DownloadHistoryViewModelTests
{
    private sealed class FakeHistory : IDownloadHistoryService
    {
        public List<(int? Channel, HistoryPeriod Period)> Reads { get; } = [];

        public Task<IReadOnlyList<HistoryBucket>> GetAsync(int? channelId, HistoryPeriod period, CancellationToken cancellationToken = default)
        {
            Reads.Add((channelId, period));
            IReadOnlyList<HistoryBucket> buckets = Enumerable.Range(0, DownloadHistoryBuckets.BarCount(period))
                .Select(i => new HistoryBucket(new DateTime(2026, 1, 1).AddDays(i), period, i == 0 ? 2 : 0, i == 0 ? 1024 : 0))
                .ToList();
            return Task.FromResult(buckets);
        }
    }

    [Fact]
    public async Task Graph_ShouldReadOnlyWhenFirstShown()
    {
        var history = new FakeHistory();
        var graph = new DownloadHistoryViewModel(history, channelId: 5);

        history.Reads.Should().BeEmpty("nothing is read before the graph is on screen");
        await graph.EnsureLoadedAsync();
        await graph.EnsureLoadedAsync();

        history.Reads.Should().Equal((5, HistoryPeriod.Day));
        graph.Buckets.Should().HaveCount(30);
        graph.IsEmpty.Should().BeFalse();
        graph.SummaryText.Should().Be($"2 videos, {DiskSpace.Format(1024)}, in the last 30 days");
    }

    [Fact]
    public async Task AnotherPeriod_ShouldReadAgain_AnotherMeasureShouldNot()
    {
        var history = new FakeHistory();
        var graph = new DownloadHistoryViewModel(history, channelId: null);
        await graph.EnsureLoadedAsync();

        graph.SelectedPeriod = graph.Periods.Single(p => p.Period == HistoryPeriod.Month);
        await AwaitReadsAsync(history, 2);
        graph.SelectedMeasure = graph.Measures.Single(m => m.ShowsSize);

        history.Reads.Should().Equal((null, HistoryPeriod.Day), (null, HistoryPeriod.Month));
        graph.ShowsSize.Should().BeTrue();
        graph.Buckets.Should().HaveCount(24);
        graph.SummaryText.Should().EndWith("in the last 24 months");
    }

    [Fact]
    public void PeriodChosenBeforeShown_ShouldNotRead()
    {
        var history = new FakeHistory();
        var graph = new DownloadHistoryViewModel(history, channelId: null);

        graph.SelectedPeriod = graph.Periods[1];

        history.Reads.Should().BeEmpty();
        graph.IsEmpty.Should().BeTrue();
    }

    private static async Task AwaitReadsAsync(FakeHistory history, int count)
    {
        for (var i = 0; i < 100 && history.Reads.Count < count; i++)
            await Task.Delay(10);
    }
}
