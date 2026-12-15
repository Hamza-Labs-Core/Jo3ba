using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia.Threading;
using Serilog;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Runs a change to what the screen shows on the UI thread, from any thread.</summary>
internal static class UiThread
{
    /// <summary>A query for the window that takes longer than this is logged as a warning.</summary>
    internal static readonly TimeSpan SlowQuery = TimeSpan.FromSeconds(1);

    /// <summary>Whether this is the window's thread of a running app (never in tests or on the command line).</summary>
    public static bool IsCurrent => global::Avalonia.Application.Current != null && Dispatcher.UIThread.CheckAccess();

    public static Task RunAsync(Action action)
    {
        // Without a running app (tests, the command line before start) there is no UI thread to wait for
        if (global::Avalonia.Application.Current == null || Dispatcher.UIThread.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        return Dispatcher.UIThread.InvokeAsync(action).GetTask();
    }

    /// <summary>
    /// Runs database or disk work for the window on a background thread when called from the window's thread, and
    /// returns there for the result. Microsoft.Data.Sqlite has no real asynchronous I/O: its "async" methods run the
    /// whole query on the calling thread, so awaiting a query on the UI thread freezes the window for as long as the
    /// query takes. Elsewhere (a background thread, tests) the work runs where it is called.
    /// </summary>
    /// <param name="what">What is loaded, for the log.</param>
    /// <param name="work">The query.</param>
    /// <param name="onUiThread">Whether the caller is on the UI thread; <see cref="IsCurrent"/> when not given.</param>
    public static async Task<T> QueryAsync<T>(string what, Func<Task<T>> work, Func<bool>? onUiThread = null)
    {
        if (!(onUiThread ?? (() => IsCurrent))())
            return await work();

        var watch = Stopwatch.StartNew();
        var result = await Task.Run(work);
        watch.Stop();
        if (watch.Elapsed >= SlowQuery)
            Log.Warning("Slow query for the window, run off the UI thread: {What} took {Milliseconds} ms", what, watch.ElapsedMilliseconds);
        else
            Log.Debug("Query for the window run off the UI thread: {What} took {Milliseconds} ms", what, watch.ElapsedMilliseconds);
        return result;
    }
}
