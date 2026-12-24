using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// What an option set asks for after a conversion (Tartube's <c>delete_original_flag</c> and <c>rename_both_flag</c>):
/// the original is deleted, the library has the new file and the files that go with the video get its name, and the
/// thumbnail gets the new file's name. A file that another library video uses stays as it is.
/// </summary>
public sealed class ConvertedOriginals(IDbContextFactory<MakeItOfflineDbContext> contextFactory, IFileTrash trash, ILoggerService logger,
    Func<string?>? downloadFolder = null)
{
    private readonly LibraryVideoRemover _videos = new(contextFactory, trash, logger, downloadFolder);
    private readonly LibraryRename _rename = new(contextFactory, logger);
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
            var usedByOthers = await _videos.UsedByOthersAsync(video.Id);
            if (IsUsed(input, usedByOthers))
            {
                problems.Add(Loc.F("ConvertVideoDialog.OriginalKept", Path.GetFileName(input), Loc.T("ConvertVideoDialog.UsedByAnotherVideo")));
                return;
            }

            // The library first: it never points to a file that is gone
            var problem = source == FFmpegSource.Thumbnail
                ? await SetThumbnailAsync(video, output)
                : await SetFileAsync(video, output);
            if (problem != null)
            {
                problems.Add(Loc.F("ConvertVideoDialog.OriginalKept", Path.GetFileName(input), problem));
                return;
            }

            // Before the original goes: they are found by its name
            if (source == FFmpegSource.Video)
                await RenameCompanionsAsync(video, input, usedByOthers, problems);

            var outcome = trash.Delete(input);
            logger.LogInformation("Original deleted after the conversion: {Input} ({Outcome}), now {Output}", input, outcome, output);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            problems.Add(Loc.F("ConvertVideoDialog.OriginalKept", Path.GetFileName(input), ex.Message));
        }
    }

    private static bool IsExpected(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or DbUpdateException or DbException;

    private bool IsUsed(string file, IReadOnlyList<string> usedByOthers)
    {
        var full = LibraryVideoRemover.FullPath(file, downloadFolder?.Invoke());
        return usedByOthers.Any(used => AppPaths.SameStoredPath(used, full));
    }

    /// <summary>Subtitles, info file and thumbnail named after the original belong to the new file by its name.</summary>
    private async Task RenameCompanionsAsync(Video video, string input, IReadOnlyList<string> usedByOthers, List<string> problems)
    {
        try
        {
            var (saved, taken) = await _rename.RenameCompanionsAsync(video.Id, input, usedByOthers);
            video.ThumbnailFilePath = saved.ThumbnailFilePath;
            video.InfoJsonPath = saved.InfoJsonPath;
            problems.AddRange(taken.Select(file =>
                Loc.F("ConvertVideoDialog.CompanionsNotRenamed", Path.GetFileName(file), Loc.T("ConvertVideoDialog.NameTaken"))));
        }
        catch (Exception ex) when (IsExpected(ex) || ex is RenameRefusedException)
        {
            problems.Add(Loc.F("ConvertVideoDialog.CompanionsNotRenamed", Path.GetFileNameWithoutExtension(input) + ".*", ex.Message));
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
            if (IsUsed(thumbnail, await _videos.UsedByOthersAsync(video.Id)))
            {
                problems.Add(Loc.F("ConvertVideoDialog.ThumbnailNotRenamed", Path.GetFileName(thumbnail),
                    Loc.T("ConvertVideoDialog.UsedByAnotherVideo")));
                return;
            }

            File.Move(thumbnail, renamed);
            string? problem;
            try
            {
                problem = await SetThumbnailAsync(video, renamed);
            }
            catch
            {
                File.Move(renamed, thumbnail);
                throw;
            }

            if (problem != null)
            {
                File.Move(renamed, thumbnail);
                problems.Add(Loc.F("ConvertVideoDialog.ThumbnailNotRenamed", Path.GetFileName(thumbnail), problem));
                return;
            }

            logger.LogInformation("Thumbnail renamed with the converted file: {Old} to {New}", thumbnail, renamed);
        }
        catch (Exception ex) when (IsExpected(ex))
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
