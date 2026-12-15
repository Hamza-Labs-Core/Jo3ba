using System;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// A download run's lines end with the run: closing its output waits for a line being handled, and no part of a
/// line (the download's progress, its kept output, its terminal) is handled after it.
/// </summary>
public sealed class DownloadOutputLifetimeTests
{
    [Fact]
    public async Task Close_ShouldWaitForALineInFlightAndDropEveryLineAfterIt()
    {
        var item = new DownloadItem { Title = "Lifetime" };
        var terminal = new TerminalInstance();
        var attempt = item.BeginAttempt(terminal);
        var output = new DownloadOutput(terminal, attempt, attempt.RunId);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var updates = 0;
        // As a recording's progress: updates the download, then passes the line on to the run's output
        var guarded = output.Guard(new Progress(value =>
        {
            Interlocked.Increment(ref updates);
            if (value == "paused line")
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            }
            output.Report(value);
        }));

        var inFlight = Task.Run(() => guarded.Report("paused line"));
        entered.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();
        var closing = Task.Run(output.Close);

        (await Task.WhenAny(closing, Task.Delay(200))).Should().NotBeSameAs(closing, "closing waits for the line in flight");
        release.Set();
        await Task.WhenAll(inFlight, closing).WaitAsync(TimeSpan.FromSeconds(10));

        guarded.Report("late line");
        output.Report("late line");

        output.IsClosed.Should().BeTrue();
        updates.Should().Be(1, "a line after the end does not update the download");
        attempt.GetOutput().Should().Contain("paused line").And.NotContain("late line");
    }

    private sealed class Progress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }
}
