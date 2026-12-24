using System;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Finishes the search index of the open database after startup, as a job in the status bar, so that startup is not slower.
/// Until the job is done, searches use LIKE. It can be stopped, for switching databases, and goes on where it was later.
/// </summary>
internal sealed class SearchIndexBuild(IDbContextFactory<MakeItOfflineDbContext> contextFactory, IBackgroundJobService? jobs)
{
    private readonly ILoggerService _logger = LoggerService.ForContext<SearchIndexBuild>();
    private readonly object _sync = new();
    private CancellationTokenSource? _stop;
    private Task _running = Task.CompletedTask;

    /// <summary>How long it waits, so that the first screens load first.</summary>
    internal TimeSpan Delay { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>The build that runs now (for tests).</summary>
    internal Task Running { get { lock (_sync) return _running; } }

    public void Start()
    {
        lock (_sync)
        {
            if (!_running.IsCompleted)
                return;
            _stop = new CancellationTokenSource();
            var token = _stop.Token;
            _running = Task.Run(() => RunAsync(token));
        }
    }

    /// <summary>Stops the build and waits until it has let go of the database. Returns whether one was running.</summary>
    public async Task<bool> StopAsync()
    {
        Task running;
        lock (_sync)
        {
            running = _running;
            if (running.IsCompleted)
                return false;
            _stop!.Cancel();
        }

        await running.ConfigureAwait(false);
        return true;
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        BackgroundJob? job = null;
        try
        {
            await Task.Delay(Delay, cancellationToken).ConfigureAwait(false);
            if (jobs != null)
                await UiThread.RunAsync(() => job = jobs.CreateDatabaseJob(Loc.T("Initialization.BuildingSearchIndex"))).ConfigureAwait(false);
            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var result = await new LibraryIndexSetup(context).BuildSearchIndexAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Search index ready: {Videos} videos in {Elapsed} ms", result.Videos, result.ElapsedMilliseconds);
            await EndJobAsync(done => jobs!.CompleteJob(done)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogInformation("The search index build was stopped; it goes on where it was");
            await EndJobAsync(stopped => jobs!.CancelJob(stopped)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Searches keep using LIKE; Settings > Rebuild search index tries again
            _logger.LogError(ex, "Could not build the search index");
            await EndJobAsync(failed => jobs!.FailJob(failed, ex.Message)).ConfigureAwait(false);
        }

        Task EndJobAsync(Action<BackgroundJob> end) => job is { } shown ? UiThread.RunAsync(() => end(shown)) : Task.CompletedTask;
    }
}
