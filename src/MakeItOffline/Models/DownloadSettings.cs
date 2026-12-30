using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Models;

/// <summary>What downloads do with the segments SponsorBlock knows of (sponsor reads, intros...).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SponsorBlockMode>))]
public enum SponsorBlockMode
{
    /// <summary>Nothing.</summary>
    Off,
    /// <summary>Marked as chapters that can be skipped.</summary>
    Mark,
    /// <summary>Cut out of the video.</summary>
    Remove
}

/// <summary>A SponsorBlock category: its yt-dlp name and the label shown in Settings.</summary>
public sealed record SponsorBlockCategory(string Id)
{
    /// <summary>Every category, in the order Settings shows them and yt-dlp is given them.</summary>
    public static IReadOnlyList<SponsorBlockCategory> All { get; } =
    [
        new("sponsor"),
        new("selfpromo"),
        new("interaction"),
        new("intro"),
        new("outro"),
        new("preview"),
        new("music_offtopic"),
        new("filler")
    ];

    /// <summary>Its name in Settings, in the interface language.</summary>
    public string Label => Loc.T(Id switch
    {
        "sponsor" => "SponsorBlock.Sponsor",
        "selfpromo" => "SponsorBlock.SelfPromotion",
        "interaction" => "SponsorBlock.InteractionReminder",
        "intro" => "SponsorBlock.Intro",
        "outro" => "SponsorBlock.Outro",
        "preview" => "SponsorBlock.Preview",
        "music_offtopic" => "SponsorBlock.OffTopicMusic",
        _ => "SponsorBlock.Filler"
    });

    /// <summary>The categories ticked at first: sponsor reads, self-promotion and "like and subscribe" reminders.</summary>
    public static IReadOnlyList<string> Defaults { get; } = ["sponsor", "selfpromo", "interaction"];
}

/// <summary>
/// Download-specific settings including authentication and format selection
/// </summary>
public class DownloadSettings
{
    public string? ExternalDownloader { get; set; }
    public string? ExternalDownloaderArgs { get; set; }
    public string? Aria2Path { get; set; }
    public string? StreamlinkPath { get; set; }

    /// <summary>
    /// Browser to extract cookies from for authentication.
    /// Helps bypass YouTube's "Sign in to confirm you're not a bot" detection.
    /// Valid options: none, brave, chrome, chromium, edge, firefox, opera, safari, vivaldi, whale
    /// Default: none (disabled)
    /// </summary>
    public string CookiesFromBrowser { get; set; } = "none";

    /// <summary>
    /// Browser profile name to use when extracting cookies (optional).
    /// If empty or null, uses the default browser profile.
    /// Example: "Profile 1", "Default", etc.
    /// </summary>
    public string? BrowserProfile { get; set; }

    /// <summary>
    /// The Linux keyring that holds the browser's cookie key (yt-dlp's <c>--cookies-from-browser BROWSER+KEYRING</c>):
    /// basictext, gnomekeyring, kwallet, kwallet5 or kwallet6. Empty lets yt-dlp choose. Only Chromium browsers on
    /// Linux use it; other systems ignore it.
    /// </summary>
    public string? CookiesKeyring { get; set; }

    /// <summary>The keyrings yt-dlp can read a Chromium browser's cookie key from on Linux.</summary>
    public static readonly IReadOnlyList<string> Keyrings = ["basictext", "gnomekeyring", "kwallet", "kwallet5", "kwallet6"];

    /// <summary>
    /// Save thumbnail image sidecar files (.jpg/.webp) alongside downloaded videos.
    /// Default: true
    /// </summary>
    public bool WriteThumbnail { get; set; } = true;

    /// <summary>
    /// Save yt-dlp metadata sidecar files (.info.json) alongside downloaded videos.
    /// Default: true
    /// </summary>
    public bool WriteInfoJson { get; set; } = true;

    /// <summary>
    /// Save the video description as a .description file alongside downloaded videos, like Tartube.
    /// Default: true
    /// </summary>
    public bool WriteDescription { get; set; } = true;

