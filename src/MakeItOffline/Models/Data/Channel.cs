using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Models.Data;

/// <summary>
/// Entity representing a content channel (YouTube channel, etc.)
/// </summary>
public partial class Channel : ShownObject
{
    public int Id { get; set; }
    public required string Url { get; set; }
    /// <summary>The name the site reports. Checks keep it up to date, and the default download folder is named after it.</summary>
    public required string Name { get; set; }

    /// <summary>
    /// The name given to it in Jo3ba, shown instead of <see cref="Name"/>. Null when it was not renamed. Checks never
    /// change it, and nothing on disk is named after it.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayName), nameof(IsRenamed), nameof(NameOnSiteText))]
    private string? _customName;

    /// <summary>The name shown in the app: the one it was renamed to, else the name on the site.</summary>
    [NotMapped]
    public string DisplayName => !string.IsNullOrWhiteSpace(CustomName) ? CustomName
        : Name == SubscriptionService.PendingName ? Loc.T("Common.Loading") : Name;

    [NotMapped]
    public bool IsRenamed => !string.IsNullOrWhiteSpace(CustomName);

    /// <summary>"Name on the site: …" when renamed, for a tooltip; null otherwise.</summary>
    [NotMapped]
    public string? NameOnSiteText => IsRenamed ? Loc.F("Subscriptions.NameOnSite", Name) : null;

    public string? ChannelId { get; set; }
    public string? Description { get; set; }
    public string? ThumbnailUrl { get; set; }
    public string? BannerUrl { get; set; }
    public long? SubscriberCount { get; set; }

