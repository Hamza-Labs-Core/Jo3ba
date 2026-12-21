using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Data;

/// <summary>
/// Records the files that go with a video (thumbnail, info file, subtitles) in the library.
/// </summary>
internal static class CompanionFiles
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".webp", ".gif" };

    private static readonly HashSet<string> SubtitleExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".vtt", ".srt", ".ass", ".ssa", ".lrc", ".ttml", ".srv1", ".srv2", ".srv3", ".json3" };

    /// <summary>
    /// Records a video's thumbnail, info file and subtitles: each subtitle file not recorded yet, with its language
    /// from its name ("Talk.en.vtt" is English). The thumbnail and info file are recorded when none is (or the
    /// recorded one is gone), or always with <paramref name="replace"/>, as a metadata refresh does.
    /// </summary>
    public static void Record(Video video, IEnumerable<string> files, bool replace)
    {
        var name = string.IsNullOrEmpty(video.FilePath) ? null : Path.GetFileNameWithoutExtension(video.FilePath);
        foreach (var file in files)
        {
            var fileName = Path.GetFileName(file);
            var extension = Path.GetExtension(file);
            if (ImageExtensions.Contains(extension))
            {
                if (replace || string.IsNullOrEmpty(video.ThumbnailFilePath) || !File.Exists(video.ThumbnailFilePath))
                    video.ThumbnailFilePath = file;
            }
            else if (fileName.EndsWith(".info.json", StringComparison.OrdinalIgnoreCase))
            {
                if (replace || string.IsNullOrEmpty(video.InfoJsonPath) || !File.Exists(video.InfoJsonPath))
                    video.InfoJsonPath = file;
            }
            else if (SubtitleExtensions.Contains(extension) &&
                     !video.SubtitleFiles.Any(s => string.Equals(s.FilePath, file, StringComparison.OrdinalIgnoreCase)))
            {
                var stem = Path.GetFileNameWithoutExtension(fileName);
                var language = name != null && stem.Length > name.Length + 1 &&
                               stem.StartsWith(name + ".", StringComparison.OrdinalIgnoreCase)
                    ? stem[(name.Length + 1)..]
                    : "und";
                video.SubtitleFiles.Add(new SubtitleFile
                {
                    LanguageCode = LanguageFiles.SubtitleTag(language),
                    Format = extension.TrimStart('.').ToLowerInvariant(),
                    FilePath = file,
                    FileSizeBytes = File.Exists(file) ? new FileInfo(file).Length : 0,
                    Source = "Downloaded",
                    DownloadedAt = DateTime.UtcNow
                });
            }
        }
    }
}
