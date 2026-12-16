using System;
using System.Collections.Generic;
using System.Globalization;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// How a Jo3ba that the updater started tells the updater that it started well. The updater passes
/// <see cref="Argument"/> with its process id; once the window is up, the app creates a named lock that the updater
/// looks for (<see cref="LockName"/>). Only then does the updater count the update as done; when the app ends before
/// that (it crashed, or stopped with exit code 3), the updater puts the previous version back.
/// <para>
/// While an update can still be rolled back, nothing that the previous version needs is changed: the data folders are
/// not renamed (<see cref="DataFolderRename"/>), the program from before the rename is not removed and the updater's
/// staging folder is kept. That is the case on a start by the updater (<see cref="Argument"/>) and on any start while
/// the updater still runs (it holds <see cref="UpdaterLockName"/> for its whole run).
/// </para>
/// </summary>
public static class UpdateHealth
{
    public const string Argument = "--updated-by";

    private static int? _updaterPid;
    private static Mutex? _healthy;
    private static Mutex? _updaterRunning;
    private static bool _updaterHeld;
    private static volatile bool _committed;

    /// <summary>Was this Jo3ba started by the updater, which waits for it to say that it is up?</summary>
    public static bool IsHandshakeStart => _updaterPid != null;

    /// <summary>
    /// The updater that started this Jo3ba said it is done, after this Jo3ba told it that it is up
    /// (<see cref="WaitUntilCommittedAsync(TimeSpan, CancellationToken)"/>): the update can no longer be rolled back.
    /// </summary>
    public static bool IsCommitted => _committed;

    /// <summary>
    /// Can an update still be rolled back: this Jo3ba was started by the updater and that updater has not finished,
    /// or an updater of this user's data is still running. Then nothing the previous version needs may change.
    /// </summary>
    public static bool UpdatePending => (IsHandshakeStart && !_committed) || IsUpdaterRunning(AppPaths.LocalRoot);

    /// <summary>
    /// On a start by the updater: waits, after <see cref="ReportHealthy"/>, until the updater has ended. It ends only
    /// once it has counted the update as done (a rollback stops this Jo3ba first), so from then on the update stays
    /// and <see cref="UpdatePending"/> is false for the rest of this session. Returns at once with true on any other
    /// start, and with false when the updater still runs after <paramref name="timeout"/>.
    /// </summary>
    public static Task<bool> WaitUntilCommittedAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (_updaterPid is not { } pid)
            return Task.FromResult(true);

        var localRoot = AppPaths.LocalRoot;
        return WaitUntilCommittedAsync(
            () => IsProcessRunning(pid) || IsUpdaterRunning(localRoot),
            (delay, token) => Task.Delay(delay, token),
            TimeSpan.FromSeconds(1),
            timeout,
            cancellationToken);
    }

    /// <summary>
    /// Waits until <paramref name="updaterRunning"/> says no, then counts the update as committed. Polls every
    /// <paramref name="poll"/>, at most <paramref name="timeout"/> long. <paramref name="delay"/> is replaced in tests.
    /// </summary>
    internal static async Task<bool> WaitUntilCommittedAsync(
        Func<bool> updaterRunning,
        Func<TimeSpan, CancellationToken, Task> delay,
        TimeSpan poll,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (_committed)
            return true;

        var waited = TimeSpan.Zero;
        while (updaterRunning())
        {
            if (waited >= timeout)
            {
                Log.Warning("The updater still runs after {Seconds}s; the program and the startup entry from before the rename stay until a later start", (int)timeout.TotalSeconds);
                return false;
            }

            await delay(poll, cancellationToken).ConfigureAwait(false);
            waited += poll;
        }

        _committed = true;
        Log.Information("The updater has finished: the update is done and can no longer be rolled back");
        return true;
    }

    /// <summary>Forget that the update was counted as done (tests).</summary>
    internal static void ResetForTests() => _committed = false;

    private static bool IsProcessRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // Not running any more (or not ours to look at: the updater is this user's, so that means gone)
            return ex is System.ComponentModel.Win32Exception;
        }
    }

    /// <summary>The lock an updater holds while it runs, for the data under <paramref name="localRoot"/>.</summary>
    public static string UpdaterLockName(string localRoot) => $"Jo3ba-updater-{DataFolderRename.LockKey(localRoot)}";

    /// <summary>
    /// Taken by the updater for its whole run, on the thread that ends it (<c>Program.Main</c>), so another start
    /// knows that the update can still be rolled back. Released by <see cref="EndUpdaterRun"/>.
    /// </summary>
    internal static void BeginUpdaterRun(string localRoot)
    {
        try
        {
            _updaterRunning = new Mutex(false, UpdaterLockName(localRoot));
            try
            {
                _updaterHeld = _updaterRunning.WaitOne(TimeSpan.Zero);
            }
            catch (AbandonedMutexException)
            {
                // Left by an updater that crashed; it is this one's now
                _updaterHeld = true;
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException or PlatformNotSupportedException)
        {
            // Without it, a start by the updater still renames nothing (it carries the argument)
            _updaterRunning?.Dispose();
            _updaterRunning = null;
            _updaterHeld = false;
        }
    }

    internal static void EndUpdaterRun()
    {
        try
        {
            if (_updaterHeld)
                _updaterRunning?.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Not held by this thread; the lock goes when the updater ends
        }

        _updaterRunning?.Dispose();
        _updaterRunning = null;
        _updaterHeld = false;
    }

    /// <summary>
    /// Is an updater for the data under <paramref name="localRoot"/> running now? The lock is taken and let go again:
    /// one left behind by an updater that crashed can be taken, so it does not count.
    /// </summary>
    public static bool IsUpdaterRunning(string localRoot)
    {
        Mutex? mutex = null;
        try
        {
            mutex = new Mutex(false, UpdaterLockName(localRoot));
            bool taken;
            try
            {
                taken = mutex.WaitOne(TimeSpan.Zero);
            }
            catch (AbandonedMutexException)
            {
                taken = true;
            }

            if (taken)
                mutex.ReleaseMutex();
            return !taken;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException or PlatformNotSupportedException)
        {
            // It exists but cannot be opened: an updater holds it
            return ex is UnauthorizedAccessException;
        }
        finally
        {
            mutex?.Dispose();
        }
    }

    /// <summary>The name of the lock that says the Jo3ba started by updater <paramref name="updaterPid"/> is healthy.</summary>
    public static string LockName(int updaterPid) => $"Jo3ba-update-healthy-{updaterPid.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>Takes <see cref="Argument"/> and its process id out of the arguments.</summary>
    public static string[] TakeArguments(string[] args, out int? updaterPid)
    {
        var rest = WithoutArguments(args, out updaterPid);
        _updaterPid = updaterPid;
        return rest;
    }

    /// <summary>
    /// The arguments without <see cref="Argument"/> and its process id, changing nothing else. A restart uses it, so
    /// the new instance does not take itself for a start by the updater (that updater is gone).
    /// </summary>
    public static string[] WithoutArguments(string[] args, out int? updaterPid)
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
