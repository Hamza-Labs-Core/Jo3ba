using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>Stopping VPN gateways of an earlier session, with a harmless program under WireProxy's name.</summary>
public sealed class LeftoverGatewaysTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "LeftoverGateways", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Stop_ShouldEndOnlyGatewaysStartedFromTheGivenFolders()
    {
        if (OperatingSystem.IsMacOS())
            return;
        var tools = LeftoverGateways.ToolsFolder(Path.Combine(_root, "Jo3ba"));
        var started = new List<Process>();
        try
        {
            var leftover = StartGateway(tools);
            started.Add(leftover);
            var foreign = StartGateway(Path.Combine(_root, "elsewhere"));
            started.Add(foreign);

            leftover.HasExited.Should().BeFalse("the stand-in has to run");
            var steps = LeftoverGateways.Stop([tools]);

            steps.Should().ContainSingle().Which.Should().Be((false, "Stopped 1 VPN gateway(s) that an earlier session left running"));
            leftover.WaitForExit(5000).Should().BeTrue();
            foreign.HasExited.Should().BeFalse("the user's own WireProxy is left alone");
            LeftoverGateways.Stop([tools]).Should().BeEmpty();
        }
        finally
        {
            foreach (var process in started)
            {
                using (process)
                {
                    if (process.HasExited)
                        continue;
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(5000);
                }
            }
        }
    }

    private static Process StartGateway(string folder)
    {
        Directory.CreateDirectory(folder);
        // Not sleep itself on Linux: it can be one program for many commands, which goes by its name
        var windows = OperatingSystem.IsWindows();
        var program = Path.Combine(folder, windows ? "wireproxy.exe" : "wireproxy");
        File.Copy(windows ? Path.Combine(Environment.SystemDirectory, "ping.exe") : "/bin/bash", program);
        var start = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var argument in windows ? new[] { "-n", "60", "127.0.0.1" } : ["-c", "sleep 60; true"])
            start.ArgumentList.Add(argument);
        return Process.Start(start)!;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
