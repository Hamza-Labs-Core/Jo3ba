using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using YoutubeDLSharp;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// One run of yt-dlp or a fork. YoutubeDLSharp's own run reads the exit code in an event that .NET can raise a second
/// time, when a run is stopped at the moment it ends by itself. The process is closed by then, and the exception of an
/// event ends the whole application. Here the code that waits for the process is the only one that closes it.
/// </summary>
internal static partial class YtDlpProcess
{
    /// <summary>How long a stopped run may take to be gone, so that its files are free when the caller goes on.</summary>
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);

    [GeneratedRegex(@"Downloading video (\d+) of (\d+)")]
    private static partial Regex PlaylistLine();

    [GeneratedRegex(@"\[download\]\s+(?:(?<percent>[\d\.]+)%(?:\s+of\s+\~?\s*(?<total>[\d\.\w]+))?\s+at\s+(?:(?<speed>[\d\.\w]+\/s)|[\w\s]+)\s+ETA\s(?<eta>[\d\:]+))?")]
    private static partial Regex ProgressLine();

    [GeneratedRegex(@"\[(\w+)\]\s+")]
    private static partial Regex PostProcessingLine();

    /// <summary>
    /// Runs the program to its end and gives its exit code. Stopping it ends what it started too.
    /// </summary>
    /// <param name="output">Gets each line of the output, in order.</param>
    /// <param name="error">Gets each line of the errors, in order, also while <paramref name="output"/> runs.</param>
    /// <exception cref="OperationCanceledException">The run was stopped.</exception>
    /// <exception cref="Win32Exception">The program could not be started.</exception>
    public static async Task<int> RunAsync(string program, string arguments, Action<string> output, Action<string> error, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(program, arguments)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            }
        };

        // A virus scanner can hold up the start of a program
        await Task.Run(process.Start, CancellationToken.None).ConfigureAwait(false);
        // Leaving this scope waits for a stop that is under way, before the process is closed
        using var stop = ct.Register(() => Kill(process));
        var reading = Task.WhenAll(ReadAsync(process, process.StandardOutput, output), ReadAsync(process, process.StandardError, error));
        try
        {
            await reading.WaitAsync(ct).ConfigureAwait(false);
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Closing the process below ends the reading, which nobody waits for any more
            _ = reading.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            await WaitUntilGoneAsync(process).ConfigureAwait(false);
            throw;
        }

        return process.ExitCode;
    }

    private static async Task ReadAsync(Process process, StreamReader reader, Action<string> report)
    {
        try
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
                report(line);
        }
        catch
        {
            // The program would wait for ever for someone to read the rest
            Kill(process);
            throw;
        }
    }

    private static async Task WaitUntilGoneAsync(Process process)
    {
        using var limit = new CancellationTokenSource(StopTimeout);
        try
        {
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            LoggerService.ForContext("YtDlpProcess").LogWarning("A stopped downloader is still running after {Seconds} s", StopTimeout.TotalSeconds);
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException)
        {
            // It ended by itself, or a program it started did
        }
    }

    /// <summary>Reads how far a download is from the lines of the output, as YoutubeDLSharp does.</summary>
    public sealed class ProgressReader(IProgress<DownloadProgress> progress)
    {
        private bool _isDownloading;

        public void Read(string line)
        {
            if (ProgressLine().Match(line) is { Success: true } download)
            {
                progress.Report(download.Groups["percent"].Success
                    ? new DownloadProgress(DownloadState.Downloading,
                        float.TryParse(download.Groups["percent"].ValueSpan, NumberStyles.Float, CultureInfo.InvariantCulture, out var percent) ? percent / 100 : 0,
                        Text(download, "total"), Text(download, "speed"), Text(download, "eta"))
                    : new DownloadProgress(DownloadState.Downloading));
                _isDownloading = true;
            }
            else if (PlaylistLine().Match(line) is { Success: true } playlist)
            {
                progress.Report(new DownloadProgress(DownloadState.PreProcessing, index: int.Parse(playlist.Groups[1].ValueSpan, CultureInfo.InvariantCulture)));
                _isDownloading = false;
            }
            else if (_isDownloading && PostProcessingLine().IsMatch(line))
            {
                progress.Report(new DownloadProgress(DownloadState.PostProcessing, 1));
                _isDownloading = false;
            }
        }

        private static string? Text(Match match, string group) => match.Groups[group] is { Success: true } found ? found.Value : null;
    }
}
