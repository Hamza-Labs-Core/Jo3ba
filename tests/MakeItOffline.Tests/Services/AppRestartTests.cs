using System;
using System.Diagnostics;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

public class AppRestartTests
{
    [Fact]
    public void BuildArguments_ShouldKeepTheArgumentsAndNameThisProcess()
    {
        AppRestart.BuildArguments(["--headless"], 42).Should().Equal("--headless", AppRestart.WaitForExitArgument, "42");
    }

    [Fact]
    public void BuildArguments_ShouldReplaceAnEarlierWait()
    {
        AppRestart.BuildArguments(["--headless", AppRestart.WaitForExitArgument, "7"], 42)
            .Should().Equal("--headless", AppRestart.WaitForExitArgument, "42");
    }

    [Fact]
    public void WaitForPreviousInstance_ShouldRemoveTheWaitAndNotWaitForAClosedProcess()
    {
        using var finished = Process.Start(new ProcessStartInfo("dotnet", "--version")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false
        })!;
        finished.WaitForExit();
        var watch = Stopwatch.StartNew();

        var rest = AppRestart.WaitForPreviousInstance(["--headless", AppRestart.WaitForExitArgument, finished.Id.ToString()]);

        rest.Should().Equal("--headless");
        // A running process is waited for up to a minute: half of that still tells the two apart on a busy machine
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void WaitForPreviousInstance_WithoutAWait_ShouldReturnTheArguments()
    {
        string[] args = ["--headless"];

        AppRestart.WaitForPreviousInstance(args).Should().BeSameAs(args);
    }

    [Fact]
    public void Restart_WhenSuppressed_ShouldOnlyRecordTheNewInstanceAndShutDown()
    {
        SystemShell.IsSuppressed = true;
        var shutDown = false;

        AppRestart.Restart(() => shutDown = true, out var error).Should().BeTrue(error);

        shutDown.Should().BeTrue();
        SystemShell.LastOpened.Should().Contain(AppRestart.WaitForExitArgument).And.Contain(Environment.ProcessId.ToString());
    }
}
