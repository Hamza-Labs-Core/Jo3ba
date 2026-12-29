using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using YoutubeDLSharp;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

internal static class ExternalDownloaderDetector
{
    internal static string ReceivedText(long bytes) => FormattableString.Invariant($"Streamlink · {bytes / 1048576d:F1} MB");

    public static ExternalDownloader? Resolve(AppSettings settings, DownloadProfile? profile, ILoggerService? logger = null)
    {
        var global = settings.Download;
        var profileSelection = TrimOrNull(profile?.ExternalDownloader);
        var selection = profileSelection ?? TrimOrNull(global?.ExternalDownloader);
        if (string.IsNullOrEmpty(selection) || selection.Equals("native", StringComparison.OrdinalIgnoreCase))
            return null;

        var normalized = selection.ToLowerInvariant();
        var program = normalized switch
        {
            "aria2c" => FirstNonWhiteSpace(profile?.Aria2Path, global?.Aria2Path),
            "streamlink" => FirstNonWhiteSpace(profile?.StreamlinkPath, global?.StreamlinkPath),
            "ffmpeg" => TrimOrNull(settings.FFmpegPath),
            _ => null
        };
        var path = Find(program ?? selection, settings.YtDlpPath);
        if (path == null)
        {
            logger?.LogWarning("ExternalDownloader {Downloader} not found or not executable. Using built-in yt-dlp", selection);
            return null;
        }

        var args = FirstNonWhiteSpace(
            profile?.ExternalDownloaderArgs,
            profileSelection == null ? global?.ExternalDownloaderArgs : null);
        var streamlink = normalized == "streamlink" ||
            Path.GetFileNameWithoutExtension(path).Equals("streamlink", StringComparison.OrdinalIgnoreCase);

        if (args != null)
        {
            var argsError = ProfileValidator.ValidateExternalDownloaderArgs(args, streamlink ? "streamlink" : selection);
            if (argsError != null)
            {
                logger?.LogWarning("Unsafe external downloader arguments ignored ({Reason})", argsError);
                args = null;
            }
        }

        return new ExternalDownloader(path, args, streamlink);
    }

    /// <summary>The Streamlink that Settings name, else the one on the PATH; null when there is none.</summary>
    public static string? FindStreamlink(AppSettings settings) =>
        Find(TrimOrNull(settings.Download?.StreamlinkPath) ?? "streamlink", settings.YtDlpPath);

    private static string? TrimOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? FirstNonWhiteSpace(string? first, string? second) =>
        TrimOrNull(first) ?? TrimOrNull(second);

