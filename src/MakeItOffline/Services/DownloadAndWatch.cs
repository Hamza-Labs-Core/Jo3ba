using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using QueueStatus = MakeItOffline.Avalonia.Models.DownloadStatus;

namespace MakeItOffline.Avalonia.Services;

/// <summary>How "Download and watch" plays the video: from the web while it downloads, or its file once downloaded.</summary>
public enum WatchWay
{
    /// <summary>The stream address yt-dlp gave, played at once while the download runs.</summary>
    Stream,

    /// <summary>No stream address: the file is played when the download ends (Tartube's way).</summary>
    AfterDownload
}

/// <summary>What "Download and watch" decided: the way, and the stream address when there is one.</summary>
public sealed record WatchPlan(WatchWay Way, Uri? Stream);

/// <summary>
/// "Download and watch", as Tartube's: the video is queued to download first, and plays in the built-in player while
/// it downloads, from the stream address yt-dlp gives (a single file with sound and picture, so LibVLC can read it
/// as it comes). When there is no such address, the file plays once the download ends, as Tartube does.
/// </summary>
public sealed class DownloadAndWatch
{
    /// <summary>A single file with picture and sound, at most 1080p; LibVLC cannot join separate streams.</summary>
    internal const string StreamFormat = "best[acodec!=none][vcodec!=none][height<=?1080]/best[acodec!=none][vcodec!=none]/best";

    /// <summary>How long yt-dlp may take to give the address.</summary>
    internal static readonly TimeSpan ResolveTimeout = TimeSpan.FromSeconds(45);

    /// <summary>Runs a program with its arguments; returns its exit code and what it wrote.</summary>
    public delegate Task<(int ExitCode, string Output)> ProgramRunner(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken);

    private readonly Func<string?> _ytDlp;
    private readonly ProgramRunner _run;
    private readonly ILoggerService _logger;

    public DownloadAndWatch(Func<string?> ytDlpPath, ProgramRunner? run = null, ILoggerService? logger = null)
    {
        _ytDlp = ytDlpPath;
        _run = run ?? RunAsync;
        _logger = logger ?? LoggerService.ForContext<DownloadAndWatch>();
    }

    /// <summary>yt-dlp as Settings name it, else from PATH.</summary>
    public static DownloadAndWatch For(AppSettings? settings) =>
        new(() => FfmpegSplitMediaTool.ResolveExecutable(settings?.YtDlpPath, "yt-dlp"));

    /// <summary>The arguments that ask yt-dlp for the stream address of a video, without downloading it.</summary>
    internal static IReadOnlyList<string> ArgumentsFor(string url) =>
        ["--get-url", "--format", StreamFormat, "--no-playlist", "--no-warnings", "--", url];

    /// <summary>The first web address yt-dlp wrote, or null.</summary>
    internal static Uri? FirstWebAddress(string? output) =>
        (output ?? string.Empty)
        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(line => Uri.TryCreate(line, UriKind.Absolute, out var uri) ? uri : null)
        .FirstOrDefault(uri => uri != null && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps));

    /// <summary>Whether the video can be watched this way: it has a web address.</summary>
    public static bool CanWatch(Video? video) =>
        video != null && Uri.TryCreate(video.Url, UriKind.Absolute, out var uri)
                      && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>
    /// How to watch the video: its stream address when yt-dlp gives one in time, else after the download. Never
    /// throws: any trouble means waiting for the file.
    /// </summary>
    public async Task<WatchPlan> PlanAsync(string url, CancellationToken cancellationToken = default)
    {
        var stream = await ResolveAsync(ArgumentsFor(url), cancellationToken);
        return new WatchPlan(stream == null ? WatchWay.AfterDownload : WatchWay.Stream, stream);
    }

    /// <summary>Play online must not run download or post-processing options from a local config.</summary>
    public Task<Uri?> ResolveStreamAsync(string url, CancellationToken cancellationToken = default) =>
        ResolveAsync(["--ignore-config", "--simulate", .. ArgumentsFor(url)], cancellationToken);

    private async Task<Uri?> ResolveAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ResolveTimeout);
        var watch = Stopwatch.StartNew();
        try
        {
            var program = await Task.Run(_ytDlp, timeout.Token);
            if (string.IsNullOrWhiteSpace(program))
            {
                _logger.LogWarning("Stream lookup: yt-dlp was not found");
                return null;
            }
            timeout.Token.ThrowIfCancellationRequested();
            var (code, output) = await _run(program, arguments, timeout.Token);
            var stream = code == 0 ? FirstWebAddress(output) : null;
            if (stream == null)
            {
                _logger.LogInformation("Stream lookup: no stream address (exit code {Code}) after {Ms} ms",
                    code, watch.ElapsedMilliseconds);
                return null;
            }

            _logger.LogInformation("Stream lookup: resolved {Host} ({Ms} ms)", stream.Host, watch.ElapsedMilliseconds);
            return stream;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Stream lookup: yt-dlp gave no stream address within {Seconds} s",
                ResolveTimeout.TotalSeconds);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Stream lookup: could not ask yt-dlp for a stream address ({Error})", ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Waits for the queue to finish downloading <paramref name="url"/>; returns the file, or null when the download
    /// failed or was cancelled.
    /// </summary>
    public static async Task<string?> WaitForFileAsync(IDownloadQueueManager queue, string url, CancellationToken cancellationToken = default)
    {
        var ended = new TaskCompletionSource<DownloadItem>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnEnded(object? sender, DownloadItem item)
        {
            if (string.Equals(item.Url, url, StringComparison.Ordinal))
                ended.TrySetResult(item);
        }

        queue.DownloadEnded += OnEnded;
        try
        {
            // It may have ended before this started to wait
            if (queue.QueueItems.LastOrDefault(i => string.Equals(i.Url, url, StringComparison.Ordinal)) is { } known
                && known.Status is QueueStatus.Complete or QueueStatus.Failed or QueueStatus.Cancelled)
                ended.TrySetResult(known);

            using var registration = cancellationToken.Register(() => ended.TrySetCanceled(cancellationToken));
            var item = await ended.Task;
            return item.Status == QueueStatus.Complete && !string.IsNullOrWhiteSpace(item.FilePath) ? item.FilePath : null;
        }
        finally
        {
            queue.DownloadEnded -= OnEnded;
        }
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(program)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{program} did not start");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            throw;
        }

        await errors;
        return (process.ExitCode, await output);
    }
}
