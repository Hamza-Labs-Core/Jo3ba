using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Runs auto-delete once the downloads are done (<see cref="AppSettings.AutoDeleteAfterDownloads"/>), like Tartube's
/// "After every download operation": after a download ends, also a cancelled one, and nothing is queued or downloading any more.
/// </summary>
public sealed class AutoDeleteAfterDownloads : IDisposable
{
    /// <summary>How long the queue has to stay empty, so that downloads added one after another count as one run.</summary>
    public static readonly TimeSpan DefaultQuiet = TimeSpan.FromSeconds(10);

    private readonly IDownloadQueueManager _queue;
    private readonly AppSettings _settings;
    private readonly Func<Task> _run;
    private readonly Func<TimeSpan, Task> _delay;
    private readonly ILoggerService _logger = LoggerService.ForContext<AutoDeleteAfterDownloads>();
    private int _waiting;

    /// <param name="run">Runs auto-delete and records it (<see cref="AutoDeleteRunner.RunAsync"/>).</param>
    /// <param name="delay">Waits; <see cref="Task.Delay(TimeSpan)"/> by default.</param>
    public AutoDeleteAfterDownloads(IDownloadQueueManager queue, AppSettings settings, Func<Task> run, Func<TimeSpan, Task>? delay = null)
    {
        _queue = queue;
        _settings = settings;
        _run = run;
        _delay = delay ?? Task.Delay;
        _queue.DownloadEnded += OnDownloadEnded;
        _queue.DownloadCancelled += OnDownloadEnded;
    }

    private bool IsOn => _settings.AutoDeleteEnabled && _settings.AutoDeleteAfterDownloads;

    private void OnDownloadEnded(object? sender, DownloadItem item) => _ = CheckAsync();

    /// <summary>Runs auto-delete when the queue is empty and stays so; one wait serves every download that ends meanwhile.</summary>
    internal async Task CheckAsync()
    {
        if (!IsOn || !IsQueueIdle() || Interlocked.Exchange(ref _waiting, 1) == 1)
            return;
        try
        {
            await _delay(DefaultQuiet).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _waiting, 0);
        }

        // Another download was added: its end checks again
        if (!IsOn || !IsQueueIdle())
            return;
        _logger.LogInformation("All downloads are done: running auto-delete");
        await _run().ConfigureAwait(false);
    }

    /// <summary>The list may change on the UI thread while it is read here; then it is read again.</summary>
    private bool IsQueueIdle()
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return QuitWhenDone.IsIdle(_queue.QueueItems?.ToArray());
            }
            catch (InvalidOperationException) when (attempt < 5)
            {
                Thread.Sleep(20);
            }
        }
    }

    public void Dispose()
    {
        _queue.DownloadEnded -= OnDownloadEnded;
        _queue.DownloadCancelled -= OnDownloadEnded;
    }
}
