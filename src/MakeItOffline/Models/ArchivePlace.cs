using System.Text.Json.Serialization;

namespace MakeItOffline.Avalonia.Models;

/// <summary>Where yt-dlp's download archive is kept.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ArchivePlace>))]
public enum ArchivePlace
{
    /// <summary>One file for all downloads: <see cref="DownloadSettings.DownloadArchivePath"/>, or the one in the app data folder.</summary>
    OneFile,

    /// <summary>One <c>ytdl-archive.txt</c> beside the videos in each folder, as Tartube keeps it.</summary>
    BesideVideos
}
