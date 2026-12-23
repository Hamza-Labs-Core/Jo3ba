using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using YoutubeDLSharp;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Recordings that receive nothing any more (Settings → Subscriptions → "End a recording after", Tartube's
/// livestream_dl_timeout): they are ended and saved like one whose stream ended.
/// </summary>
public partial class DownloadService
{
    /// <summary>Joins the picture and sound of an ended recording, which yt-dlp writes to files of their own.</summary>
    internal ISplitMediaTool RecordingJoiner { get; init; } = new FfmpegSplitMediaTool();

    /// <summary>
    /// Runs a recording and ends it when it receives nothing for the set time. The time starts with the first data: a
    /// stream that has not started is waited for as long as it takes. Joining and repairing the file is never stopped.
    /// </summary>
    /// <param name="item">The recording; other downloads just run.</param>
    /// <param name="terminal">Told why the recording was ended.</param>
    /// <param name="run">The run; its token is cancelled to end it.</param>
    /// <param name="cancellationToken">The user stops or cancels the recording.</param>
    private async Task<RunResult<string>> RunRecordingAsync(DownloadItem item, TerminalInstance terminal,
        Func<CancellationToken, Task<RunResult<string>>> run, CancellationToken cancellationToken)
    {
        if (!item.IsLiveRecording)
            return await run(cancellationToken);

        var minutes = _settings.Livestreams?.InactivityMinutes ?? LivestreamSettings.DefaultInactivityMinutes;
        var limit = TimeSpan.FromMinutes(Math.Clamp(minutes, LivestreamSettings.MinInactivityMinutes, TimeSpan.FromDays(1).TotalMinutes));
        var interval = StallCheckInterval < limit / 10 ? StallCheckInterval : limit / 10;
        item.RecordingTimedOut = false;
        item.IsRecordingProcessed = false;

        using var ended = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var gate = new object();
        var seen = (item.DownloadedBytes, item.RecordedDuration);
        DateTimeOffset? lastData = null;
        var timedOut = false;
        await using var timer = Time.CreateTimer(_ =>
        {
            lock (gate)
            {
                if (timedOut || ended.IsCancellationRequested)
                    return;
                var now = Time.GetUtcNow();
                var current = (item.DownloadedBytes, item.RecordedDuration);
                if (current != seen || (item.IsRecordingProcessed && lastData != null))
                {
                    seen = current;
                    lastData = now;
                    return;
                }

                if (lastData is not { } last || now - last < limit)
                    return;
                timedOut = true;
            }

            _logger.LogInformation("Recording received nothing for {Minutes} minutes and is ended: Url={Url}, Recorded={Recorded}, Bytes={Bytes}",
                limit.TotalMinutes, item.Url, item.RecordedDuration, item.DownloadedBytes);
            terminal.AppendLine($"Nothing was received for {limit.TotalMinutes:0.#} minutes. Ending the recording; what was recorded is saved.");
            try
            {
                ended.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }, null, interval, interval);

        RunResult<string> result;
        try
        {
            result = await run(ended.Token);
        }
        catch (OperationCanceledException) when (HasTimedOut())
        {
            result = new RunResult<string>(false, [], null!);
        }

        if (HasTimedOut() && !result.Success)
        {
            // From here on like Stop recording, which keeps what was written
            item.RecordingTimedOut = true;
            item.StopRecordingRequested = true;
        }

        return result;

        bool HasTimedOut()
        {
            lock (gate)
                return timedOut && !cancellationToken.IsCancellationRequested;
        }
    }

    /// <summary>
    /// The picture and the sound of a recording as one file, or null when it was written as one file or cannot be joined.
    /// </summary>
    private async Task<string?> JoinRecordingAsync(IReadOnlyList<string> written)
    {
        if (written.Count < 2)
            return null;

        string? picture = null, sound = null;
        foreach (var file in written.OrderByDescending(f => new FileInfo(f).Length))
        {
            var streams = await RecordingJoiner.ProbeAsync(file, _settings.FFmpegPath);
            if (streams is { IsVideoOnly: true })
                picture ??= file;
            else if (streams is { IsAudioOnly: true })
                sound ??= file;
        }

        if (picture == null || sound == null)
        {
            _logger.LogWarning("The {Count} files of the recording cannot be joined; the largest is kept", written.Count);
            return null;
        }

        var name = Path.GetFileName(picture);
        name = SingleFormatName().Replace(name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) ? name[..^".part".Length] : name, string.Empty);
        var folder = Path.GetDirectoryName(picture)!;
        // Matroska takes every codec a stream can have
        var target = Path.Combine(folder, name + ".mkv");
        for (var n = 2; File.Exists(target); n++)
            target = Path.Combine(folder, $"{name} ({n}).mkv");

        var joined = await RecordingJoiner.MuxAsync(picture, sound, target, _settings.FFmpegPath);
        if (joined.Success && File.Exists(target) && new FileInfo(target).Length > 0)
        {
            File.Delete(picture);
            File.Delete(sound);
            return target;
        }

        _logger.LogWarning("The picture and sound of the recording could not be joined; the picture is kept: {Error}", joined.ErrorMessage ?? string.Empty);
        File.Delete(target);
        return null;
    }

    [GeneratedRegex(@"\.f[\w-]+\.\w+$|\.\w+$")]
    private static partial Regex SingleFormatName();
}
