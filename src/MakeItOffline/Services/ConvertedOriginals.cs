using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// What an option set asks for after a conversion (Tartube's <c>delete_original_flag</c> and <c>rename_both_flag</c>):
/// the original is deleted and the library has the new file, and the thumbnail gets the new file's name.
/// </summary>
public sealed class ConvertedOriginals(IDbContextFactory<MakeItOfflineDbContext> contextFactory, IFileTrash trash, ILoggerService logger)
{
    private readonly VideoPropertiesService _properties = new(contextFactory);

    /// <summary>
    /// Finishes one conversion of <paramref name="video"/>, whose file or thumbnail was <paramref name="input"/>.
    /// Returns what could not be done, in plain words; the new file stays in any case.
    /// </summary>
    public async Task<IReadOnlyList<string>> FinishAsync(Video video, string input, string output, FFmpegOptionSet options)
    {
        var problems = new List<string>();
        if (options.DeletesOriginal())
            await DeleteOriginalAsync(video, input, output, options.Source, problems);
        if (options is { RenameThumbnail: true, Source: FFmpegSource.Video })
            await RenameThumbnailAsync(video, input, output, problems);
        foreach (var problem in problems)
            logger.LogWarning("After converting VideoId={VideoId}: {Problem}", video.Id, problem);
        return problems;
    }

    private async Task DeleteOriginalAsync(Video video, string input, string output, FFmpegSource source, List<string> problems)
    {
        if (!File.Exists(output) || new FileInfo(output).Length == 0)
        {
            problems.Add(Loc.F("ConvertVideoDialog.OriginalKept", Path.GetFileName(input), Loc.F("VideoInfo.FileNotFound", output)));
            return;
        }

        try
        {
            // The library first: it never points to a file that is gone
            var problem = source == FFmpegSource.Thumbnail
                ? await SetThumbnailAsync(video, output)
                : await SetFileAsync(video, output);
            if (problem != null)
            {
                problems.Add(Loc.F("ConvertVideoDialog.OriginalKept", Path.GetFileName(input), problem));
                return;
            }

            var outcome = trash.Delete(input);
            logger.LogInformation("Original deleted after the conversion: {Input} ({Outcome}), now {Output}", input, outcome, output);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DbUpdateException)
        {
            problems.Add(Loc.F("ConvertVideoDialog.OriginalKept", Path.GetFileName(input), ex.Message));
        }
    }

    private async Task RenameThumbnailAsync(Video video, string input, string output, List<string> problems)
    {
        var stem = Path.GetFileNameWithoutExtension(output);
        if (video.ThumbnailFilePath is not { Length: > 0 } thumbnail || !File.Exists(thumbnail) ||
            string.Equals(Path.GetFileNameWithoutExtension(input), stem, StringComparison.Ordinal))
            return;

        var renamed = Path.Combine(Path.GetDirectoryName(thumbnail) ?? string.Empty, stem + Path.GetExtension(thumbnail));
        if (string.Equals(renamed, thumbnail, StringComparison.Ordinal))
            return;
        try
        {
            File.Move(thumbnail, renamed);
            if (await SetThumbnailAsync(video, renamed) is { } problem)
            {
                File.Move(renamed, thumbnail);
                problems.Add(Loc.F("ConvertVideoDialog.ThumbnailNotRenamed", Path.GetFileName(thumbnail), problem));
                return;
            }

            logger.LogInformation("Thumbnail renamed with the converted file: {Old} to {New}", thumbnail, renamed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DbUpdateException)
        {
            problems.Add(Loc.F("ConvertVideoDialog.ThumbnailNotRenamed", Path.GetFileName(thumbnail), ex.Message));
        }
    }

    private async Task<string?> SetFileAsync(Video video, string path)
    {
        var change = await _properties.SetFileAsync(video.Id, path);
        if (change.Video is not { } saved)
            return change.Problem;
        video.FilePath = saved.FilePath;
        video.FileSizeBytes = saved.FileSizeBytes;
        return null;
    }

    private async Task<string?> SetThumbnailAsync(Video video, string path)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        var saved = await context.Videos.FirstOrDefaultAsync(v => v.Id == video.Id);
        if (saved == null)
            return Loc.T("VideoInfo.VideoIsGone");
        saved.ThumbnailFilePath = path;
        await context.SaveChangesAsync();
        video.ThumbnailFilePath = path;
        return null;
    }
}