    // Enhanced file metadata
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLocalPicture), nameof(HasWebPicture), nameof(HasNoPicture))]
    private string? _thumbnailFilePath;      // Local channel thumbnail file path

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLocalBanner), nameof(HasWebBanner), nameof(HasBanner))]
    private string? _bannerFilePath;         // Local channel banner file path

    /// <summary>
    /// Folder new downloads for this channel are saved in, e.g. the folder Tartube used for it.
    /// Null means the default: a subfolder named after it inside the app's download folder.
    /// </summary>
    public string? DownloadFolder { get; set; }

    /// <summary>
    /// The library folder this channel is grouped in, inside the app only: the folder shows all of the channel's videos.
    /// Nothing on disk is moved; <see cref="DownloadFolder"/> is a different thing.
    /// </summary>
    public int? LibraryFolderId { get; set; }

    /// <summary>
    /// Auto-delete removes old downloaded videos of this channel (only while the switch in Settings → Library &amp; storage
    /// is on). Off by default; never turned on by an import.
    /// </summary>
    public bool AutoDelete { get; set; }

    /// <summary>Its own "older than" for auto-delete, in days; null uses the default in Settings.</summary>
    public int? AutoDeleteOlderThanDays { get; set; }

    /// <summary>
    /// The first item of the list a check reads (yt-dlp --playlist-start), 1 being the newest video of a channel.
    /// Null starts at the first item. With <see cref="PlaylistEnd"/> and <see cref="MaxNewDownloads"/> it is the
    /// subscription's playlist range (<see cref="Models.PlaylistRange"/>); when all of them are empty, its profile's range applies.
    /// </summary>
    public int? PlaylistStart { get; set; }

    /// <summary>The last item of the list a check reads (yt-dlp --playlist-end). Null reads to the end of the list.</summary>
    public int? PlaylistEnd { get; set; }

    /// <summary>At most this many new videos are taken by one check, the newest first (like yt-dlp --max-downloads).</summary>
    public int? MaxNewDownloads { get; set; }

    /// <summary>
    /// The items of the list a check reads, such as "1,3,5-7" (yt-dlp --playlist-items), instead of
    /// <see cref="PlaylistStart"/> to <see cref="PlaylistEnd"/>. Null reads from one item to another.
    /// </summary>
    public string? PlaylistItems { get; set; }

    /// <summary>
    /// Nothing is left of the time when checks read only the first 200 items: true for a channel added since, and once a
    /// check read the whole list (<see cref="Services.OlderVideoHold"/>). Added by SchemaRepair as false.
    /// </summary>
    public bool WholeListRead { get; set; } = true;

    /// <summary>
    /// The list the last check got through to its end or to where it may stop (its addresses, range and order), empty
    /// while a check is under way, was cut short or never ran: only a check of the same list may stop early
    /// (<see cref="Services.KnownVideoLimit"/>). Null for a channel from before this was kept, which is taken as read
    /// once it was checked.
    /// </summary>
    public string? ReadList { get; set; } = string.Empty;

    /// <summary>
    /// The RSS or Atom feed read after a check to find new livestreams; null uses YouTube's own feed
    /// (<c>feeds/videos.xml?channel_id=UC…</c>). Only SetFeedAsync changes it.
    /// </summary>
    public string? FeedUrl { get; set; }

    // Subscription settings
    public bool IsSubscribed { get; set; }

    [ObservableProperty]
    private bool _autoDownload;

    /// <summary>
    /// "Don't check": Check All, checks of ticked rows, background checks and schedules skip it. Its own Check still
    /// runs. It stays subscribed.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DontCheckMenuHeader))]
    private bool _dontCheck;

    /// <summary>
    /// "Don't download": checks still add its new videos to the library, but nothing downloads them by itself:
    /// no auto-download, no rule, no schedule and no "Download all pending".
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DontDownloadMenuHeader))]
    private bool _dontDownload;

    /// <summary>
    /// "Always simulate" (Tartube's <c>dl_sim_flag</c>): a download of one of its videos, also one asked for by hand,
    /// only fetches the details (see <see cref="Services.AlwaysSimulate"/>). Added by SchemaRepair.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AlwaysSimulateMenuHeader))]
    private bool _alwaysSimulate;

    /// <summary>
    /// "Don't add videos to the library" (Tartube's <c>dl_no_db_flag</c>): its downloads are only saved to disk
    /// (see <see cref="Services.UnlistedDownloads"/>). As in Tartube it and the switches above turn each other off.
    /// Added by SchemaRepair.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DontAddVideosMenuHeader))]
    private bool _dontAddVideos;

    partial void OnDontAddVideosChanged(bool value)
    {
        if (value)
            DontCheck = DontDownload = AlwaysSimulate = false;
    }

    partial void OnDontCheckChanged(bool value) => DontAddVideos &= !value;
    partial void OnDontDownloadChanged(bool value) => DontAddVideos &= !value;
    partial void OnAlwaysSimulateChanged(bool value) => DontAddVideos &= !value;

    [NotMapped]
    public string DontAddVideosMenuHeader => Services.SubscriptionSwitches.DontAddVideosMenuHeader(DontAddVideos);

    [NotMapped]
    public string DontCheckMenuHeader => Services.SubscriptionSwitches.DontCheckMenuHeader(DontCheck);

    [NotMapped]
    public string DontDownloadMenuHeader => Services.SubscriptionSwitches.DontDownloadMenuHeader(DontDownload);

    [NotMapped]
    public string AlwaysSimulateMenuHeader => Services.SubscriptionSwitches.AlwaysSimulateMenuHeader(AlwaysSimulate);

    /// <summary>
    /// Favourite channel: new videos discovered for this channel are automatically marked as favourites.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FavoriteMenuHeader))]
    private bool _isFavorite;

    [NotMapped]
    public string FavoriteMenuHeader => Services.Loc.T(IsFavorite ? "Common.RemoveFromFavourites" : "Common.MarkAsFavourite");

    /// <summary>
    /// More addresses of the same channel, one per line (e.g. its new handle after a rename, or its shorts tab).
    /// Checks read every address and add what they find to this channel.
    /// </summary>
    public string? ExtraUrls { get; set; }

    /// <summary>
    /// The main address followed by the extra ones, without blanks or repeats.
    /// </summary>
    [NotMapped]
    public IReadOnlyList<string> AllUrls => ParseUrls(Url + "\n" + ExtraUrls);

    [NotMapped]
    public int ExtraUrlCount => AllUrls.Count - 1;

    /// <summary>
    /// The addresses in <paramref name="text"/>, one per line, trimmed, in order, without blanks or repeats.
    /// </summary>
    public static IReadOnlyList<string> ParseUrls(string? text) =>
        (text ?? string.Empty)
            .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public DateTime? LastChecked { get; set; }
    public string? LastCheckError { get; set; }

    /// <summary>The warnings yt-dlp printed during its last check; null when there were none. The next check replaces them.</summary>
    public string? LastCheckWarnings { get; set; }

    /// <summary>Only a missing source warrants a warning in the library tree.</summary>
    [NotMapped]
    public bool IsSourceMissing => YtDlpDiagnostics.IsMissingSource(LastCheckError);

    /// <summary>Full check diagnostics are still available in Details.</summary>
    [NotMapped]
    public bool HasCheckProblems => !string.IsNullOrWhiteSpace(LastCheckError) || !string.IsNullOrWhiteSpace(LastCheckWarnings);

    /// <summary>Its last check's error and warnings, for its details.</summary>
    [NotMapped]
    public string? CheckProblemsText => HasCheckProblems
        ? Services.Loc.Join("\n\n", new[] { LastCheckError, LastCheckWarnings }.Where(t => !string.IsNullOrWhiteSpace(t)).Select(Services.Loc.ShownError))
        : null;
    public string? VpnRoute { get; set; }
    public DateTime CreatedAt { get; set; }

    /// <summary>
    /// Number of videos in the library that belong to this channel. Filled in when subscriptions are listed.
    /// </summary>
    [NotMapped]
    public int VideoCount { get; set; }

    [ObservableProperty]
    [property: NotMapped]
    private bool _isCheckedForRun;

    [NotMapped]
    public int PendingDownloadCount { get; set; }

    [NotMapped]
    public bool HasPendingDownloads => PendingDownloadCount > 0;

    [NotMapped]
    public string PendingDownloadsText => Loc.F("ChannelPlaylist.ToDownload", PendingDownloadCount.ToString("N0", Loc.Culture));

    /// <summary>"Profile: 720p" when downloads use a profile (needs <see cref="DownloadProfile"/> loaded), else empty.</summary>
    [NotMapped]
    public string ProfileDisplay => DownloadProfile == null ? string.Empty : Loc.F("ChannelPlaylist.Profile", DownloadProfile.Name);

    /// <summary>Number of new videos of this channel. Filled in for the Library sidebar.</summary>
    [NotMapped]
    public int NewVideoCount { get; set; }

    /// <summary>True when its picture is saved on this computer; shown first, so it shows offline too.</summary>
    [NotMapped]
    public bool HasLocalPicture => _hasLocalPicture ??= !string.IsNullOrWhiteSpace(ThumbnailFilePath) && System.IO.File.Exists(ThumbnailFilePath);

    // A row asks several times, on the window's thread, and the drive can be slow
    private bool? _hasLocalPicture;
    private bool? _hasLocalBanner;

    partial void OnThumbnailFilePathChanged(string? value) => _hasLocalPicture = null;
    partial void OnBannerFilePathChanged(string? value) => _hasLocalBanner = null;

    /// <summary>True when its picture is only on the web and the channel is not explicitly pinned to a VPN route.</summary>
    [NotMapped]
    public bool HasWebPicture => !HasLocalPicture &&
                                 (string.IsNullOrWhiteSpace(VpnRoute) || Services.VpnRoutes.IsDirect(VpnRoute)) &&
                                 Uri.TryCreate(ThumbnailUrl, UriKind.Absolute, out var uri) &&
                                 (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>Web thumbnail URL only when safe to fetch directly (null when local cache exists or VPN-routed).</summary>
    [NotMapped]
    public string? WebThumbnailUrl => HasWebPicture ? ThumbnailUrl : null;

    [NotMapped]
    public bool HasNoPicture => !HasLocalPicture && !HasWebPicture;

    /// <summary>True when the channel's banner is saved locally on disk.</summary>
    [NotMapped]
    public bool HasLocalBanner => _hasLocalBanner ??= !string.IsNullOrWhiteSpace(BannerFilePath) && System.IO.File.Exists(BannerFilePath);

    /// <summary>True when the channel's banner is only available via HTTP(S) URL and not pinned to a VPN route.</summary>
    [NotMapped]
    public bool HasWebBanner => !HasLocalBanner &&
                                (string.IsNullOrWhiteSpace(VpnRoute) || Services.VpnRoutes.IsDirect(VpnRoute)) &&
                                Uri.TryCreate(BannerUrl, UriKind.Absolute, out var uri) &&
                                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>Web banner URL only when safe to fetch directly (null when local cache exists or VPN-routed).</summary>
    [NotMapped]
    public string? WebBannerUrl => HasWebBanner ? BannerUrl : null;

    /// <summary>True when either a local cached banner or a web banner URL is available.</summary>
    [NotMapped]
    public bool HasBanner => HasLocalBanner || HasWebBanner;

    /// <summary>"86 videos", or "1 video".</summary>
    [NotMapped]
    public string VideoCountText => VideoCount == 1 ? Loc.T("Library.T1Video") : Loc.F("Library.CountVideos", VideoCount.ToString("N0", Loc.Culture));

    [NotMapped]
    public string VpnRouteDisplay => string.IsNullOrWhiteSpace(VpnRoute)
        ? Loc.T("ChannelPlaylist.VPNAutomatic")
        : VpnRoute == "Direct" ? Loc.T("ChannelPlaylist.Direct") : $"VPN: {VpnRoute}";

    /// <summary>
    /// Its own file-name rules (<see cref="Models.FileNameRules"/> as JSON), used before the profile's and Settings';
    /// null follows them. Set only by SetFileNamesAsync of its repository.
    /// </summary>
    public string? FileNames { get; set; }

    /// <summary>Its own file-name rules, or null.</summary>
    [NotMapped]
    public FileNameRules? FileNameRules => Models.FileNameRules.FromJson(FileNames);

    // Download profile
    public int? DownloadProfileId { get; set; }
    public DownloadProfile? DownloadProfile { get; set; }

    // Relationships
    public ICollection<Video> Videos { get; set; } = new List<Video>();
    public ICollection<ChannelPlaylist> Playlists { get; set; } = new List<ChannelPlaylist>();
}
