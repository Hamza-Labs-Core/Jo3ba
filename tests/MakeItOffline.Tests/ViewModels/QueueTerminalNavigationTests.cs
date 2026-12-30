using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>
/// "Show terminal" on a download or an operation: the Terminal tab opens on its terminal, or on the output it kept
/// once the terminal was reused, and the terminal leads back to it.
/// </summary>
[Collection(TerminalServiceCollection.Name)]
public sealed class QueueTerminalNavigationTests : IDisposable
{
    private readonly Mock<IDownloadQueueManager> _queueManager = new();
    private readonly ObservableCollection<DownloadItem> _items = new();
    private readonly QueueViewModel _viewModel;
    private readonly TerminalService _terminals = TerminalService.Instance;
    private readonly int _terminalCount;

    public QueueTerminalNavigationTests()
    {
        _queueManager.SetupGet(q => q.QueueItems).Returns(_items);
        _queueManager.SetupProperty(q => q.MaxConcurrentDownloads, 3);
        _queueManager.Setup(q => q.GetStatisticsAsync()).ReturnsAsync(new DownloadQueueStatistics());
        _viewModel = new QueueViewModel(_queueManager.Object, new Mock<ILoggerService>().Object, new Mock<IBatchImportService>().Object);
        _terminalCount = _terminals.Terminals.Count;
    }

    public void Dispose()
    {
        _viewModel.StopTimers();
        foreach (var added in _terminals.Terminals.Skip(_terminalCount).ToList())
        {
            _terminals.Terminals.Remove(added);
            _terminals.Sessions.Remove(added);
        }
        _terminals.SelectedTerminal = null;
    }

    /// <summary>A terminal shown in the Terminal tab, as one taken by a running download.</summary>
    private TerminalInstance LiveTerminal(string title) =>
        _terminals.ShowRun(Guid.NewGuid().ToString("N"), new TerminalOwner(TerminalOwnerKind.Operation, "none", title), title, "", false);

    private DownloadItem Download(string id)
    {
        var item = new DownloadItem { Url = $"https://www.youtube.com/watch?v={id}", Title = $"Video {id}", Status = DownloadStatus.Downloading };
        _items.Add(item);
        return item;
    }

    [Fact]
    public void LibraryChanges_ShouldHaveATerminalThatTakesNobodysPlace_AndOpensAgainAfterItIsCleared()
    {
        var download = LiveTerminal("Download");
        var active = _terminals.GetActiveCount();

        _terminals.WriteLibraryChange("first");
        var changes = _terminals.ShowLibraryChanges()!;
        _terminals.WriteLibraryChange("second");
        _terminals.ShowLibraryChanges().Should().BeSameAs(changes);

        changes.Output.Should().Be($"first{Environment.NewLine}second{Environment.NewLine}");
        changes.CanClose.Should().BeTrue();
        _terminals.GetActiveCount().Should().Be(active, "it is no operation that keeps the terminals from being fewer");
        _terminals.Sessions.Should().ContainSingle(t => t == changes);
        _terminals.SelectedTerminal.Should().BeSameAs(download);

        _terminals.RemoveFinished();
        _terminals.Sessions.Should().NotContain(changes);
        _terminals.Terminals.Should().NotContain(changes);
        _terminals.ShowLibraryChanges().Should().BeNull("nothing changed since it was closed");
        _terminals.WriteLibraryChange("third");
        var next = _terminals.ShowLibraryChanges()!;
        next.Should().NotBeSameAs(changes);
        next.Output.Should().Be($"third{Environment.NewLine}");
        _terminals.RemoveFinished();
    }

    [Fact]
    public void ShowDownloadTerminal_WhileItsTerminalShowsIt_ShouldSelectThatTerminalAndTheTerminalTab()
    {
        var item = Download("live0000001");
        var terminal = LiveTerminal("Downloading live0000001");
        var attempt = item.BeginAttempt(terminal);
        _terminals.SelectedTerminal = null;

        _viewModel.ShowDownloadTerminalCommand.Execute(item);

        _viewModel.SelectedTabIndex.Should().Be(QueueViewModel.TerminalTabIndex);
        _viewModel.TerminalState.SelectedTerminal.Should().BeSameAs(terminal);
        attempt.RunId.Should().Be(terminal.RunId);
        terminal.Owner.Should().Be(new TerminalOwner(TerminalOwnerKind.Download, item.QueueId.ToString(), item.Title));
    }