    private static string? Find(string program, string? ytDlpPath)
    {
        if (program.IndexOfAny(['"', '\r', '\n', '\0']) >= 0 || program.StartsWith('-'))
            return null;
        var directories = Path.IsPathFullyQualified(program)
            ? [string.Empty]
            : new[] { Path.GetDirectoryName(ytDlpPath) }
                .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
        foreach (var directory in directories)
        {
            var folder = directory?.Trim('"');
            if (folder == null || (!Path.IsPathFullyQualified(program) && !Path.IsPathFullyQualified(folder)))
                continue;
            var candidate = Path.Combine(folder, program);
            if (OperatingSystem.IsWindows() && !Path.HasExtension(candidate))
                candidate += ".exe";
            if (!File.Exists(candidate) || candidate.Contains('"'))
                continue;
            if (OperatingSystem.IsWindows())
            {
                if (candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    return candidate;
                continue;
            }
            try
            {
                if ((File.GetUnixFileMode(candidate) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0)
                    return candidate;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }
}

internal sealed record ExternalDownloader(string Executable, string? Arguments, bool IsStreamlink)
{
    private const int MaxStreamlinkTitleLength = 120;
    private const int MaxCapturedStderrLines = 40;

    /// <summary>Streamlink's options that name another proxy, or a file that could, with the shortest start it takes.</summary>
    private static readonly (string Name, string Shortest)[] LeavesRoute =
        [("--http-proxy", "--http-p"), ("--https-proxy", "--https"), ("--config", "--co")];

    /// <summary>The user's arguments that a VPN route allows; null outside a route.</summary>
    private IReadOnlyList<string>? RouteArguments { get; init; }

    /// <summary>
    /// Streamlink for a VPN route: the user's arguments come after the route's proxy and another proxy among them would
    /// win. Returns the names of those left out.
    /// </summary>
    public (ExternalDownloader Streamlink, IReadOnlyList<string> LeftOut) ForRoute()
    {
        var kept = new List<string>();
        var leftOut = new List<string>();
        var tokens = UserArguments();
        for (var index = 0; index < tokens.Count; index++)
        {
            var name = tokens[index].Split('=', 2)[0];
            if (LeavesRoute.FirstOrDefault(o => VpnRouteArguments.Means(name, o.Name, o.Shortest)).Name is not { } option)
            {
                kept.Add(tokens[index]);
                continue;
            }

            leftOut.Add(option);
            // Its value is the next argument
            if (name.Length == tokens[index].Length)
                index++;
        }

        return (this with { RouteArguments = kept }, leftOut);
    }

    private IReadOnlyList<string> UserArguments()
    {
        var args = Arguments ?? "";
        if (args.StartsWith("streamlink:", StringComparison.OrdinalIgnoreCase))
            args = args["streamlink:".Length..];
        return string.IsNullOrWhiteSpace(args) ? [] : ProfileValidator.Tokenize(args);
    }

    public void Apply(OptionSet options)
    {
        if (IsStreamlink) return;
        options.AddCustomOption("--downloader", Executable);
        if (!string.IsNullOrEmpty(Arguments))
            options.AddCustomOption("--downloader-args", Arguments);
    }

    // Streamlink is not a yt-dlp downloader adapter. Capture its stdout without invoking a shell.
    internal ProcessStartInfo StreamlinkCommand(string url, string? proxy = null)
    {
        var start = new ProcessStartInfo(Executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        if (!string.IsNullOrWhiteSpace(proxy))
        {
            start.ArgumentList.Add("--http-proxy");
            start.ArgumentList.Add(proxy);
        }

        foreach (var token in RouteArguments ?? UserArguments())
            start.ArgumentList.Add(token);

        start.ArgumentList.Add("--stdout");
        start.ArgumentList.Add("--");
        start.ArgumentList.Add(url);
        start.ArgumentList.Add("best");
        return start;
    }

    /// <summary>
    /// Records what Streamlink writes. Until it is complete the file ends in ".part"; when the run fails or is cancelled,
    /// that file stays unless nothing was written.
    /// </summary>
    /// <param name="end">Ends the recording and completes the file with what was written.</param>
    /// <param name="writing">Told the finished file's name before anything is written.</param>
    public async Task<RunResult<string>> RecordAsync(
        DownloadItem item,
        string folder,
        CancellationToken ct,
        string? proxy = null,
        TerminalInstance? terminal = null,
        ILoggerService? logger = null,
        CancellationToken end = default,
        Func<string, Task>? writing = null)
    {
        Directory.CreateDirectory(folder);
        var rawTitle = item.Title?.Trim();
        if (rawTitle == null || DownloadItem.IsPlaceholderTitle(rawTitle) ||
            string.Equals(rawTitle, "Unknown", StringComparison.OrdinalIgnoreCase))
        {
            rawTitle = "Stream";
        }
        var title = DownloadService.SanitizeFolderName(rawTitle);
        if (title.Length > MaxStreamlinkTitleLength)
            title = title[..MaxStreamlinkTitleLength].TrimEnd();
        if (string.IsNullOrWhiteSpace(title))
            title = "Stream";

        // An earlier recording of this download stays
        var target = Path.Combine(folder, $"{title} [{item.QueueId:N}].ts");
        for (var n = 2; File.Exists(target) || File.Exists(target + ".part"); n++)
            target = Path.Combine(folder, $"{title} [{item.QueueId:N}] ({n}).ts");
        var partial = target + ".part";
        if (writing != null)
            await writing(target);
        using var process = Process.Start(StreamlinkCommand(item.Url, proxy)) ?? throw new IOException("Streamlink did not start");
        using var killOnCancel = ct.Register(() => TryKill(process));
        // Ending the recording keeps what it wrote, as when the stream ends
        using var killOnEnd = end.Register(() => TryKill(process));

        var stderrLines = new List<string>();
        Task? stderrTask = null;
        try
        {
            stderrTask = Task.Run(async () =>
            {
                try
                {
                    while (await process.StandardError.ReadLineAsync() is { } line)
                    {
                        if (string.IsNullOrWhiteSpace(line))
                            continue;
                        terminal?.AppendLine(line);
                        lock (stderrLines)
                        {
                            if (stderrLines.Count < MaxCapturedStderrLines)
                                stderrLines.Add(line);
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
                {
                    // Stream closed on process termination.
                }
            });

            // Unbuffered: what was received is in the file at once, also when the app ends unexpectedly
            await using (var file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.Read, bufferSize: 0, useAsync: true))
            {
                var buffer = new byte[81920];
                var timer = Stopwatch.StartNew();
                long previous = 0;
                int count;
                while ((count = await process.StandardOutput.BaseStream.ReadAsync(buffer, ct)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, count), ct);
                    if (timer.ElapsedMilliseconds < 500) continue;
                    item.DownloadedBytes = file.Position;
                    item.DownloadSpeedBytesPerSecond = (file.Position - previous) / timer.Elapsed.TotalSeconds;
                    item.ProgressInfo = ExternalDownloaderDetector.ReceivedText(file.Position);
                    previous = file.Position;
                    timer.Restart();
                }
            }

            await process.WaitForExitAsync(ct);
            await stderrTask;
            // Pausing, cancelling and quitting end the process, which can look like the end of the stream (exit 0)
            ct.ThrowIfCancellationRequested();
            if ((process.ExitCode != 0 && !end.IsCancellationRequested) || new FileInfo(partial).Length == 0)
            {
                string[] errors;
                lock (stderrLines)
                {
                    errors = stderrLines.Count > 0
                        ? [.. stderrLines, $"Streamlink returned no usable stream (exit {process.ExitCode})"]
                        : [$"Streamlink returned no usable stream (exit {process.ExitCode})"];
                }
                logger?.LogWarning("Streamlink failed (exit {ExitCode}): {Details}", process.ExitCode, string.Join(" | ", errors));
                return new(false, errors, null!);
            }

            File.Move(partial, target);
            return new(true, [], target);
        }
        finally
        {
            TryKill(process);
            if (stderrTask != null)
            {
                try { await stderrTask.WaitAsync(TimeSpan.FromSeconds(2)); }
                catch { }
            }
            DeleteIfEmpty(partial);
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // Already exited or inaccessible.
        }
    }

    private static void DeleteIfEmpty(string path)
    {
        try
        {
            if (new FileInfo(path) is { Exists: true, Length: 0 } file)
                file.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup of an empty file.
        }
    }
}
