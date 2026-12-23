using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>The description in the files saved with a video: its .description file, else its .info.json (LI34).</summary>
internal static class SavedDescription
{
    /// <summary>The description; null when no file has one, or it cannot be read.</summary>
    internal static async Task<string?> ReadAsync(Video video, ILoggerService logger, CancellationToken cancellationToken = default)
    {
        var path = FileOf(video);
        try
        {
            if (path != null)
                return await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);

            path = VideoComments.FindInfoFile(video) ?? (string.IsNullOrEmpty(video.FilePath) ? null : CompanionFilePlacer.FindInfoJson(video.FilePath));
            return path != null && await VideoComments.ReadInfoFileAsync(path, cancellationToken).ConfigureAwait(false) is { } json
                ? FileScannerService.ParseDetails(json)?.Description
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning("Could not read the description in {Path}: {Error}", path ?? "(none)", ex.Message);
            return null;
        }
    }

    /// <summary>The .description file: a recorded one, the one next to the video, or the one in its <c>.data</c> sub-folder.</summary>
    internal static string? FileOf(Video video)
    {
        if (SeparateFiles.OnDisk(video).FirstOrDefault(f => CompanionFilePlacer.KindOf(f) == CompanionFilePlacer.Kind.Description) is { } recorded)
            return recorded;
        if (string.IsNullOrEmpty(video.FilePath))
            return null;
        var folder = Path.GetDirectoryName(video.FilePath) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(video.FilePath) + ".description";
        return new[] { Path.Combine(folder, name), Path.Combine(folder, CompanionFilePlacer.DataFolder, name) }.FirstOrDefault(File.Exists);
    }
}
