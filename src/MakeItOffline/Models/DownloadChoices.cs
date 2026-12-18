namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// What Add Download picked for one download, on top of its profile: the Temporary folder (LI25), a format and
/// subtitle languages from the lists fetched before downloading (DL29). Kept with the queued download across restarts.
/// </summary>
/// <param name="IsTemporary">Download into the Temporary folder, emptied when the app closes.</param>
/// <param name="FormatSelector">The yt-dlp <c>-f</c> for this download; null follows the profile or Settings.</param>
/// <param name="SubtitleLanguages">Subtitle languages to save, comma-separated; null follows the profile or Settings.</param>
/// <param name="AutoSubtitles">Whether a picked language is only auto-generated.</param>
public sealed record DownloadChoices(
    bool IsTemporary = false,
    string? FormatSelector = null,
    string? SubtitleLanguages = null,
    bool AutoSubtitles = false)
{
    /// <summary>Nothing picked: the download follows its profile and Settings.</summary>
    public static readonly DownloadChoices None = new();

    public bool IsEmpty => !IsTemporary && string.IsNullOrWhiteSpace(FormatSelector) && string.IsNullOrWhiteSpace(SubtitleLanguages);
}