    [Fact]
    public void ShowDownloadTerminal_AfterItsTerminalWasReused_ShouldShowTheOutputTheDownloadKept()
    {
        var item = Download("reuse000001");
        var reused = new TerminalInstance(); // not shown any more: another download took it
        reused.Mirror = item.BeginAttempt(reused).Append;
        reused.AppendLine("[download] 42.0% of 10.00MiB");
        item.Status = DownloadStatus.Failed;

        _viewModel.ShowDownloadTerminalCommand.Execute(item);
        var shown = _viewModel.TerminalState.SelectedTerminal;
        _viewModel.ShowDownloadTerminalCommand.Execute(item);

        _viewModel.SelectedTabIndex.Should().Be(QueueViewModel.TerminalTabIndex);
        shown.Should().NotBeNull().And.NotBeSameAs(reused);
        shown!.Output.Should().Contain("42.0% of 10.00MiB");
        shown.Status.Should().Be(TerminalStatus.Failed);
        shown.Owner!.Id.Should().Be(item.QueueId.ToString());
        _viewModel.TerminalState.SelectedTerminal.Should().BeSameAs(shown, "a second click shows the same copy");
        _terminals.Sessions.Count(t => t.SnapshotOf == item.LatestAttempt!.RunId).Should().Be(1);
    }

    [Fact]
    public async Task ShowDownloadTerminal_AfterRetries_ShouldShowTheLatestAttemptAndKeepTheEarlierOnes()
    {
        var item = Download("retry000001");
        // The queue keeps one terminal for all automatic retries of a download
        var terminal = new TerminalInstance();
        var first = item.BeginAttempt(terminal);
        first.Append("ERROR: first try");
        item.EndAttempt(first, DownloadStatus.Failed);
        await terminal.StartNewRunAsync();
        var second = item.BeginAttempt(terminal);
        second.Append("[download] second try");

        second.RunId.Should().NotBeNullOrEmpty().And.NotBe(first.RunId, "each attempt is a run of its own");
        terminal.AppendRunLine("late line of the first try", first.RunId!);
        terminal.Output.Should().NotContain("late line", "a line of the earlier attempt is not shown in the next one");

        _viewModel.ShowDownloadTerminalCommand.Execute(item);
        _viewModel.TerminalState.SelectedTerminal!.Output.Should().Contain("second try").And.NotContain("first try");
        _viewModel.TerminalState.SelectedTerminal.Title.Should().Contain("attempt 2");

        item.HasEarlierAttempts.Should().BeTrue();
        item.EarlierAttempts.Should().ContainSingle().Which.Should().BeSameAs(first);
        first.Label.Should().Contain("Attempt 1").And.Contain("Failed");

        _viewModel.ShowDetailsCommand.Execute(item);
        _viewModel.ShowAttemptTerminalCommand.Execute(first);

        _viewModel.IsDetailsOpen.Should().BeFalse("the dialog closes on the way to the terminal");
        _viewModel.SelectedTabIndex.Should().Be(QueueViewModel.TerminalTabIndex);
        _viewModel.TerminalState.SelectedTerminal!.Output.Should().Contain("first try");
    }

    [Fact]
    public void ShowDownloadTerminal_FromTheDetailsDialog_ShouldCloseItAndShowTheTerminal()
    {
        var item = Download("details0001");
        item.AppendOutput("[download] Destination: video.mp4");
        _viewModel.ShowDetailsCommand.Execute(item);
        _viewModel.SelectedTabIndex = QueueViewModel.DownloadsTabIndex;

        _viewModel.ShowDownloadTerminalCommand.Execute(_viewModel.DetailsItem);

        _viewModel.IsDetailsOpen.Should().BeFalse();
        _viewModel.SelectedTabIndex.Should().Be(QueueViewModel.TerminalTabIndex);
        _viewModel.TerminalState.SelectedTerminal!.Output.Should().Contain("Destination: video.mp4");
    }

    [Fact]
    public void ShowDownloadTerminal_BeforeTheDownloadStarted_ShouldBeUnavailableAndSayWhy()
    {
        var queued = Download("queued00001");
        queued.Status = DownloadStatus.Queued;
        var restored = Download("restored001");
        restored.Status = DownloadStatus.Complete;
        _viewModel.SelectedTabIndex = QueueViewModel.DownloadsTabIndex;

        _viewModel.ShowDownloadTerminalCommand.Execute(queued);

        _viewModel.SelectedTabIndex.Should().Be(QueueViewModel.DownloadsTabIndex);
        queued.CanShowTerminal.Should().BeFalse();
        queued.ShowTerminalTip.Should().Contain("has not started");
        restored.CanShowTerminal.Should().BeFalse();
        restored.ShowTerminalTip.Should().Contain("not kept after the app restarts");
    }

