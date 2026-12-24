namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// What Add Download picked for one download, on top of its profile: the Temporary folder (LI25), a format and
/// subtitle languages from the lists fetched before downloading (DL29) or a format string typed in (DL6), and a file
/// name of its own (DL60). Kept with the queued download across restarts.
/// </summary>
/// <param name="IsTemporary">Download into the Temporary folder, emptied when the app closes.</param>
/// <param name="FormatSelector">The yt-dlp <c>-f</c> for this download; null follows the profile or Settings.</param>
/// <param name="SubtitleLanguages">Subtitle languages to save, comma-separated; null follows the profile or Settings.</param>
/// <param name="AutoSubtitles">Whether a picked language is only auto-generated.</param>
/// <param name="FileName">The file name, without extension (see <see cref="Services.ChosenFileName"/>); null names the file with the file-name rules.</param>
/// <param name="CustomDownloadId">The custom download that queued it (<see cref="CustomDownload"/>): its mirror, waits and filters apply.</param>
/// <param name="IsRedownload">Download a library video again, in place of the copy it has.</param>
/// <param name="CheckOnly">Put the video in the library with its details, and download nothing (DL1).</param>
public sealed record DownloadChoices(
    bool IsTemporary = false,
    string? FormatSelector = null,
    string? SubtitleLanguages = null,
    bool AutoSubtitles = false,
    string? FileName = null,
    string? CustomDownloadId = null,
    bool IsRedownload = false,
    bool CheckOnly = false)
{
    /// <summary>The channel or playlist that adds no videos to the library, so the download is only saved to disk; not picked by the user.</summary>
    public UnlistedSource? Unlisted { get; init; }

    /// <summary>The library folder a video that is not in the library yet goes in; null puts it in none.</summary>
    public int? LibraryFolderId { get; init; }

    /// <summary>Nothing picked: the download follows its profile and Settings.</summary>
    public static readonly DownloadChoices None = new();

    public bool IsEmpty => !IsTemporary && string.IsNullOrWhiteSpace(FormatSelector) && string.IsNullOrWhiteSpace(SubtitleLanguages) &&
                           string.IsNullOrWhiteSpace(FileName) && string.IsNullOrWhiteSpace(CustomDownloadId) && !IsRedownload && !CheckOnly && LibraryFolderId == null && Unlisted == null;
}
