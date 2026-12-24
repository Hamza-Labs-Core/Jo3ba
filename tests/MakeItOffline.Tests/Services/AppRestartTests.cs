using System;
using System.Diagnostics;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

// SystemShell.LastOpened is shared: these classes take turns
[Collection("SystemShell")]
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
    public void BuildArguments_AfterAStartByTheUpdater_ShouldLeaveOutTheHandshake()
    {
        // A restart in the session that the updater started is an ordinary start: it must not wait for that updater
        // again, nor keep the data folders as they are for a rollback that can no longer happen
        AppRestart.BuildArguments(["--headless", UpdateHealth.Argument, "1234", "--minimized"], 42)
            .Should().Equal("--headless", "--minimized", AppRestart.WaitForExitArgument, "42");
        AppRestart.BuildArguments([UpdateHealth.Argument, "1234", AppRestart.WaitForExitArgument, "7"], 42)
            .Should().Equal(AppRestart.WaitForExitArgument, "42");
    }

    [Fact]
    public void UpdateHealth_WithoutArguments_ShouldTakeOutTheHandshake()
    {
        UpdateHealth.WithoutArguments(["--headless", UpdateHealth.Argument, "77"], out var pid).Should().Equal("--headless");
        pid.Should().Be(77);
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
