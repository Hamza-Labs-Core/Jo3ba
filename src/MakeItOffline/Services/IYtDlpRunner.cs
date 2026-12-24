using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Abstraction over YoutubeDLSharp's <see cref="YoutubeDL"/> runner so download workflows
/// can be verified deterministically in unit tests without spawning external yt-dlp processes.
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
    // YoutubeDLSharp reads the details itself, with the default settings
    static YoutubeDlRunner() => Newtonsoft.Json.JsonConvert.DefaultSettings = () => VideoDataJson.Settings;

    private readonly YoutubeDL _ytdl = new(maxProcesses);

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

    public async Task<RunResult<VideoData>> RunVideoDataFetchAsync(
        string url,
        OptionSet? overrideOptions = null,
        CancellationToken ct = default)
    {
        var log = new DownloaderLog(settings);
        log.Start(true, overrideOptions, url);
        if (DownloaderChoice.IsFiltered(YoutubeDLPath, settings))
        {
            var fetched = await FetchWithYoutubeDlAsync(url, overrideOptions, ct).ConfigureAwait(false);
            log.Finish(fetched.Success, fetched.ErrorOutput, fetched.Data);
            return HideProxyLogin(fetched);
        }

        var result = await _ytdl.RunVideoDataFetch(url, ct: ct, overrideOptions: overrideOptions?.Escaped()).ConfigureAwait(false);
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

        var result = await _ytdl.RunVideoDownload(
            url,
            format: FormatFor(overrideOptions)!,
            progress: log.Track(progress),
            output: log.Observe(output),
            ct: ct,
            overrideOptions: overrideOptions?.Escaped()).ConfigureAwait(false);
        log.Finish(result.Success, result.ErrorOutput);
        return HideProxyLogin(result);
    }

    /// <summary>An error can name the proxy with its password; it is shown, logged and saved with the source.</summary>
    private static RunResult<T> HideProxyLogin<T>(RunResult<T> result) =>
        new(result.Success, result.ErrorOutput?.Select(Models.ProxyList.RedactAll).ToArray()!, result.Data);

    /// <summary>A download whose options have no format is sent none, so that the downloader's own choice applies.</summary>
    private static string? FormatFor(OptionSet? options) =>
        options is { Format: null, SkipDownload: not true } ? null : "bestvideo+bestaudio/best";

    // ===== youtube-dl and its forks: YoutubeDLSharp's own calls add options only yt-dlp has =====

    private async Task<RunResult<VideoData>> FetchWithYoutubeDlAsync(string url, OptionSet? overrideOptions, CancellationToken ct)
    {
        var defaults = YoutubeDlDefaults();
        defaults.DumpSingleJson = true;
        defaults.FlatPlaylist = true;
        using var prepared = Prepare(defaults, overrideOptions, null);
        var run = await _ytdl.RunWithOptions([url], prepared.Options, ct).ConfigureAwait(false);
        return new RunResult<VideoData>(run.Success, run.ErrorOutput, YoutubeDlOptions.ReadVideoData(run.Data)!);
    }

    private async Task<RunResult<string>> DownloadWithYoutubeDlAsync(
        string url, IProgress<DownloadProgress>? progress, IProgress<string>? output, OptionSet? overrideOptions, CancellationToken ct)
    {
        var defaults = YoutubeDlDefaults();
        defaults.Format = FormatFor(overrideOptions);
        using var prepared = Prepare(defaults, overrideOptions, output);
        var run = await _ytdl.RunWithOptions(url, prepared.Options, ct, progress, output).ConfigureAwait(false);
        // The library's own result has no spaces left in the path; the download reads the path from the output lines
        return new RunResult<string>(run.Success, run.ErrorOutput, string.Empty);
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