    [Fact]
    public void Attempts_ShouldKeepOnlyTheLatestFiveWithBoundedOutput()
    {
        var item = new DownloadItem();
        for (var i = 0; i < 7; i++)
            item.BeginAttempt(null);
        foreach (var number in Enumerable.Range(1, DownloadItem.MaxOutputLines + 50))
            item.AppendOutput($"line {number}");

        item.Attempts.Select(a => a.Number).Should().Equal(3, 4, 5, 6, 7);
        item.GetOutput().Split(Environment.NewLine).Should().HaveCount(DownloadItem.MaxOutputLines);
    }

    [Fact]
    public async Task OpenOperationTerminal_WhileItsTerminalShowsIt_ShouldSelectThatTerminal()
    {
        var operation = new OperationHistoryEntry { OperationType = OperationType.Check, Title = "Check: Tour channel" };
        var terminal = LiveTerminal("Check: Tour channel");
        operation.TerminalRunId = terminal.Attach(TerminalOwner.For(operation));
        _terminals.SelectedTerminal = null;

        await _viewModel.OpenOperationTerminalCommand.ExecuteAsync(operation);

        _viewModel.SelectedTabIndex.Should().Be(QueueViewModel.TerminalTabIndex);
        _viewModel.TerminalState.SelectedTerminal.Should().BeSameAs(terminal);
    }

    [Fact]
    public async Task OpenOperationTerminal_AfterItsTerminalWasReused_ShouldShowTheOutputTheOperationKept()
    {
        var operation = new OperationHistoryEntry
        {
            OperationType = OperationType.Import,
            Title = "Import subscriptions",
            Status = OperationStatus.Failed,
            TerminalRunId = Guid.NewGuid().ToString("N")
        };
        operation.AppendOutput("Imported 3 of 4 channels");

        await _viewModel.OpenOperationTerminalCommand.ExecuteAsync(operation);

        var shown = _viewModel.TerminalState.SelectedTerminal!;
        shown.Output.Should().Contain("Imported 3 of 4 channels");
        shown.Status.Should().Be(TerminalStatus.Failed);
        shown.Owner.Should().Be(TerminalOwner.For(operation));
    }

    [Fact]
    public void GoToTerminalOwner_ShouldShowTheDownloadAndAskToRevealIt()
    {
        var item = Download("back0000001");
        var terminal = LiveTerminal("Downloading back0000001");
        item.BeginAttempt(terminal);
        _viewModel.ShowDownloadTerminalCommand.Execute(item);
        object? revealed = null;
        _viewModel.RevealRequested += target => revealed = target;

        terminal.HasOwner.Should().BeTrue();
        terminal.GoToOwnerLabel.Should().Be("Go to download");
        _viewModel.GoToTerminalOwnerCommand.Execute(null);

        _viewModel.SelectedTabIndex.Should().Be(QueueViewModel.DownloadsTabIndex);
        _viewModel.SelectedItem.Should().BeSameAs(item);
        revealed.Should().BeSameAs(item);
    }

    [Fact]
    public async Task GoToTerminalOwner_ShouldShowTheOperationAndAskToRevealIt()
    {
        var operation = new OperationHistoryEntry { OperationType = OperationType.Check, Title = "Check: Way back" };
        OperationsHistoryService.Instance.Operations.Add(operation);
        try
        {
            operation.AppendOutput("checked");
            await _viewModel.OpenOperationTerminalCommand.ExecuteAsync(operation);
            object? revealed = null;
            _viewModel.RevealRequested += target => revealed = target;

            _viewModel.TerminalState.SelectedTerminal!.GoToOwnerLabel.Should().Be("Go to operation");
            _viewModel.GoToTerminalOwnerCommand.Execute(null);

            _viewModel.SelectedTabIndex.Should().Be(QueueViewModel.OperationsTabIndex);
            _viewModel.SelectedOperation.Should().BeSameAs(operation);
            revealed.Should().BeSameAs(operation);
        }
        finally
        {
            OperationsHistoryService.Instance.Operations.Remove(operation);
        }
    }

    [Fact]
    public void GoToTerminalOwner_WhenTheDownloadWasRemoved_ShouldOnlyShowItsList()
    {
        var item = new DownloadItem { Title = "Removed" };
        item.AppendOutput("gone");
        _viewModel.ShowDownloadTerminalCommand.Execute(item);
        object? revealed = null;
        _viewModel.RevealRequested += target => revealed = target;

        _viewModel.GoToTerminalOwnerCommand.Execute(null);

        _viewModel.SelectedTabIndex.Should().Be(QueueViewModel.DownloadsTabIndex);
        revealed.Should().BeNull();
    }

