using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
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

internal sealed record StreamLookup(Uri? Stream, string? Details);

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

    /// <summary>How long a download may be missing from the queue's list before it counts as taken off.</summary>
    internal static readonly TimeSpan RemovedGrace = TimeSpan.FromMilliseconds(500);

    /// <summary>Runs a program with its arguments; returns stdout on success and stderr on failure.</summary>
    public delegate Task<(int ExitCode, string Output)> ProgramRunner(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken);

    private readonly Func<string?> _ytDlp;
    private readonly ProgramRunner _run;
    private readonly ILoggerService _logger;
    private readonly AppSettings? _settings;

    public DownloadAndWatch(Func<string?> ytDlpPath, ProgramRunner? run = null, ILoggerService? logger = null, AppSettings? settings = null)
    {
        _settings = settings;
        _ytDlp = ytDlpPath;
        _run = run ?? RunAsync;
        _logger = logger ?? LoggerService.ForContext<DownloadAndWatch>();
    }

    /// <summary>yt-dlp as Settings name it, else from PATH.</summary>
    public static DownloadAndWatch For(AppSettings? settings) =>
        new(() => FfmpegSplitMediaTool.ResolveExecutable(settings?.YtDlpPath, "yt-dlp"), settings: settings);

    /// <summary>The arguments that ask yt-dlp for the stream address of a video, without downloading it.</summary>
    internal static IReadOnlyList<string> ArgumentsFor(string url, AppSettings? settings = null)
    {
        // Check availability before handing a signed address to LibVLC. Some formats resolve but return HTTP 403.
        var args = new List<string> { "--get-url", "--format", StreamFormat, "--no-playlist" };
        if (!DownloaderChoice.IsYoutubeDl(settings?.YtDlpPath))
            args.Insert(3, "--check-formats");
        if (settings != null)
        {
            foreach (var (option, value) in DownloadExtras.RuntimeOptions(settings))
            {
                args.Add(option);
                if (value != null)
                    args.Add(value);
            }
        }
        args.Add("--");
        args.Add(url);
        return args;
    }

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
        var result = await ResolveAsync(url, ArgumentsFor(url, _settings), cancellationToken);
        return new WatchPlan(result.Stream == null ? WatchWay.AfterDownload : WatchWay.Stream, result.Stream);
    }

    public async Task<Uri?> ResolveStreamAsync(string url, CancellationToken cancellationToken = default) =>
        (await LookupStreamAsync(url, cancellationToken)).Stream;

    /// <summary>Play online must not run download or post-processing options from a local config.</summary>
    internal Task<StreamLookup> LookupStreamAsync(string url, CancellationToken cancellationToken = default) =>
        ResolveAsync(url, ["--ignore-config", "--simulate", .. ArgumentsFor(url, _settings)], cancellationToken);

    private async Task<StreamLookup> ResolveAsync(string url, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ResolveTimeout);
        var watch = Stopwatch.StartNew();
        StreamLookup Failed(string reason, string? error = null)
        {
            var video = DuplicateDetectionService.ExtractId(url) ?? (Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "unknown");
            var details = $"yt-dlp ({video}) {reason}";
            if (!string.IsNullOrWhiteSpace(error))
                details += Environment.NewLine + SafeError(error);
            _logger.LogWarning("Stream lookup failed after {Ms} ms. {Details}", watch.ElapsedMilliseconds, details);
            return new(null, details);
        }

        try
        {
            var program = await Task.Run(_ytDlp, timeout.Token);
            if (string.IsNullOrWhiteSpace(program))
                return Failed("executable not found");

            timeout.Token.ThrowIfCancellationRequested();
            var (code, output) = await _run(program, arguments, timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            if (code != 0)
                return Failed($"exit code {code}", output);

            var stream = FirstWebAddress(output);
            if (stream == null)
                return Failed("returned no stream address");

            _logger.LogInformation("Stream lookup: resolved {Host} ({Ms} ms)", stream.Host, watch.ElapsedMilliseconds);
            return new(stream, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failed($"timed out after {ResolveTimeout.TotalSeconds} s");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Failed(ex.GetType().Name, ex.Message);
        }
    }

    // Keep the fatal error and recent warnings. Never copy a stream URL, credential header or local path.
    private static readonly Regex Credentials = new(
        @"\b(?:authorization|cookie|password|passwd|token|api[-_]?key|bearer|signature|sig)\b\s*[:=\s].*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static string SafeError(string error)
    {
        var lines = YtDlpDiagnostics.Clean([error]);
        var fatal = YtDlpDiagnostics.FatalLine(lines);
        var selected = fatal == null ? lines.TakeLast(4) : lines.Where(line => line != fatal).TakeLast(3).Prepend(fatal);
        return string.Join(Environment.NewLine, selected.Select(line =>
        {
            var text = AppHealthLog.HideDetails(Credentials.Replace(line, AppHealthLog.Hidden));
            return text.Length > 512 ? text[..512] + "…" : text;
        }));
    }

    /// <summary>
    /// Waits for the queue to finish downloading <paramref name="url"/>; returns the file, or null when the download
    /// failed, was cancelled, or was taken off the queue.
    /// </summary>
    public static async Task<string?> WaitForFileAsync(IDownloadQueueManager queue, string url, CancellationToken cancellationToken = default)
    {
        var ended = new TaskCompletionSource<DownloadItem>(TaskCreationOptions.RunContinuationsAsynchronously);
        var removed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnEnded(object? sender, DownloadItem item)
        {
            if (string.Equals(item.Url, url, StringComparison.Ordinal))
                ended.TrySetResult(item);
        }

        // Taken off the queue before it ended: no end is reported, and the wait would never stop
        async void OnListChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action is not (NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Reset) || IsQueued())
                return;
            // A move can take the row out and put it back
            await Task.Delay(RemovedGrace);
            if (!IsQueued())
                removed.TrySetResult();
        }

        bool IsQueued()
        {
            try
            {
                return queue.QueueItems.ToArray().Any(i => string.Equals(i.Url, url, StringComparison.Ordinal));
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                // The list changed while it was read; the next change asks again
                return true;
            }
        }

        queue.DownloadEnded += OnEnded;
        queue.QueueItems.CollectionChanged += OnListChanged;
        try
        {
            // It may have ended before this started to wait
            if (queue.QueueItems.LastOrDefault(i => string.Equals(i.Url, url, StringComparison.Ordinal)) is { } known
                && known.Status is QueueStatus.Complete or QueueStatus.Failed or QueueStatus.Cancelled)
                ended.TrySetResult(known);

            using var registration = cancellationToken.Register(() => ended.TrySetCanceled(cancellationToken));
            if (await Task.WhenAny(ended.Task, removed.Task) == removed.Task && !ended.Task.IsCompleted)
                return null;
            var item = await ended.Task;
            return item.Status == QueueStatus.Complete && !string.IsNullOrWhiteSpace(item.FilePath) ? item.FilePath : null;
        }
        finally
        {
            queue.DownloadEnded -= OnEnded;
            queue.QueueItems.CollectionChanged -= OnListChanged;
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

        await Task.WhenAll(output, errors);
        return (process.ExitCode, process.ExitCode == 0 ? await output : await errors);
    }
}