    /// <summary>
    /// Save video comments inside the .info.json file (<c>--write-comments</c>).
    /// Default: false (can be slow on videos with many comments).
    /// </summary>
    public bool WriteComments { get; set; } = false;

    /// <summary>
    /// The most comments to save for one video, with downloads and with "Get comments" (yt-dlp's
    /// <c>--extractor-args youtube:max_comments=N</c>). 0 saves all of them. Default: 500.
    /// </summary>
    public int MaxComments { get; set; } = 500;

    /// <summary>
    /// Also keep a video's comments in the database (Tartube's <c>store_comments_in_db</c>), to read them when the
    /// .info.json is gone. Default: false (the database can grow a lot).
    /// </summary>
    public bool StoreComments { get; set; }

    /// <summary>
    /// Checks and metadata refreshes get the comments of every video that has none in the database yet (Tartube's
    /// <c>check_fetch_comments</c>). Needs <see cref="StoreComments"/>, as a check writes no file. Default: false.
    /// </summary>
    public bool CheckComments { get; set; }

    /// <summary>
    /// Embed the thumbnail as the video's cover picture (<c>--embed-thumbnail</c>) when no download profile is used.
    /// A profile's own choice wins. Default: false.
    /// </summary>
    public bool EmbedThumbnail { get; set; }

    /// <summary>
    /// Write the title, channel, date and description into the video file (<c>--embed-metadata</c>) when no download
    /// profile is used. A profile's own choice wins. Default: false.
    /// </summary>
    public bool EmbedMetadata { get; set; }

    /// <summary>The most fragments of one video downloaded at the same time (<c>-N</c>).</summary>
    public const int MaxConcurrentFragments = 16;

    /// <summary>
    /// Fragments of one video (DASH and HLS streams) downloaded at the same time (<c>-N</c>); 1 downloads them one by
    /// one, as yt-dlp does by itself. A download profile can set its own. Default: 1.
    /// </summary>
    public int ConcurrentFragments { get; set; } = 1;

    /// <summary>Where the thumbnail goes after the download. Default: next to the video.</summary>
    public CompanionPlacement ThumbnailPlacement { get; set; } = CompanionPlacement.NextToVideo;

    /// <summary>Where the .description file goes after the download. Default: next to the video.</summary>
    public CompanionPlacement DescriptionPlacement { get; set; } = CompanionPlacement.NextToVideo;

    /// <summary>Where the .info.json file goes after the download. Default: next to the video.</summary>
    public CompanionPlacement InfoJsonPlacement { get; set; } = CompanionPlacement.NextToVideo;

    /// <summary>Where subtitle files go after the download. Default: next to the video.</summary>
    public CompanionPlacement SubtitlePlacement { get; set; } = CompanionPlacement.NextToVideo;

    /// <summary>
    /// A video that is not found (HTTP 404) is skipped instead of failing (Tartube's "ignore HTTP 404 errors").
    /// Default: false.
    /// </summary>
    public bool IgnoreNotFoundErrors { get; set; }

    /// <summary>A video blocked on copyright grounds is skipped instead of failing. Default: false.</summary>
    public bool IgnoreCopyrightErrors { get; set; }

    /// <summary>An age-restricted video that needs a login is skipped instead of failing. Default: false.</summary>
    public bool IgnoreAgeRestrictedErrors { get; set; }

    /// <summary>
    /// Text of errors and warnings to ignore, one per line (see <see cref="Services.IgnoredMessages"/>): a download
    /// whose error has one of them is skipped instead of failing, and warnings with one are not shown. The default
    /// lists warnings YouTube downloads print that never change the result.
    /// </summary>
    public string? IgnoredMessages { get; set; } = Services.IgnoredMessages.Defaults;

    /// <summary>Read each line of <see cref="IgnoredMessages"/> as a regular expression instead of plain text. Default: false.</summary>
    public bool IgnoredMessagesAreRegex { get; set; }

    /// <summary>
    /// Extra yt-dlp options used only to list a video's formats before a download (Tartube's
    /// <c>fetch_formats_cmd_string</c>). Empty adds none.
    /// See <see cref="Services.FormatListingService.ValidateArguments"/>.
    /// </summary>
    public string? FormatListingArguments { get; set; }