    [Fact]
    public void ShowRun_ShouldKeepAtMostEightCopiesOfKeptOutput()
    {
        var owner = new TerminalOwner(TerminalOwnerKind.Download, "many", "Many");
        for (var i = 0; i < TerminalService.MaxSnapshots + 3; i++)
            _terminals.ShowRun(Guid.NewGuid().ToString("N"), owner, $"Run {i}", $"output {i}", false);

        _terminals.Sessions.Count(t => t.SnapshotOf != null).Should().BeLessThanOrEqualTo(TerminalService.MaxSnapshots);
        _terminals.SelectedTerminal!.Output.Should().Be($"output {TerminalService.MaxSnapshots + 2}");
    }

    [Fact]
    public async Task OpenOperationTerminal_ForTwoOperationsWithTheSameTitle_ShouldShowEachItsOwnOutput()
    {
        // Two conversions of the same video, neither with a terminal of its own
        var first = new OperationHistoryEntry { OperationType = OperationType.Conversion, Title = "Convert: Same video", Status = OperationStatus.Completed };
        first.AppendOutput("output of the first conversion");
        var second = new OperationHistoryEntry { OperationType = OperationType.Conversion, Title = "Convert: Same video", Status = OperationStatus.Failed };
        second.AppendOutput("output of the second conversion");

        await _viewModel.OpenOperationTerminalCommand.ExecuteAsync(first);
        var shownFirst = _viewModel.TerminalState.SelectedTerminal!;
        await _viewModel.OpenOperationTerminalCommand.ExecuteAsync(second);
        var shownSecond = _viewModel.TerminalState.SelectedTerminal!;
        await _viewModel.OpenOperationTerminalCommand.ExecuteAsync(first);

        shownSecond.Should().NotBeSameAs(shownFirst);
        shownFirst.Output.Should().Contain("first conversion").And.NotContain("second conversion");
        shownSecond.Output.Should().Contain("second conversion").And.NotContain("first conversion");
        shownFirst.Owner.Should().Be(TerminalOwner.For(first));
        shownSecond.Owner.Should().Be(TerminalOwner.For(second));
        _viewModel.TerminalState.SelectedTerminal.Should().BeSameAs(shownFirst, "showing it again selects the same copy");
        _terminals.Sessions.Where(t => t.Title == "Convert: Same video").Should().OnlyContain(t => t.SnapshotOf != null,
            "copies without a run are kept within the limit of copies too");
    }

    [Fact]
    public void SelectedOperation_ShouldBeClearedWhenTheOperationIsRemoved()
    {
        var kept = new OperationHistoryEntry { OperationType = OperationType.Check, Title = "Check: Kept" };
        var removed = new OperationHistoryEntry { OperationType = OperationType.Check, Title = "Check: Removed" };
        OperationsHistoryService.Instance.Operations.Add(kept);
        OperationsHistoryService.Instance.Operations.Add(removed);
        try
        {
            _viewModel.SelectedOperation = removed;
            OperationsHistoryService.Instance.Operations.Remove(removed);
            _viewModel.SelectedOperation.Should().BeNull();

            _viewModel.SelectedOperation = kept;
            OperationsHistoryService.Instance.Operations.Add(removed);
            OperationsHistoryService.Instance.Operations.Remove(removed);
            _viewModel.SelectedOperation.Should().BeSameAs(kept, "removing another operation keeps it");
        }
        finally
        {
            OperationsHistoryService.Instance.Operations.Remove(kept);
        }

        _viewModel.SelectedOperation.Should().BeNull();
    }

    [Fact]
    public void TerminalOutput_ShouldKeepOnlyTheLatestLines()
    {
        var terminal = new TerminalInstance();
        foreach (var number in Enumerable.Range(1, TerminalInstance.MaxLines + 10))
            terminal.AppendLine($"line {number}");
        terminal.Flush();

        var lines = terminal.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        lines.Should().HaveCount(TerminalInstance.MaxLines);
        lines[0].Should().Be("line 11");
    }

    [Fact]
    public void OperationOutput_ShouldKeepOnlyTheLatestLines()
    {
        var operation = new OperationHistoryEntry();
        foreach (var number in Enumerable.Range(1, OperationHistoryEntry.MaxOutputLines + 10))
            operation.AppendOutput($"line {number}");

        operation.OutputLines.Should().HaveCount(OperationHistoryEntry.MaxOutputLines);
        operation.OutputLines[0].Should().Be("line 11");
    }
}

/// <summary>
/// Tests that use the shared lists of terminals and operations: alone, since any test that runs an operation changes
/// them, and without an interface nothing puts those changes in order.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TerminalServiceCollection
{
    public const string Name = "Terminal service";
}
