using System;
using System.IO;
using MakeItOffline.Avalonia.Models;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The profile's --write-playlist-metafiles: the description, details and thumbnail of a channel or playlist itself.
/// yt-dlp writes them only while it reads the list, which Jo3ba does in a check, so the check's command writes them:
/// those of the three that Settings save with each video, into the folder of the list's videos.
/// </summary>
internal sealed record PlaylistFiles(string Folder, bool InfoJson, bool Description, bool Thumbnail)
{
    /// <summary>Null when Settings save none of the three.</summary>
    public static PlaylistFiles? For(string folder, DownloadSettings? settings)
    {
        var files = new PlaylistFiles(folder, settings?.WriteInfoJson ?? true, settings?.WriteDescription ?? true, settings?.WriteThumbnail ?? true);
        return files.InfoJson || files.Description || files.Thumbnail ? files : null;
    }

    public void ApplyTo(OptionSet options)
    {
        // Reading a list as JSON writes nothing without --no-simulate; --skip-download keeps the videos out
        options.AddCustomOption("--no-simulate", true);
        options.SkipDownload = true;
        options.AddCustomOption("--write-playlist-metafiles", true);
        if (InfoJson)
            options.WriteInfoJson = true;
        if (Description)
            options.WriteDescription = true;
        if (Thumbnail)
            options.WriteThumbnail = true;
        options.Output = Path.Combine(Folder, "%(title)s [%(id)s].%(ext)s");
    }
}
