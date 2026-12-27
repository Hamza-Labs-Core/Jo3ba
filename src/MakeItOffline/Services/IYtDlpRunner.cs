using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Runs yt-dlp or a fork, behind an interface so that download workflows can be verified deterministically in unit tests without spawning external yt-dlp processes.
/// </summary>
internal interface IYtDlpRunner
{
    string YoutubeDLPath { get; set; }
    string FFmpegPath { get; set; }
    string OutputFolder { get; set; }
    string OutputFileTemplate { get; set; }

    Task<RunResult<VideoData>> RunVideoDataFetchAsync(
        string url,
        OptionSet? overrideOptions = null,
        CancellationToken ct = default);

    /// <summary>Reads a list, and gives what yt-dlp says meanwhile, such as the page it asks for. A fork may say nothing.</summary>
    Task<RunResult<VideoData>> RunListFetchAsync(string url, OptionSet? overrideOptions, Action<string> steps, CancellationToken ct) =>
        RunVideoDataFetchAsync(url, overrideOptions, ct);

    Task<RunResult<string>> RunVideoDownloadAsync(
        string url,
        IProgress<DownloadProgress>? progress = null,
        IProgress<string>? output = null,
        CancellationToken ct = default,
        OptionSet? overrideOptions = null);
}

/// <param name="settings">The settings.</param>
/// <param name="maxProcesses">How many runs at once; more wait for one to end.</param>
internal sealed class YoutubeDlRunner(Models.AppSettings settings, byte maxProcesses = 4) : IYtDlpRunner
{
    private readonly Defaults _ytdl = new();
    private readonly SemaphoreSlim _places = new(maxProcesses);

    public string YoutubeDLPath
    {
        get => _ytdl.YoutubeDLPath;
        set => _ytdl.YoutubeDLPath = value;
    }

    public string FFmpegPath
    {
        get => _ytdl.FFmpegPath;
        set => _ytdl.FFmpegPath = value;
    }

    public string OutputFolder
    {
        get => _ytdl.OutputFolder;
        set => _ytdl.OutputFolder = value;
    }

    public string OutputFileTemplate
    {
        get => _ytdl.OutputFileTemplate;
        set => _ytdl.OutputFileTemplate = value;
    }

    public Task<RunResult<VideoData>> RunVideoDataFetchAsync(
        string url,
        OptionSet? overrideOptions = null,
        CancellationToken ct = default) => FetchAsync(url, overrideOptions, null, ct);

    public Task<RunResult<VideoData>> RunListFetchAsync(string url, OptionSet? overrideOptions, Action<string> steps, CancellationToken ct) =>
        FetchAsync(url, overrideOptions, steps, ct);

    private async Task<RunResult<VideoData>> FetchAsync(string url, OptionSet? overrideOptions, Action<string>? steps, CancellationToken ct)
    {
        var log = new DownloaderLog(settings);
        log.Start(true, overrideOptions, url);
        if (DownloaderChoice.IsFiltered(YoutubeDLPath, settings))
        {
            var fetched = await FetchWithYoutubeDlAsync(url, overrideOptions, ct).ConfigureAwait(false);
            log.Finish(fetched.Success, fetched.ErrorOutput, fetched.Data);
            return HideProxyLogin(fetched);
        }

        var options = _ytdl.Options();
        options.DumpSingleJson = true;
        options.FlatPlaylist = true;
        options.WriteComments = false;
        // The details are the last line then, after what it says on the way
        if (steps != null)
            options.AddCustomOption("--no-quiet", true);
        VideoData? data = null;
        var unread = new List<string>();
        var (success, errors) = await RunAsync(url, With(options, overrideOptions), line =>
        {
            if (steps != null && line.StartsWith('['))
            {
                steps(line);
                return;
            }

            try
            {
                data = Newtonsoft.Json.JsonConvert.DeserializeObject<VideoData>(line, VideoDataJson.Settings) ?? data;
            }
            catch (Newtonsoft.Json.JsonException)
            {
                // Not the details, but it may say why there are none
                unread.Add(line);
            }
        }, null, ct).ConfigureAwait(false);
        var result = new RunResult<VideoData>(success, [.. errors, .. unread], data!);
        log.Finish(result.Success, result.ErrorOutput, result.Data);
        return HideProxyLogin(result);
    }

    public async Task<RunResult<string>> RunVideoDownloadAsync(
        string url,
        IProgress<DownloadProgress>? progress = null,
        IProgress<string>? output = null,
        CancellationToken ct = default,
        OptionSet? overrideOptions = null)
    {
        var log = new DownloaderLog(settings);
        log.Start(false, overrideOptions, url);
        if (DownloaderChoice.IsFiltered(YoutubeDLPath, settings))
        {
            var downloaded = await DownloadWithYoutubeDlAsync(url, log.Track(progress), log.Observe(output), overrideOptions, ct).ConfigureAwait(false);
            log.Finish(downloaded.Success, downloaded.ErrorOutput);
            return HideProxyLogin(downloaded);
        }

        var options = _ytdl.Options();
        options.Format = FormatFor(overrideOptions)!;
        options.MergeOutputFormat = DownloadMergeFormat.Unspecified;
        options.RecodeVideo = VideoRecodeFormat.None;
        var file = string.Empty;
        var (success, errors) = await DownloadAsync(url, With(options, overrideOptions), log.Track(progress), log.Observe(output), line =>
        {
            if (line.StartsWith(FileLine, StringComparison.Ordinal))
                file = line[FileLine.Length..].Trim('"');
        }, ct).ConfigureAwait(false);
        var result = new RunResult<string>(success, errors, file);
        log.Finish(result.Success, result.ErrorOutput);
        return HideProxyLogin(result);
    }

