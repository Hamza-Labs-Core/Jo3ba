using System;
using System.Threading.Tasks;
using Avalonia.Threading;
using Serilog;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Writes unexpected errors to the log: one that nothing caught, on any thread, and a background task's error that
/// nobody looked at. Only that: no error is handled here, so what ended the app before still does.
/// </summary>
public sealed class GlobalExceptionHandler
{
    private readonly ILoggerService _logger;
    private readonly Action _closeLogs;

    /// <param name="logger">Where the errors go.</param>
    /// <param name="closeLogs">Writes out and closes the logs, before the process ends.</param>
    public GlobalExceptionHandler(ILoggerService logger, Action? closeLogs = null)
    {
        _logger = logger;
        _closeLogs = closeLogs ?? CloseLogs;
    }

    /// <summary>Starts watching every thread and background task. The dispatcher is not there yet: see <see cref="WatchDispatcher"/>.</summary>
    public void Register()
    {
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    /// <summary>Stops watching what <see cref="Register"/> and <see cref="WatchDispatcher"/> started to watch.</summary>
    public void Unregister(Dispatcher? dispatcher = null)
    {
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
        if (dispatcher != null)
            dispatcher.UnhandledException -= OnDispatcherException;
    }

    /// <summary>Starts watching the user interface thread, once Avalonia is set up.</summary>
    public void WatchDispatcher(Dispatcher dispatcher) => dispatcher.UnhandledException += OnDispatcherException;

    /// <summary>The process ends after this, without the <c>finally</c> of the main thread: the logs are written out here.</summary>
    internal void OnUnhandledException(object? sender, UnhandledExceptionEventArgs e)
    {
        var exception = e.ExceptionObject as Exception ?? new InvalidOperationException($"Not an exception: {e.ExceptionObject}");
        _logger.LogFatal(exception, "Unexpected error on thread {Thread}. The app ends: {Ends}", Environment.CurrentManagedThreadId, e.IsTerminating);
        if (e.IsTerminating)
            _closeLogs();
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e) =>
        _logger.LogError(e.Exception, "Unexpected error in a background task");

    /// <summary>Not marked as handled: it goes on to the main thread's <c>catch</c>, which ends the app and closes the logs.</summary>
    private void OnDispatcherException(object? sender, DispatcherUnhandledExceptionEventArgs e) =>
        _logger.LogFatal(e.Exception, "Unexpected error in the user interface");

    private static void CloseLogs()
    {
        DownloaderLog.Close();
        Log.CloseAndFlush();
    }
}