    /// <summary>
    /// The same for listing its subtitles (Tartube's <c>fetch_subtitles_cmd_string</c>). Null in settings saved when one
    /// box was used for both lists: loading them copies <see cref="FormatListingArguments"/>.
    /// </summary>
    public string? SubtitleListingArguments { get; set; }

    /// <summary>
    /// Keep the addresses typed in Add multiple URLs that were not added yet, also when Jo3ba closes (Tartube's
    /// <c>classic_pending_flag</c>). Default: false.
    /// </summary>
    public bool RememberPendingUrls { get; set; }

    /// <summary>Those addresses, one per line; kept only while <see cref="RememberPendingUrls"/> is on.</summary>
    public string? PendingUrls { get; set; }

    /// <summary>
    /// Never overwrite a file that is already there (<c>--no-overwrites</c>, Tartube's <c>no_overwrites</c>): a video
    /// or companion file with the same name is kept and the new one not written. Default: false.
    /// </summary>
    public bool NoOverwrites { get; set; }

    /// <summary>
    /// Give downloaded files the time the site says the video was last changed (yt-dlp's default). Off writes
    /// <c>--no-mtime</c> (Tartube's <c>nomtime</c>), so a file has the time it was downloaded. Default: true.
    /// </summary>
    public bool UseServerFileTime { get; set; } = true;

    /// <summary>An internet shortcut file next to each download that opens the video's page. Default: none.</summary>
    public InternetShortcut InternetShortcut { get; set; } = InternetShortcut.None;

    /// <summary>
    /// Places to drop links on the main window, each queueing them with its own profile and folder (Tartube's drop
    /// zones). Empty: dropped links open Add Download, as before.
    /// </summary>
    public List<DropZone> DropZones { get; set; } = [];

    /// <summary>
    /// The old "Save subtitles (all creator-made languages)" switch. Downloads no longer read it: Settings → Subtitles
    /// (<see cref="AppSettings.Subtitle"/>) is the one choice. It is read once to move an old choice over
    /// (<see cref="AppSettings.MigrateSubtitleChoices"/>) and is written as a copy of "Save subtitles", so older
    /// builds that read it make the same choice.
    /// </summary>
    public bool WriteSubtitles { get; set; } = true;

    /// <summary>
    /// When a video has dubbed audio tracks in other languages, save each as a separate audio file
    /// next to the video (e.g. Title.en.m4a). Default: true
    /// </summary>
    public bool DownloadDubs { get; set; } = true;

    /// <summary>
    /// Which audio tracks go into a downloaded video when it has several languages: one (the default), every
    /// language, or the languages in <see cref="AudioLanguages"/>. More than one track is merged into the video file
    /// with yt-dlp's <c>--audio-multistreams</c> (see <see cref="Services.MultiAudio"/>).
    /// </summary>
    public AudioTrackChoice AudioTracks { get; set; } = AudioTrackChoice.Best;

    /// <summary>The audio languages to keep, in order, as language codes ("en, de"; "en" also takes "en-US").</summary>
    public string? AudioLanguages { get; set; }

    /// <summary>
    /// How downloaded files are named when neither the channel or playlist nor the profile sets file names.
    /// The default names files after the title, as before this setting existed.
    /// </summary>
    public FileNameRules FileNames { get; set; } = new();

    /// <summary>
    /// The highest resolution of any download ("1080p"), also when a profile or a picked format asks for more (Tartube's
    /// video_res_default). "none" is no limit.
    /// </summary>
    public string HighestResolution { get; set; } = "none";

    /// <summary>
    /// Mark SponsorBlock segments as chapters, or remove them, when downloading. Both need FFmpeg. Default: off.
    /// </summary>
    public SponsorBlockMode SponsorBlockMode { get; set; } = SponsorBlockMode.Off;

    /// <summary>The SponsorBlock categories to mark or remove, as yt-dlp names them (see <see cref="SponsorBlockCategory"/>).</summary>
    public List<string> SponsorBlockCategories { get; set; } = [.. SponsorBlockCategory.Defaults];

