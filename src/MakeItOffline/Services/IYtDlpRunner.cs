using System;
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
        log.Start(true, overrideOptions);
        var result = await _ytdl.RunVideoDataFetch(url, ct: ct, overrideOptions: overrideOptions?.Escaped()).ConfigureAwait(false);
        log.Finish(result.Success, result.ErrorOutput, result.Data);
        return result;
    }

    public async Task<RunResult<string>> RunVideoDownloadAsync(
        string url,
        IProgress<DownloadProgress>? progress = null,
        IProgress<string>? output = null,
        CancellationToken ct = default,
        OptionSet? overrideOptions = null)
    {
        var log = new DownloaderLog(settings);
        log.Start(false, overrideOptions);
        var result = await _ytdl.RunVideoDownload(
            url,
            progress: log.Track(progress),
            output: log.Observe(output),
            ct: ct,
            overrideOptions: overrideOptions?.Escaped()).ConfigureAwait(false);
        log.Finish(result.Success, result.ErrorOutput);
        return result;
    }
}
