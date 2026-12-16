using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Serilog;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Starts the app again after it closes, e.g. to apply a restored database before anything opens it.
/// </summary>
public static class AppRestart
{
    /// <summary>Tells the new instance to wait until the one that started it has closed.</summary>
    public const string WaitForExitArgument = "--wait-for-exit";

    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Starts a new instance with the same arguments, which waits for this one to close, then asks this one to close.
    /// When <see cref="SystemShell.IsSuppressed"/>, the new instance is only recorded, not started.
    /// </summary>
    public static bool Restart(Action shutdown, out string? error)
    {
        var executable = Environment.ProcessPath;
        if (string.IsNullOrEmpty(executable))
        {
            error = "The app could not find its own program file to start again. Close and open it yourself.";
            Log.Error("Restart failed: no process path");
            return false;
        }

        try
        {
            var startInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                WorkingDirectory = AppContext.BaseDirectory
            };
            foreach (var argument in BuildArguments(Environment.GetCommandLineArgs().Skip(1), Environment.ProcessId))
            {
                startInfo.ArgumentList.Add(argument);
            }

            Log.Information("Restarting: {Executable} {Arguments}", executable, string.Join(' ', startInfo.ArgumentList));
            SystemShell.Start(startInfo);
        }
        catch (Exception ex)
        {
            error = $"The app could not start again: {ex.Message}. Close and open it yourself.";
            Log.Error(ex, "Restart failed");
            return false;
        }

        error = null;
        shutdown();
        return true;
    }

    /// <summary>
    /// The arguments for the new instance: the same ones, plus the process to wait for. Without the updater's
    /// handshake (<see cref="UpdateHealth.Argument"/>): the restarted app is an ordinary start, not one by the updater.
    /// </summary>
    public static IReadOnlyList<string> BuildArguments(IEnumerable<string> current, int processId)
    {
        var withoutHandshake = UpdateHealth.WithoutArguments(current.ToArray(), out var updaterPid);
        if (updaterPid != null)
            Log.Information("Restart: the updater's arguments (PID {Pid}) are left out", updaterPid);
        return WithoutWait(withoutHandshake, out _)
            .Append(WaitForExitArgument)
            .Append(processId.ToString(CultureInfo.InvariantCulture))
            .ToList();
    }

    /// <summary>
    /// Run at start: when the arguments name a process that is closing, waits for it, so it no longer holds the
    /// database. Returns the arguments without that part.
    /// </summary>
    public static string[] WaitForPreviousInstance(string[] args)
    {
        var rest = WithoutWait(args, out var processId);
        if (processId is not { } id)
        {
            return args;
        }

        try
        {
            using var previous = Process.GetProcessById(id);
            if (!previous.WaitForExit(WaitLimit))
            {
                Log.Warning("The previous instance {Pid} is still running after {Seconds} s", id, WaitLimit.TotalSeconds);
            }
        }
        catch (ArgumentException)
        {
            // It has already closed
        }
        catch (InvalidOperationException)
        {
            // It has already closed
        }

        return rest;
    }

    private static string[] WithoutWait(string[] args, out int? processId)
    {
        processId = null;
        var rest = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == WaitForExitArgument)
            {
                if (i + 1 < args.Length && int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                {
                    processId = id;
                    i++;
                }

                continue;
            }

            rest.Add(args[i]);
        }

        return rest.ToArray();
    }
}