    /// <summary>Another SponsorBlock server; empty uses yt-dlp's default.</summary>
    public string? SponsorBlockApiUrl { get; set; }

    /// <summary>
    /// Record downloaded video IDs in a yt-dlp archive file (<c>--download-archive</c>) and skip videos already listed in it.
    /// Default: false (the app's library database already tracks downloaded videos).
    /// </summary>
    public bool UseDownloadArchive { get; set; }

    /// <summary>
    /// Path to the yt-dlp download archive file when <see cref="UseDownloadArchive"/> is enabled.
    /// Blank uses <c>download-archive.txt</c> inside the app data directory.
    /// </summary>
    public string? DownloadArchivePath { get; set; }

    /// <summary>One archive for all downloads (default), or one beside the videos in each folder.</summary>
    public ArchivePlace ArchivePlace { get; set; } = ArchivePlace.OneFile;

    /// <summary>
    /// Use the archive for downloads that are not added to the library too (Tartube: "Create an archive file when
    /// downloading from the Classic Mode tab"). Default: false.
    /// </summary>
    public bool ArchiveOutsideLibrary { get; set; }

    /// <summary>
    /// Returns the path of the one archive file, or null when the archive is off or each folder has its own
    /// (<see cref="Services.DownloadArchive"/>).
    /// </summary>
    public string? ResolveDownloadArchivePath()
    {
        return UseDownloadArchive && ArchivePlace == ArchivePlace.OneFile ? DownloadArchiveLocation() : null;
    }

    /// <summary>Where the archive file is or would be, also while it is not used.</summary>
    public string DownloadArchiveLocation() => string.IsNullOrWhiteSpace(DownloadArchivePath)
        ? DefaultDownloadArchivePath(Services.AppPaths.LocalDataFolder, Services.AppPaths.LocalRoot)
        : DownloadArchivePath.Trim();

    /// <summary>
    /// The archive file when none is set: the one in the data folder, unless only the one an older version kept in
    /// <c>&lt;LocalRoot&gt;/MakeItOffline</c> is there. That folder is never moved, so its archive stays in use.
    /// </summary>
    internal static string DefaultDownloadArchivePath(string dataFolder, string localRoot)
    {
        var current = System.IO.Path.Combine(dataFolder, "download-archive.txt");
        var older = System.IO.Path.Combine(localRoot, Services.AppPaths.OlderLegacyFolderName, "download-archive.txt");
        return !System.IO.File.Exists(current) && System.IO.File.Exists(older) ? older : current;
    }

    /// <summary>
    /// Build yt-dlp cookie authentication options
    /// </summary>
    /// <returns>yt-dlp command line options for cookie authentication</returns>
    public List<string> ToYtDlpOptions()
    {
        var options = new List<string>();

        if (string.IsNullOrEmpty(CookiesFromBrowser) || CookiesFromBrowser == "none")
        {
            return options;
        }

        // Add --cookies-from-browser option
        options.Add("--cookies-from-browser");

        options.Add(CookiesFromBrowserValue()!);
        return options;
    }