    /// <summary>An error can name the proxy with its password; it is shown, logged and saved with the source.</summary>
    private static RunResult<T> HideProxyLogin<T>(RunResult<T> result) =>
        new(result.Success, result.ErrorOutput?.Select(Models.ProxyList.RedactAll).ToArray()!, result.Data);

    /// <summary>A download whose options have no format is sent none, so that the downloader's own choice applies.</summary>
    private static string? FormatFor(OptionSet? options) =>
        options is { Format: null, SkipDownload: not true } ? null : "bestvideo+bestaudio/best";

    /// <summary>How the line that names the finished file begins, see <c>--print</c> in YoutubeDLSharp's options.</summary>
    private const string FileLine = "outfile: ";

    private static OptionSet With(OptionSet options, OptionSet? overrideOptions) =>
        overrideOptions == null ? options : options.OverrideOptions(overrideOptions.Escaped());

    private static string CommandLine(string url, OptionSet options) => $"{options} -- \"{url}\"";

    private Task<(bool Success, string[] Errors)> DownloadAsync(string url, OptionSet options, IProgress<DownloadProgress>? progress,
        IProgress<string>? output, Action<string>? read, CancellationToken ct)
    {
        output?.Report($"Arguments: {CommandLine(url, options)}\n");
        var steps = progress == null ? null : new YtDlpProcess.ProgressReader(progress);
        return RunAsync(url, options, line =>
        {
            steps?.Read(line);
            read?.Invoke(line);
            output?.Report(line);
        }, progress, ct);
    }

    /// <summary>One run, once there is a place for it.</summary>
    private async Task<(bool Success, string[] Errors)> RunAsync(string url, OptionSet options, Action<string> output,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        await _places.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var errors = new List<string>();
            progress?.Report(new DownloadProgress(DownloadState.PreProcessing));
            var exitCode = await YtDlpProcess.RunAsync(YoutubeDLPath, CommandLine(url, options), output, line =>
            {
                errors.Add(line);
                progress?.Report(new DownloadProgress(DownloadState.Error, data: line));
            }, ct).ConfigureAwait(false);
            return (exitCode == 0, [.. errors]);
        }
        finally
        {
            _places.Release();
        }
    }

    /// <summary>The paths, and the options YoutubeDLSharp gives every run of yt-dlp.</summary>
    private sealed class Defaults : YoutubeDL
    {
        public OptionSet Options() => GetDownloadOptions();
    }

    // ===== youtube-dl and its forks: these options are only for yt-dlp =====

    private async Task<RunResult<VideoData>> FetchWithYoutubeDlAsync(string url, OptionSet? overrideOptions, CancellationToken ct)
    {
        var defaults = YoutubeDlDefaults();
        defaults.DumpSingleJson = true;
        defaults.FlatPlaylist = true;
        using var prepared = Prepare(defaults, overrideOptions, null);
        var lines = new List<string>();
        var (success, errors) = await RunAsync(url, prepared.Options, lines.Add, null, ct).ConfigureAwait(false);
        return new RunResult<VideoData>(success, errors, YoutubeDlOptions.ReadVideoData(lines)!);
    }

    private async Task<RunResult<string>> DownloadWithYoutubeDlAsync(
        string url, IProgress<DownloadProgress>? progress, IProgress<string>? output, OptionSet? overrideOptions, CancellationToken ct)
    {
        var defaults = YoutubeDlDefaults();
        defaults.Format = FormatFor(overrideOptions);
        using var prepared = Prepare(defaults, overrideOptions, output);
        var (success, errors) = await DownloadAsync(url, prepared.Options, progress, output, null, ct).ConfigureAwait(false);
        // It has no line that names only the file; the download reads the path from the other lines
        return new RunResult<string>(success, errors, string.Empty);
    }

    private OptionSet YoutubeDlDefaults()
    {
        var options = new OptionSet
        {
            IgnoreErrors = true,
            IgnoreConfig = true,
            NoPlaylist = true,
            Newline = true,
            Output = System.IO.Path.Combine(OutputFolder ?? string.Empty, OutputFileTemplate),
            // youtube-dl works without FFmpeg when it is given a place where there is none
            FfmpegLocation = FfmpegSplitMediaTool.ResolveExecutable(FFmpegPath, "ffmpeg")
        };
        options.AddCustomOption("--encoding", "utf-8");
        return options;
    }

    private YoutubeDlOptions Prepare(OptionSet defaults, OptionSet? overrideOptions, IProgress<string>? output)
    {
        var prepared = YoutubeDlOptions.Prepare(overrideOptions == null ? defaults : defaults.OverrideOptions(overrideOptions));
        if (prepared.LeftOut.Count > 0)
        {
            var name = DownloaderChoice.Name(YoutubeDLPath);
            var leftOut = string.Join(", ", prepared.LeftOut);
            LoggerService.ForContext<YoutubeDlRunner>().LogWarning("Left out, {Downloader} does not have them: {Options}", name, leftOut);
            output?.Report($"Left out, {name} does not have them: {leftOut}");
        }

        return prepared;
    }
}
