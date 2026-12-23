using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using FluentAssertions;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using NSubstitute;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.UI.Tests.Integration;

/// <summary>
/// A download's terminal and its kept output show its own yt-dlp run alone. Regression: with many downloads at once,
/// lines of one video appeared in another's output, because a line still arriving after its run ended (a stopped
/// process emptying its pipe, or a line not yet shown when the terminal was reused) went to whichever download held
/// the terminal by then.
/// </summary>
public sealed class DownloadOutputIsolationTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"mio-output-isolation-{Guid.NewGuid():N}");
    private readonly FakeRunner _runner = new();
    private readonly List<TerminalInstance> _terminals = [];

    public DownloadOutputIsolationTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        foreach (var terminal in _terminals)
        {
            TerminalService.Instance.Sessions.Remove(terminal);
            TerminalService.Instance.Terminals.Remove(terminal);
        }
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // A file still open is left for the system to clean
        }
    }

    private DownloadService Service() => new(
        new AppSettings { DownloadFolder = _folder, MaxConcurrentDownloads = 8, AutoResumeEnabled = false },
        Substitute.For<IVideoRepository>(),
        Substitute.For<ILoggerService>(),
        credentialService: null,
        ytDlpRunner: _runner);

    private static DownloadItem Item(string id) => new()
    {
        Url = $"https://www.youtube.com/watch?v={id}",
        Title = $"Video {id}",
        SkipLibrary = true
    };

    private TerminalInstance Terminal(string title)
    {
        var terminal = TerminalService.Instance.CreateStandaloneTerminal(title);
        _terminals.Add(terminal);
        return terminal;
    }

    /// <summary>Runs what was posted to the UI thread and shows the lines the terminals gathered.</summary>
    private static void Show(params TerminalInstance[] terminals)
    {
        Dispatcher.UIThread.RunJobs();
        foreach (var terminal in terminals)
            terminal.Flush();
    }

    private static string Id(string url) => url[(url.IndexOf("v=", StringComparison.Ordinal) + 2)..];

    [AvaloniaFact]
    public async Task ConcurrentDownloads_ShouldEachShowOnlyTheirOwnOutputAndError()
    {
        string[] ids = ["alpha000001", "bravo000002", "charlie0003", "delta000004", "echo0000005", "foxtrot0006"];
        _runner.Download = async (url, output, _) =>
        {
            var id = Id(url);
            for (var line = 1; line <= 25; line++)
            {
                output?.Report($"[{id}] line {line}");
                await Task.Delay(1);
            }
            return new RunResult<string>(false, [$"ERROR: [youtube] {id}: Private video of {id}"], null!);
        };
        var service = Service();
        var items = ids.Select(Item).ToList();
        var terminals = ids.Select(Terminal).ToList();

        await Task.WhenAll(items.Select((item, index) =>
            Task.Run(() => service.DownloadVideoAsync(item, null, terminals[index], CancellationToken.None))));
        Show([.. terminals]);

        for (var index = 0; index < ids.Length; index++)
        {
            var id = ids[index];
            var others = ids.Where(other => other != id).ToList();
            var item = items[index];

            terminals[index].Output.Should().Contain($"[{id}] line 25").And.Contain($"[{id}]").And.Contain("attempt 1");
            item.GetOutput().Should().Contain($"[{id}] line 1").And.Contain($"[{id}] line 25");
            item.ErrorMessage.Should().Contain(id);
            foreach (var other in others)
            {
                terminals[index].Output.Should().NotContain(other, $"the terminal of {id} shows {id} alone");
                item.GetOutput().Should().NotContain(other, $"the kept output of {id} is {id}'s alone");
                item.ErrorMessage.Should().NotContain(other, $"the error of {id} comes from its own run");
            }
        }
    }

    [AvaloniaFact]
    public async Task LinesOfAnEndedRun_ShouldNotReachTheNextDownloadOfTheSameTerminal()
    {
        IProgress<string>? stoppedProcess = null;
        _runner.Download = (url, output, _) =>
        {
            if (Id(url) == "first000001")
            {
                stoppedProcess = output;
                output?.Report("[first000001] downloading");
            }
            else
            {
                // The first run's process is still emptying its pipe while the second download runs
                stoppedProcess?.Report("[first000001] late line");
                output?.Report("[second00002] downloading");
            }
            return Task.FromResult(new RunResult<string>(false, [$"ERROR: [youtube] {Id(url)}: unavailable"], null!));
        };
        var service = Service();
        var terminal = Terminal("Shared terminal");
        var first = Item("first000001");
        var second = Item("second00002");

        await Task.Run(() => service.DownloadVideoAsync(first, null, terminal, CancellationToken.None));
        Show(terminal);
        terminal.Clear(); // the pool gives the terminal to the next download
        await Task.Run(() => service.DownloadVideoAsync(second, null, terminal, CancellationToken.None));
        Show(terminal);

        terminal.Output.Should().Contain("[second00002] downloading").And.Contain("second00002").And.NotContain("first000001");
        second.GetOutput().Should().Contain("[second00002] downloading").And.NotContain("first000001");
        second.ErrorMessage.Should().Contain("second00002").And.NotContain("first000001");
        first.GetOutput().Should().Contain("[first000001] downloading").And.NotContain("late line");
    }

    [AvaloniaFact]
    public void ALineNotYetShown_ShouldBeDroppedWhenTheTerminalIsReused()
    {
        var terminal = Terminal("Reused terminal");
        terminal.AppendLine("line of the previous download");

        terminal.Clear();
        terminal.AppendLine("line of the next download");
        Show(terminal);

        terminal.Output.Should().Contain("line of the next download").And.NotContain("previous download");
    }

    [AvaloniaFact]
    public void ACopyOfKeptOutput_ShouldNotBecomeAnotherOperationsTerminal()
    {
        var service = TerminalService.Instance;
        var poolSize = service.MaxTerminals;
        var before = service.Sessions.ToHashSet();
        var taken = new List<TerminalInstance>();
        try
        {
            // Every pool slot busy
            service.InitializePool(2);
            Dispatcher.UIThread.RunJobs();
            for (var slot = 0; slot < 2; slot++)
                taken.Add(service.AcquireTerminalAsync($"Busy {slot}").GetAwaiter().GetResult()!);
            taken.Should().OnlyContain(t => t != null);

            // As many copies of kept output as pool slots: finished terminals outside the pool
            var owners = Enumerable.Range(0, 3)
                .Select(i => new TerminalOwner(TerminalOwnerKind.Operation, $"snapshot-owner-{Guid.NewGuid():N}", $"Kept {i}"))
                .ToList();
            var copies = owners.Select((owner, i) => service.ShowRun(null, owner, owner.Title, $"kept output {i}", false)).ToList();

#pragma warning disable CS0618 // as a channel check or a job opens its terminal
            var other = service.CreateTerminal("Check: Another operation");
#pragma warning restore CS0618
            Dispatcher.UIThread.RunJobs();
            other.AppendLine("line of another operation");
            Show(other);

            copies.Should().NotContain(other, "a copy of kept output is never given to another operation");
            var reopened = service.ShowRun(null, owners[0], owners[0].Title, "kept output 0", false);
            reopened.Should().BeSameAs(copies[0]);
            reopened.Output.Should().Be("kept output 0");
            reopened.Owner.Should().Be(owners[0]);
            reopened.SnapshotOf.Should().NotBeNull();
            service.Sessions.Should().Contain(other, "closing old copies never closes a running terminal");
        }
        finally
        {
            foreach (var terminal in taken)
                service.ReleaseTerminal(terminal, true);
            Dispatcher.UIThread.RunJobs();
            foreach (var added in service.Sessions.Where(t => !before.Contains(t)).ToList())
            {
                service.Sessions.Remove(added);
                service.Terminals.Remove(added);
            }
            service.InitializePool(poolSize);
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void TerminalSlots_ShouldBeAsManyAsTheMostDownloadsAtOnce()
    {
        var service = TerminalService.Instance;
        var poolSize = service.MaxTerminals;
        try
        {
            service.InitializePool(3);
            Dispatcher.UIThread.RunJobs();
            service.EnsureSlots(BandwidthSettings.MaxDownloadsAtOnce);
            Dispatcher.UIThread.RunJobs();
            service.Terminals.Count(t => t.SlotIndex >= 0).Should().Be(32, "a download without a slot waits");

            service.InitializePool(BandwidthSettings.MaxDownloadsAtOnce);
            Dispatcher.UIThread.RunJobs();
            service.Terminals.Count(t => t.SlotIndex >= 0).Should().Be(32);
        }
        finally
        {
            service.InitializePool(poolSize);
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void AttemptHeader_ShouldNameTheVideoItsIdTheAttemptAndTheRoute()
    {
        var item = Item("header00001");
        var attempt = item.BeginAttempt(null);
        item.BeginAttempt(null);

        DownloadService.AttemptHeader(item, attempt, "proton-1").Should()
            .Be("=== Video header00001 [header00001] · attempt 1 · route proton-1 ===");
        DownloadService.AttemptHeader(item, item.LatestAttempt, null).Should().Contain("attempt 2").And.Contain("route Direct");
    }

    private sealed class FakeRunner : IYtDlpRunner
    {
        public string YoutubeDLPath { get; set; } = string.Empty;
        public string FFmpegPath { get; set; } = string.Empty;
        public string OutputFolder { get; set; } = string.Empty;
        public string OutputFileTemplate { get; set; } = string.Empty;

        public Func<string, IProgress<string>?, CancellationToken, Task<RunResult<string>>> Download { get; set; } =
            (_, _, _) => Task.FromResult(new RunResult<string>(false, ["ERROR: not set"], null!));

        public Task<RunResult<VideoData>> RunVideoDataFetchAsync(string url, OptionSet? overrideOptions = null, CancellationToken ct = default) =>
            Task.FromResult(new RunResult<VideoData>(true, [], new VideoData { Title = $"Video {Id(url)}", Duration = 60 }));

        public Task<RunResult<string>> RunVideoDownloadAsync(string url, IProgress<DownloadProgress>? progress = null,
            IProgress<string>? output = null, CancellationToken ct = default, OptionSet? overrideOptions = null) =>
            Download(url, output, ct);
    }
}
