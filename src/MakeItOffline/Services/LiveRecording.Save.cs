using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Saves what a recording wrote before it ended: picture and sound in one file, and nothing recorded lost.</summary>
public static partial class LiveRecording
{
    /// <summary>
    /// Saves an ended recording: its picture and sound joined, or, when it is one file or cannot be joined, the largest
    /// file (<see cref="KeepStoppedRecording"/>; the others stay as they are). Returns null when nothing was recorded.
    /// </summary>
    /// <param name="mpegts">Whether it was written as MPEG-TS; null looks at the file.</param>
    internal static async Task<string?> SaveAsync(IReadOnlyList<string> unfinishedFiles, bool? mpegts, ISplitMediaTool joiner,
        string? ffmpegPath, ILoggerService logger)
    {
        if (await JoinAsync(unfinishedFiles, joiner, ffmpegPath, logger) is { } joined)
            return joined;

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return KeepStoppedRecording(unfinishedFiles, mpegts);
            }
            catch (Exception ex) when (attempt < 10 && (ex is IOException or UnauthorizedAccessException))
            {
                // The program that was just stopped, or a virus scanner, can hold the file a moment longer
                logger.LogDebug("The recorded file is still in use (attempt {Attempt}): {Error}", attempt, ex.Message);
                await Task.Delay(300);
            }
        }
    }

    /// <summary>
    /// The picture and the sound of a recording, which yt-dlp writes to files of their own, as one file. Null when it
    /// was written as one file or cannot be joined; then nothing has changed.
    /// </summary>
    internal static async Task<string?> JoinAsync(IReadOnlyList<string> written, ISplitMediaTool joiner, string? ffmpegPath, ILoggerService logger)
    {
        if (written.Count < 2)
            return null;

        string? picture = null, sound = null;
        foreach (var file in written.OrderByDescending(f => new FileInfo(f).Length))
        {
            var streams = await joiner.ProbeAsync(file, ffmpegPath);
            if (streams is { IsVideoOnly: true })
                picture ??= file;
            else if (streams is { IsAudioOnly: true })
                sound ??= file;
        }

        if (picture == null || sound == null)
        {
            logger.LogWarning("The {Count} files of the recording cannot be joined; they are kept apart", written.Count);
            return null;
        }

        var name = SingleFormatName().Replace(WithoutPart(Path.GetFileName(picture)), string.Empty);
        var folder = Path.GetDirectoryName(picture)!;
        // Matroska takes every codec a stream can have
        var target = Path.Combine(folder, name + ".mkv");
        for (var n = 2; File.Exists(target); n++)
            target = Path.Combine(folder, $"{name} ({n}).mkv");

        var joined = await joiner.MuxAsync(picture, sound, target, ffmpegPath);
        if (joined.Success && File.Exists(target) && new FileInfo(target).Length > 0)
        {
            await DeleteAsync(picture);
            await DeleteAsync(sound);
            return target;
        }

        logger.LogWarning("The picture and sound of the recording could not be joined; both files are kept: {Error}", joined.ErrorMessage ?? string.Empty);
        await DeleteAsync(target);
        return null;

        // A virus scanner can hold a file for a moment after it was written
        async Task DeleteAsync(string file)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Delete(file);
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt == 5)
                    {
                        logger.LogWarning("Could not delete {File} after joining the recording: {Error}", file, ex.Message);
                        return;
                    }
                }

                await Task.Delay(200);
            }
        }
    }

    /// <summary>
    /// Renames what an earlier run of this recording left, because the next run writes to the same names and starts them
    /// anew: "Talk.f299.mp4.part" becomes "Talk (live recording).f299.mp4". Returns the new names, largest file first.
    /// </summary>
    internal static IReadOnlyList<string> SetEarlierAside(string partialFile)
    {
        var parts = LiveRecordingFiles.PartsOf(partialFile)
            .Select(f => new FileInfo(f))
            .Where(f => f.Length > 0)
            .OrderByDescending(f => f.Length)
            .Select(f => f.FullName)
            .ToList();
        var kept = new List<string>();
        foreach (var part in parts)
        {
            var name = WithoutPart(Path.GetFileName(part));
            if (IsMpegTs(part))
                name = Path.ChangeExtension(name, ".ts");
            var ending = SingleFormatName().Match(name).Value;
            var start = Path.Combine(Path.GetDirectoryName(part)!, name[..^ending.Length] + LiveRecordingFiles.Suffix);
            var target = start + ending;
            for (var n = 2; File.Exists(target); n++)
                target = $"{start} {n}{ending}";
            File.Move(part, target);
            kept.Add(target);
        }

        return kept;
    }

    private static string WithoutPart(string name) =>
        name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) ? name[..^".part".Length] : name;

    [GeneratedRegex(@"\.f[\w-]+\.\w+$|\.\w+$")]
    private static partial Regex SingleFormatName();
}
