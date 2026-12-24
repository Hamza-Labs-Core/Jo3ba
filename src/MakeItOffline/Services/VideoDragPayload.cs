using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>What dragging videos into another app gives it, as chosen in Settings → General (Tartube's Drag tab).</summary>
public sealed record VideoDragOptions(bool FilePath, bool Url, bool Name, bool ThumbnailPath, bool Separator, bool Messages = false)
{
    /// <summary>Only the files and their paths, as a new installation has it.</summary>
    public static VideoDragOptions Default { get; } = new(true, false, false, false, false);

    public static VideoDragOptions From(AppSettings? settings) => settings == null
        ? Default
        : new(settings.DragVideoFilePath, settings.DragVideoUrl, settings.DragVideoName, settings.DragThumbnailPath, settings.DragSeparator, settings.DragVideoMessages);
}

/// <summary>
/// What videos dragged out of the Library carry: their files, which a file manager copies and a player opens, and text
/// with a line for each chosen detail, which a text box or a browser takes (LI33). Files that are not on disk are left
/// out of the files but keep their path in the text.
/// </summary>
public sealed record VideoDragPayload(string Text, IReadOnlyList<string> Files)
{
    /// <summary>The line put before each video's text when <see cref="VideoDragOptions.Separator"/> is on.</summary>
    public const string SeparatorLine = "----------";

    public bool IsEmpty => Text.Length == 0 && Files.Count == 0;

    public static VideoDragPayload Build(IEnumerable<Video> videos, VideoDragOptions options, Func<string, bool>? fileExists = null)
    {
        fileExists ??= File.Exists;
        var text = new StringBuilder();
        var files = new List<string>();
        foreach (var video in videos)
        {
            var lines = new List<string>();
            if (options.FilePath && !string.IsNullOrWhiteSpace(video.FilePath))
            {
                lines.Add(video.FilePath);
                if (fileExists(video.FilePath) && !files.Contains(video.FilePath, StringComparer.Ordinal))
                    files.Add(video.FilePath);
            }

            if (options.Url && !string.IsNullOrWhiteSpace(video.Url))
                lines.Add(video.Url);
            if (options.Name && !string.IsNullOrWhiteSpace(video.Title))
                lines.Add(video.Title);
            if (options.ThumbnailPath && !string.IsNullOrWhiteSpace(video.ThumbnailFilePath))
                lines.Add(video.ThumbnailFilePath);
            if (options.Messages && video.ErrorsAndWarningsText is { } messages)
                lines.Add(messages);

            if (lines.Count == 0)
                continue;

            if (options.Separator)
                lines.Insert(0, SeparatorLine);
            foreach (var line in lines)
            {
                if (text.Length > 0)
                    text.Append(Environment.NewLine);
                text.Append(line);
            }
        }

        return new VideoDragPayload(text.ToString(), files);
    }
}
