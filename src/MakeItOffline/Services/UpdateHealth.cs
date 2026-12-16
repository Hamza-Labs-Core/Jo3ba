using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using Serilog;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// How a Jo3ba that the updater started tells the updater that it started well. The updater passes
/// <see cref="Argument"/> with its process id; once the window is up, the app creates a named lock that the updater
/// looks for (<see cref="LockName"/>). Only then does the updater count the update as done; when the app ends before
/// that (it crashed, or stopped with exit code 3), the updater puts the previous version back.
/// </summary>
public static class UpdateHealth
{
    public const string Argument = "--updated-by";

    private static int? _updaterPid;
    private static Mutex? _healthy;

    /// <summary>The name of the lock that says the Jo3ba started by updater <paramref name="updaterPid"/> is healthy.</summary>
    public static string LockName(int updaterPid) => $"Jo3ba-update-healthy-{updaterPid.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>Takes <see cref="Argument"/> and its process id out of the arguments.</summary>
    public static string[] TakeArguments(string[] args, out int? updaterPid)
    {
        updaterPid = null;
        var rest = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == Argument)
            {
                if (i + 1 < args.Length && int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var pid))
                {
                    updaterPid = pid;
                    i++;
                }

                continue;
            }

            rest.Add(args[i]);
        }

        _updaterPid = updaterPid;
        return rest.ToArray();
    }

    /// <summary>Tells the updater that started this Jo3ba that it is up. Does nothing when no updater started it.</summary>
    public static void ReportHealthy()
    {
        if (_updaterPid is not { } pid || _healthy != null)
            return;

        try
        {
            // Held until the app ends; the updater only checks that it exists
            _healthy = new Mutex(true, LockName(pid));
            Log.Information("Told the updater (PID {Pid}) that Jo3ba started", pid);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException or PlatformNotSupportedException)
        {
            Log.Warning(ex, "Could not tell the updater (PID {Pid}) that Jo3ba started; it counts the update as done when Jo3ba is still running at its time limit", pid);
        }
    }

    /// <summary>Has the Jo3ba started by updater <paramref name="updaterPid"/> said that it is up?</summary>
    public static bool IsReported(int updaterPid)
    {
        try
        {
            if (!Mutex.TryOpenExisting(LockName(updaterPid), out var mutex))
                return false;
            mutex.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // It exists but belongs to the app: that is the answer
            return ex is UnauthorizedAccessException;
        }
    }
}