    /// <summary>
    /// The value of yt-dlp's <c>--cookies-from-browser</c>: <c>BROWSER[+KEYRING][:PROFILE]</c>, e.g. "chrome",
    /// "chrome:Profile 1" or "vivaldi+KWALLET6". A keyring yt-dlp does not know is left out. Null when no browser.
    /// </summary>
    public string? CookiesFromBrowserValue()
    {
        if (string.IsNullOrEmpty(CookiesFromBrowser) || CookiesFromBrowser == "none")
            return null;

        var value = CookiesFromBrowser;
        var keyring = CookiesKeyring?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(keyring) && Keyrings.Contains(keyring))
            value += "+" + keyring.ToUpperInvariant();
        if (!string.IsNullOrEmpty(BrowserProfile))
            value += ":" + BrowserProfile;
        return value;
    }

    /// <summary>
    /// Get a user-friendly description of cookie settings
    /// </summary>
    public string GetDescription()
    {
        if (string.IsNullOrEmpty(CookiesFromBrowser) || CookiesFromBrowser == "none")
        {
            return "Cookie authentication disabled";
        }

        var browserName = CookiesFromBrowser switch
        {
            "chrome" => "Google Chrome",
            "firefox" => "Mozilla Firefox",
            "edge" => "Microsoft Edge",
            "brave" => "Brave Browser",
            "opera" => "Opera Browser",
            "vivaldi" => "Vivaldi Browser",
            "chromium" => "Chromium",
            "safari" => "Safari",
            "whale" => "Naver Whale",
            _ => CookiesFromBrowser
        };

        if (!string.IsNullOrEmpty(BrowserProfile))
        {
            return $"Using cookies from {browserName} ({BrowserProfile})";
        }

        return $"Using cookies from {browserName}";
    }

    /// <summary>
    /// Validate cookie settings
    /// </summary>
    /// <returns>True if settings are valid</returns>
    public bool Validate()
    {
        if (string.IsNullOrEmpty(CookiesFromBrowser) || CookiesFromBrowser == "none")
        {
            return true; // Disabled is valid
        }

        var validBrowsers = new HashSet<string>
        {
            "chrome", "chromium", "firefox", "edge", "brave", "opera", "safari", "vivaldi", "whale"
        };

        return validBrowsers.Contains(CookiesFromBrowser.ToLowerInvariant());
    }

    /// <summary>
    /// Clone these settings
    /// </summary>
    public DownloadSettings Clone()
    {
        return new DownloadSettings
        {
            ExternalDownloader = ExternalDownloader,
            ExternalDownloaderArgs = ExternalDownloaderArgs,
            Aria2Path = Aria2Path,
            StreamlinkPath = StreamlinkPath,
            CookiesFromBrowser = CookiesFromBrowser,
            BrowserProfile = BrowserProfile,
            CookiesKeyring = CookiesKeyring,
            WriteThumbnail = WriteThumbnail,
            WriteInfoJson = WriteInfoJson,
            WriteDescription = WriteDescription,
            WriteComments = WriteComments,
            MaxComments = MaxComments,
            StoreComments = StoreComments,
            CheckComments = CheckComments,
            EmbedThumbnail = EmbedThumbnail,
            EmbedMetadata = EmbedMetadata,
            ConcurrentFragments = ConcurrentFragments,
            ThumbnailPlacement = ThumbnailPlacement,
            DescriptionPlacement = DescriptionPlacement,
            InfoJsonPlacement = InfoJsonPlacement,
            SubtitlePlacement = SubtitlePlacement,
            IgnoreNotFoundErrors = IgnoreNotFoundErrors,
            IgnoreCopyrightErrors = IgnoreCopyrightErrors,
            IgnoreAgeRestrictedErrors = IgnoreAgeRestrictedErrors,
            IgnoredMessages = IgnoredMessages,
            IgnoredMessagesAreRegex = IgnoredMessagesAreRegex,
            FormatListingArguments = FormatListingArguments,
            SubtitleListingArguments = SubtitleListingArguments,
            RememberPendingUrls = RememberPendingUrls,
            PendingUrls = PendingUrls,
            NoOverwrites = NoOverwrites,
            UseServerFileTime = UseServerFileTime,
            InternetShortcut = InternetShortcut,
            DropZones = DropZones.ConvertAll(zone => zone.Clone()),
            WriteSubtitles = WriteSubtitles,
            DownloadDubs = DownloadDubs,
            AudioTracks = AudioTracks,
            AudioLanguages = AudioLanguages,
            HighestResolution = HighestResolution,
            SponsorBlockMode = SponsorBlockMode,
            SponsorBlockCategories = [.. SponsorBlockCategories],
            SponsorBlockApiUrl = SponsorBlockApiUrl,
            UseDownloadArchive = UseDownloadArchive,
            DownloadArchivePath = DownloadArchivePath,
            ArchivePlace = ArchivePlace,
            ArchiveOutsideLibrary = ArchiveOutsideLibrary,
            FileNames = FileNames.Clone()
        };
    }
}
