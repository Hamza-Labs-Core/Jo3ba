using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using MakeItOffline.Avalonia.Models;
using Serilog;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// One yt-dlp invocation. Write only known switches, stages and typed values to a separate local file.
/// Raw commands, output and metadata can include passwords, headers and signed media addresses.
/// </summary>
internal sealed class DownloaderLog(AppSettings settings, Action<string>? write = null)
{
    private static readonly Lazy<Serilog.Core.Logger> FileLog = new(() => new LoggerConfiguration()
        .WriteTo.File(Path.Combine(AppLog.Folder, "downloader-.log"),
            outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} {Message:lj}{NewLine}",
            rollingInterval: RollingInterval.Day, fileSizeLimitBytes: 10_485_760,
            rollOnFileSizeLimit: true, retainedFileCountLimit: 30)
        .CreateLogger());

    private static int _next;
    private readonly int _id = Interlocked.Increment(ref _next);
    private int _lastPercent = -1;

    public static void Close()
    {
        if (FileLog.IsValueCreated)
            FileLog.Value.Dispose();
    }

    private void Record(string category, string summary)
    {
        var line = $"#{_id} [{category}] {summary}";
        try
        {
            if (write != null)
                write(line);
            else
                FileLog.Value.Information("{Summary}", line);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            // A full disk or a closed log must never fail the download.
        }
    }

    public void Start(bool metadata, OptionSet? options)
    {
        if (settings.LogDownloaderCommands)
        {
            var command = metadata ? "yt-dlp --dump-single-json" : "yt-dlp";
            if (!string.IsNullOrEmpty(options?.Format)) command += " --format …";
            if (!string.IsNullOrEmpty(options?.Output)) command += " --output …";
            if (!string.IsNullOrEmpty(options?.Proxy)) command += " --proxy …";
            if (options?.WriteInfoJson == true) command += " --write-info-json";
            if (options?.WriteThumbnail == true) command += " --write-thumbnail";
            if (options?.WriteSubs == true) command += " --write-subs";
            Record("command summary", command + " …");
        }
        if (settings.LogDownloaderOutput)
            Record("output", metadata ? "Reading metadata" : "Starting download");
    }

    public void Finish(bool success, string[]? errors, VideoData? data = null)
    {
        if (settings.LogDownloaderMetadata && data != null)
            Record("metadata", JsonSerializer.Serialize(new
            {
                duration = data.Duration,
                formats = data.Formats?.Count(),
                entries = data.Entries?.Count()
            }));
        if (settings.LogDownloaderErrors && (!success || errors is { Length: > 0 }))
        {
            var warnings = errors?.Count(e => e?.StartsWith("WARNING:", StringComparison.OrdinalIgnoreCase) == true) ?? 0;
            if (warnings > 0)
                Record("warning", $"Warnings: {warnings}");
            if (!success)
                Record("error", DownloadService.ParseYtDlpError(errors).ToString());
        }
        if (settings.LogDownloaderOutput)
            Record("output", success ? "Completed" : "Failed");
    }

    public IProgress<DownloadProgress>? Track(IProgress<DownloadProgress>? next) =>
        !settings.LogDownloaderProgress ? next : new Forward<DownloadProgress>(next, p =>
        {
            var percent = (int)(p.Progress * 100);
            if (settings.LogDownloaderProgress && Interlocked.Exchange(ref _lastPercent, percent) != percent)
                Record("progress", $"{percent}%");
        });

    private static readonly string[] Stages = ["[download]", "[info]", "[youtube]", "[Merger]", "[ExtractAudio]", "[Metadata]", "[FixupM3u8]", "[SubtitlesConvertor]", "[EmbedThumbnail]"];

    public IProgress<string>? Observe(IProgress<string>? next) =>
        !settings.LogDownloaderOutput ? next : new Forward<string>(next, line =>
        {
            if (!settings.LogDownloaderOutput || string.IsNullOrEmpty(line))
                return;
            if (line.StartsWith("[download]", StringComparison.Ordinal) && line.Contains('%'))
                return;
            var stage = Array.Find(Stages, s => line.StartsWith(s, StringComparison.OrdinalIgnoreCase));
            if (stage != null)
                Record("output", stage);
        });

    private sealed class Forward<T>(IProgress<T>? next, Action<T> observe) : IProgress<T>
    {
        public void Report(T value)
        {
            next?.Report(value);
            observe(value);
        }
    }
}
