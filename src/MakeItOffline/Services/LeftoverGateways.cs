using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Stops the VPN gateways (WireProxy) that an earlier Jo3ba left running when it crashed or was ended. They keep their
/// local ports, so a new gateway cannot start there and downloads would go through the old one, on the server it had.
/// They also keep files in the data folder open, so the folder cannot be renamed.
/// </summary>
internal static class LeftoverGateways
{
    private const string ProcessName = "wireproxy";
    private const int ExitWaitMilliseconds = 3000;

    /// <summary>Where Jo3ba keeps its own WireProxy inside a data folder.</summary>
    internal static string ToolsFolder(string dataFolder) => Path.Combine(dataFolder, "vpn", "tools");

    /// <summary>
    /// Stops every WireProxy that was started from one of these folders. Only call it while no other Jo3ba uses them.
    /// A WireProxy from anywhere else, such as the user's own, is left alone, and so is one of another Windows session:
    /// a Jo3ba there may be using it, and is not seen from here.
    /// </summary>
    /// <returns>What was done, for the log.</returns>
    public static IReadOnlyList<(bool Warning, string Text)> Stop(IReadOnlyCollection<string> toolsFolders)
    {
        Process[] processes;
        try
        {
            processes = Process.GetProcessesByName(ProcessName);
        }
        catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException or System.ComponentModel.Win32Exception)
        {
            return [(true, $"Could not look for VPN gateways of an earlier session: {ex.Message}")];
        }

        var session = CurrentSession();
        var stopped = 0;
        var steps = new List<(bool Warning, string Text)>();
        foreach (var process in processes)
        {
            using (process)
            {
                if (!StartedFrom(process, toolsFolders, session))
                    continue;
                try
                {
                    process.Kill(entireProcessTree: true);
                    if (process.WaitForExit(ExitWaitMilliseconds))
                        stopped++;
                    else
                        steps.Add((true, "A VPN gateway of an earlier session did not stop in time"));
                }
                catch (InvalidOperationException)
                {
                    // It closed meanwhile
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or NotSupportedException or AggregateException)
                {
                    steps.Add((true, $"Could not stop a VPN gateway of an earlier session: {ex.Message}"));
                }
            }
        }

        if (stopped > 0)
            steps.Insert(0, (false, $"Stopped {stopped} VPN gateway(s) that an earlier session left running"));
        return steps;
    }

    /// <summary>The Windows session of this process, or null elsewhere.</summary>
    private static int? CurrentSession()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        using var current = Process.GetCurrentProcess();
        return current.SessionId;
    }

    private static bool StartedFrom(Process process, IReadOnlyCollection<string> toolsFolders, int? session)
    {
        try
        {
            if (session != null && process.SessionId != session)
                return false;
            var folder = Path.GetDirectoryName(process.MainModule?.FileName);
            return folder != null && toolsFolders.Any(tools => AppPaths.SamePath(tools, folder));
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            // It closed meanwhile, or belongs to someone else
            return false;
        }
    }
}
