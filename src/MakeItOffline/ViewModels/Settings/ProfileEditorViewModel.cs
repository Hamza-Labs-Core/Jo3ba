using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels.Settings;

/// <summary>
/// The dialog that creates, clones or edits a download profile. Values are checked with
/// <see cref="ProfileValidator"/> as they are typed; Save stays disabled until they are allowed.
/// </summary>
public partial class ProfileEditorViewModel : ViewModelBase
{
    public const string DefaultTemplate = "%(title)s.%(ext)s";

    private readonly ProfilesService _profiles;
    private readonly ILoggerService _logger;

    /// <summary>The profile being edited; null when a new profile (or a clone) is made.</summary>
    private DownloadProfile? _editing;

    /// <summary>A clone keeps the settings this dialog does not show from its source.</summary>
    private DownloadProfile? _cloneSource;

    /// <summary>Reset was used: the paths this dialog does not show go too.</summary>
    private bool _wasReset;

    public ProfileEditorViewModel(ProfilesService profiles, ILoggerService? logger = null)
    {
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        _logger = logger ?? LoggerService.ForContext<ProfileEditorViewModel>();
        FileNames = new FileNameRulesEditorViewModel(_ => OnFileNamesChanged(), _logger);
    }

    /// <summary>The profile's file names: template, presets, sample name and the character and length options.</summary>
    public FileNameRulesEditorViewModel FileNames { get; }

    /// <summary>The profile's file-name template (empty follows Settings when no other file-name option is set).</summary>
    public string? OutputTemplate
    {
        get => FileNames.Template;
        set => FileNames.Template = value;
    }

    private void OnFileNamesChanged()
    {
        OnPropertyChanged(nameof(OutputTemplate));
        OnPropertyChanged(nameof(OutputTemplatePreview));
        OnPropertyChanged(nameof(ValidationError));
        OnPropertyChanged(nameof(HasValidationError));
        OnPropertyChanged(nameof(CanSave));
        SaveCommand.NotifyCanExecuteChanged();
    }

    private void UpdatePreviewExtension() => FileNames.Extension = AudioOnly ? DownloadFormats.AudioExtension(AudioFormat) : Container;

    partial void OnContainerChanged(string value) => UpdatePreviewExtension();

    partial void OnAudioOnlyChanged(bool value) => UpdatePreviewExtension();

    partial void OnAudioFormatChanged(string value) => UpdatePreviewExtension();

    /// <summary>Run, and awaited, after a profile is saved.</summary>
    public Func<DownloadProfile, Task>? OnSavedAsync { get; set; }

    public IReadOnlyList<FormChoice<string>> VideoQualities { get; } = Named(DownloadFormats.VideoQualities);

    public IReadOnlyList<string> Containers { get; } = DownloadFormats.Containers;

    public IReadOnlyList<FormChoice<string>> AudioFormats { get; } = Named(DownloadFormats.AudioFormats);

    public IReadOnlyList<FormChoice<string>> AudioQualities { get; } = Named("128", "192", "320", "best");

    /// <summary>The saved values as a list shows them: "best" and "worst" in the interface language, the others as they are.</summary>
    private static List<FormChoice<string>> Named(params IEnumerable<string> values) =>
        values.Select(value => new FormChoice<string>(value, value switch
        {
            "best" => Loc.T("Profile.Best"),
            "worst" => Loc.T("Profile.Worst"),
            _ => value
        })).ToList();

    public const string SubtitlesFromSettings = "Use settings";
    public const string NoSubtitles = "None";
    public const string CustomSubtitles = "Custom";

    public IReadOnlyList<FormChoice<string>> SubtitleModes { get; } =
    [
        new(SubtitlesFromSettings, Loc.T("Settings.ProfileEditor.UseSettings")), new(NoSubtitles, Loc.T("Settings.Downloads.ShortcutNone")),
        new(CustomSubtitles, Loc.T("Profile.SubtitlesCustom"))
    ];

    public IReadOnlyList<FormChoice<string>> SubtitleFormats => SubtitleArgs.LabelChoices;

    public const string SponsorBlockFromSettings = "App setting";

    public IReadOnlyList<FormChoice<string>> SponsorBlockChoices { get; } =
        [new(SponsorBlockFromSettings, Loc.T("SponsorBlock.FromSettings")), .. SponsorBlockOptions.Modes];

    /// <summary>The profile's own subtitle languages (Custom only).</summary>
    public SubtitleLanguageListViewModel SubtitleLanguages { get; } = new(["en"], "Profile");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomSubtitles))]
    private string _subtitleMode = SubtitlesFromSettings;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSubtitleLanguages))]
    private bool _allSubtitleLanguages;

    [ObservableProperty]
    private bool _includeAutoGeneratedSubtitles;

    [ObservableProperty]
    private string _subtitleFormat = SubtitleArgs.Label(Models.SubtitleFormat.Best);

    /// <summary>Formats in order of preference ("srt/vtt/best") asked for instead of <see cref="SubtitleFormat"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValidationError), nameof(HasValidationError), nameof(CanSave))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string? _subtitleFormatList;

    [ObservableProperty]
    private bool _embedSubtitles;

    /// <summary>"App setting", or a SponsorBlock mode as Settings names it.</summary>
    [ObservableProperty]
    private string _sponsorBlock = SponsorBlockFromSettings;

    /// <summary>Save one file per chapter next to the video (--split-chapters).</summary>
    [ObservableProperty]
    private bool _splitChapters;

    /// <summary>Cut chapters whose title matches this regular expression out of the file (--remove-chapters).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValidationError), nameof(HasValidationError), nameof(CanSave))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string? _removeChapters;

    /// <summary>Playlist range: the first item a check of a channel or playlist with this profile reads.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValidationError), nameof(HasValidationError), nameof(CanSave))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private int? _playlistStart;

    /// <summary>Playlist range: the last item a check reads.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValidationError), nameof(HasValidationError), nameof(CanSave))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private int? _playlistEnd;

    /// <summary>Playlist range: at most this many new videos per check.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValidationError), nameof(HasValidationError), nameof(CanSave))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private int? _maxNewDownloads;

    /// <summary>Playlist range: an item list such as "1,3,5-7", read instead of from one item to another.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValidationError), nameof(HasValidationError), nameof(CanSave))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string? _playlistItems;

    /// <summary>The orders a check can read a channel's or playlist's items in.</summary>
    public IReadOnlyList<PlaylistOrderOption> PlaylistOrderChoices { get; } =
        Enum.GetValues<PlaylistOrder>().Select(order => new PlaylistOrderOption(order, PlaylistOrders.Label(order))).ToList();

    /// <summary>The order a check of a channel or playlist with this profile reads its items in.</summary>
    [ObservableProperty]
    private PlaylistOrderOption? _selectedPlaylistOrder;

    public bool IsCustomSubtitles => SubtitleMode == CustomSubtitles;

    public bool ShowSubtitleLanguages => !AllSubtitleLanguages;

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _title = Loc.T("Settings.DownloadProfiles.NewProfile");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValidationError), nameof(HasValidationError), nameof(CanSave))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string _name = string.Empty;

    [ObservableProperty]
    private string? _description;

    [ObservableProperty]
    private string _videoQuality = "best";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OutputTemplatePreview))]
    private string _container = "mp4";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVideo), nameof(OutputTemplatePreview))]
    private bool _audioOnly;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OutputTemplatePreview))]
    private string _audioFormat = "mp3";

    [ObservableProperty]
    private string _audioQuality = "192";

    [ObservableProperty]
    private bool _embedThumbnail;

    [ObservableProperty]
    private bool _embedMetadata;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValidationError), nameof(HasValidationError), nameof(CanSave))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string? _customArguments;

    /// <summary>Tartube's "Use ONLY these options": a download gets the extra arguments and nothing else of the profile or Settings.</summary>
    [ObservableProperty] private bool _onlyCustomArguments;

    /// <summary>Arguments for yt-dlp's extractors (--extractor-args), one SITE:ARGUMENTS per line.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValidationError), nameof(HasValidationError), nameof(CanSave))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string? _extractorArguments;

    /// <summary>A yt-dlp format string (-f) used instead of the quality; empty uses the quality.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValidationError), nameof(HasValidationError), nameof(CanSave))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string? _formatString;

    /// <summary>The value of the first choice of the remux and re-encode lists: the video keeps its format.</summary>
    public const string KeepFormat = "";

    /// <summary>The value of the first choice of the thumbnail list: jpg, as Settings save them.</summary>
    public const string ThumbnailsAsSettings = "";

    /// <summary>The remux choices: keep, the usual containers, and a saved value that is not one of them.</summary>
    [ObservableProperty] private IReadOnlyList<FormChoice<string>> _remuxChoices = ContainersWith(null);

    /// <summary>The re-encode choices, as <see cref="RemuxChoices"/>.</summary>
    [ObservableProperty] private IReadOnlyList<FormChoice<string>> _recodeChoices = ContainersWith(null);

    public IReadOnlyList<FormChoice<string>> ThumbnailChoices { get; } =
        [new(ThumbnailsAsSettings, Loc.T("Profile.ThumbnailsAsSettings")), .. Named(ProfileValidator.ThumbnailFormats)];

    /// <summary>The container the video is remuxed into (--remux-video), or <see cref="KeepFormat"/>.</summary>
    [ObservableProperty] private string _remuxVideo = KeepFormat;

    /// <summary>The format the video is re-encoded into (--recode-video), or <see cref="KeepFormat"/>.</summary>
    [ObservableProperty] private string _recodeVideo = KeepFormat;

    /// <summary>The format thumbnails are converted to (--convert-thumbnails), or <see cref="ThumbnailsAsSettings"/>.</summary>
    [ObservableProperty] private string _convertThumbnails = ThumbnailsAsSettings;

    /// <summary>Fragments downloaded at the same time (-N); empty follows Settings.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValidationError), nameof(HasValidationError), nameof(CanSave))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private int? _concurrentFragments;

    /// <summary>Keep the files yt-dlp downloaded after merging or converting them (--keep-video).</summary>
    [ObservableProperty] private bool _keepVideo;

    /// <summary>What yt-dlp does about known faults of a file (--fixup).</summary>
    public IReadOnlyList<ProfileChoice<string>> FixupChoices { get; } =
    [
        new(null, Loc.T("Profile.FixupDefault")),
        new("never", Loc.T("Profile.FixupNever")),
        new("warn", Loc.T("Profile.FixupWarn")),
        new("force", Loc.T("Profile.FixupForce"))
    ];

    [ObservableProperty] private ProfileChoice<string>? _selectedFixup;

    /// <summary>Arguments for the post-processors (--ppa), one NAME:ARGUMENTS per line.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValidationError), nameof(HasValidationError), nameof(CanSave))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string? _postProcessorArguments;

    /// <summary>The profile's own connection timeout in seconds; empty follows Settings, as do the four below.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValidationError), nameof(HasValidationError), nameof(CanSave))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private int? _socketTimeoutSeconds;

    /// <summary>Retries of a failed request for the video.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValidationError), nameof(HasValidationError), nameof(CanSave))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private int? _retries;

    /// <summary>Retries of a failed request for the video's page.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValidationError), nameof(HasValidationError), nameof(CanSave))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private int? _extractorRetries;

    /// <summary>The IP address of this computer to connect from.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValidationError), nameof(HasValidationError), nameof(CanSave))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string? _sourceAddress;

    /// <summary>As in Settings, or the profile's own IP version.</summary>
    public IReadOnlyList<ProfileChoice<IpVersion?>> IpVersionChoices { get; } =
    [
        new(null, Loc.T("Settings.ProfileEditor.UseSettings")),
        new(IpVersion.Any, Loc.T("Settings.Network.IpAutomatic")),
        new(IpVersion.IPv4, Loc.T("Settings.Network.IpV4Only")),
        new(IpVersion.IPv6, Loc.T("Settings.Network.IpV6Only"))
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValidationError), nameof(HasValidationError), nameof(CanSave))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private ProfileChoice<IpVersion?>? _selectedIpVersion;

    /// <summary>As in Settings, next to the video, in a sub-folder, or deleted after the download.</summary>
    public IReadOnlyList<ProfileChoice<CompanionPlacement?>> PlacementChoices { get; } =
    [
        new(null, Loc.T("Settings.ProfileEditor.UseSettings")),
        new(CompanionPlacement.NextToVideo, Loc.T("Settings.Downloads.PlacementNextToVideo")),
        new(CompanionPlacement.SubFolder, Loc.T("Settings.Downloads.PlacementSubFolder")),
        new(CompanionPlacement.DeleteAfterDownload, Loc.T("Settings.Downloads.PlacementDelete"))
    ];

    [ObservableProperty] private ProfileChoice<CompanionPlacement?>? _selectedThumbnailPlacement;
    [ObservableProperty] private ProfileChoice<CompanionPlacement?>? _selectedDescriptionPlacement;
    [ObservableProperty] private ProfileChoice<CompanionPlacement?>? _selectedInfoJsonPlacement;
    [ObservableProperty] private ProfileChoice<CompanionPlacement?>? _selectedSubtitlePlacement;

    /// <summary>Stop a check of a channel or playlist with this profile at the first video that is already downloaded (<c>--break-on-existing</c>).</summary>
    [ObservableProperty] private bool _breakOnExisting;

    /// <summary>Stop a check at the first video a download rule leaves out (<c>--break-on-reject</c>).</summary>
    [ObservableProperty] private bool _breakOnReject;

    /// <summary>After this many failed downloads of one channel or playlist its other waiting videos leave the queue (<c>--skip-playlist-after-errors</c>); null never does.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValidationError), nameof(HasValidationError), nameof(CanSave))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private int? _skipPlaylistAfterErrors;

    /// <summary>Checks also save the description, details and thumbnail of the channel or playlist itself, those of the three that Settings save with a video (<c>--write-playlist-metafiles</c>).</summary>
    [ObservableProperty] private bool _writePlaylistMetafiles;

    /// <summary>Below this speed, such as "100K", yt-dlp takes the download for throttled and asks the site again (<c>--throttled-rate</c>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValidationError), nameof(HasValidationError), nameof(CanSave))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string? _throttledRate;

    /// <summary>Several video streams may go into one file (<c>--video-multistreams</c>); needs a format string that asks for them.</summary>
    [ObservableProperty] private bool _videoMultistreams;

    /// <summary>Free formats (WebM, Opus) win over others of the same quality (<c>--prefer-free-formats</c>).</summary>
    [ObservableProperty] private bool _preferFreeFormats;

    /// <summary>Also list and download formats no player can open (<c>--allow-unplayable-formats</c>).</summary>
    [ObservableProperty] private bool _allowUnplayableFormats;

    /// <summary>Keep private fields, such as file names on this computer, in the .info.json (<c>--no-clean-infojson</c>).</summary>
    [ObservableProperty] private bool _keepFullInfoJson;

    /// <summary>Split an HLS stream at its ad breaks into formats of its own (<c>--hls-split-discontinuity</c>).</summary>
    [ObservableProperty] private bool _hlsSplitDiscontinuity;

    /// <summary>"Always simulate" also records the video in the download archive (<c>--force-write-archive</c>).</summary>
    [ObservableProperty] private bool _forceWriteArchive;

    [ObservableProperty] private string? _externalDownloader;
    [ObservableProperty] private string? _externalDownloaderArgs;

    /// <summary>An error from saving, such as a name already in use.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private bool _isSaving;

    public bool IsVideo => !AudioOnly;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    /// <summary>Why the values cannot be saved yet, or null.</summary>
    public string? ValidationError =>
        ProfileValidator.ValidateName(Name) is { } nameProblem && !string.IsNullOrEmpty(Name)
            ? nameProblem
            : FileNames.Error ?? ProfileValidator.ValidateCustomArguments(CustomArguments)
                ?? ProfileValidator.ValidateExtractorArguments(ExtractorArguments)
                ?? ProfileValidator.ValidateRemoveChapters(RemoveChapters)
                ?? ProfileValidator.ValidateFormatString(FormatString)
                ?? ProfileValidator.ValidateConcurrentFragments(ConcurrentFragments)
                ?? ProfileValidator.ValidatePostProcessorArguments(PostProcessorArguments)
                ?? NetworkArguments.DescribeLimits(SocketTimeoutSeconds, Retries, ExtractorRetries)
                ?? NetworkArguments.DescribeSourceAddressProblem(SourceAddress)
                ?? NetworkArguments.DescribeMismatch(new NetworkOptions
                {
                    SourceAddress = SourceAddress ?? string.Empty,
                    IpVersion = SelectedIpVersion?.Value ?? IpVersion.Any
                })
                ?? SubtitleArgs.DescribeFormatListProblem(SubtitleFormatList)
                ?? ProfileAdvancedOptions.DescribeProblem(ThrottledRate, SkipPlaylistAfterErrors)
                ?? PlaylistRange.Validate(PlaylistStart, PlaylistEnd, MaxNewDownloads, PlaylistItems);

    public bool HasValidationError => ValidationError != null;

    public bool CanSave => !IsSaving && ProfileValidator.ValidateName(Name) == null && ValidationError == null;

    /// <summary>The sample file name, with the chosen container or audio format.</summary>
    public string OutputTemplatePreview => FileNames.Preview;

    /// <summary>An empty profile.</summary>
    public void OpenNew()
    {
        _editing = null;
        _cloneSource = null;
        Fill(Defaults());
        Title = Loc.T("Settings.DownloadProfiles.NewProfile");
        Show("new");
    }

    /// <summary>The values of a new profile.</summary>
    private static DownloadProfile Defaults() => new()
    {
        Name = string.Empty,
        VideoQuality = "best",
        Format = "mp4",
        AudioFormat = "mp3",
        AudioQuality = "192",
        EmbedMetadata = true
    };

    /// <summary>
    /// Puts every option back to a new profile's; the name and description stay. Nothing is saved before Save, so
    /// Cancel takes it back.
    /// </summary>
    [RelayCommand]
    private void Reset()
    {
        _logger.LogInformation("User action: profile options reset to defaults in the editor: {Title}", Title);
        var defaults = Defaults();
        defaults.Name = Name;
        defaults.Description = Description;
        Fill(defaults);
        _wasReset = true;
        ErrorMessage = null;
    }

    /// <summary>A new profile with the settings of <paramref name="source"/>, named "… copy".</summary>
    public void OpenClone(DownloadProfile source)
    {
        _editing = null;
        _cloneSource = source;
        Fill(source);
        Name = Loc.F("ProfileEditor.CopyName", source.Name);
        Title = Loc.F("ProfileEditor.Clone", source.Name);
        Show($"clone of {source.Name} ({source.Id})");
    }

    /// <summary>Changes a user's own profile.</summary>
    public void OpenEdit(DownloadProfile profile)
    {
        _editing = profile;
        _cloneSource = null;
        Fill(profile);
        Title = Loc.F("ProfileEditor.Edit", profile.Name);
        Show($"edit of {profile.Name} ({profile.Id})");
    }

    private void Show(string what)
    {
        _wasReset = false;
        ErrorMessage = null;
        IsOpen = true;
        _logger.LogInformation("Profile editor opened: {What}", what);
    }

    private void Fill(DownloadProfile profile)
    {
        Name = profile.Name;
        Description = profile.Description;
        VideoQuality = string.IsNullOrWhiteSpace(profile.VideoQuality) ? "best" : profile.VideoQuality.TrimEnd('p', 'P');
        Container = string.IsNullOrWhiteSpace(profile.Format) ? "mp4" : profile.Format;
        AudioOnly = profile.AudioOnly;
        AudioFormat = string.IsNullOrWhiteSpace(profile.AudioFormat) ? "best" : profile.AudioFormat;
        AudioQuality = string.IsNullOrWhiteSpace(profile.AudioQuality) ? "best" : profile.AudioQuality;
        EmbedThumbnail = profile.EmbedThumbnail;
        EmbedMetadata = profile.EmbedMetadata;
        FileNames.Load(profile.GetFileNameRules());
        UpdatePreviewExtension();
        OnFileNamesChanged();
        ExternalDownloader = profile.ExternalDownloader;
        ExternalDownloaderArgs = profile.ExternalDownloaderArgs;
        CustomArguments = profile.CustomArguments;
        OnlyCustomArguments = profile.OnlyCustomArguments;
        ExtractorArguments = profile.ExtractorArguments;
        SubtitleMode = profile.SubtitleMode switch
        {
            ProfileSubtitleMode.None => NoSubtitles,
            ProfileSubtitleMode.Custom => CustomSubtitles,
            _ => SubtitlesFromSettings
        };
        AllSubtitleLanguages = profile.DownloadAllSubtitles;
        IncludeAutoGeneratedSubtitles = profile.IncludeAutoGeneratedSubtitles;
        SubtitleFormat = SubtitleArgs.Label(profile.SubtitleFormat ?? Models.SubtitleFormat.Best);
        SubtitleFormatList = profile.SubtitleFormatList;
        EmbedSubtitles = profile.EmbedSubtitles;
        var languages = profile.GetSubtitleLanguages();
        SubtitleLanguages.Fill(languages.Count > 0 ? languages : ["en"]);
        SponsorBlock = profile.SponsorBlockMode switch
        {
            SponsorBlockMode.Off => SponsorBlockOptions.OffLabel,
            SponsorBlockMode.Mark => SponsorBlockOptions.MarkLabel,
            SponsorBlockMode.Remove => SponsorBlockOptions.RemoveLabel,
            _ => SponsorBlockFromSettings
        };
        SplitChapters = profile.SplitChapters;
        RemoveChapters = profile.RemoveChapters;
        FormatString = profile.FormatString;
        RemuxChoices = ContainersWith(profile.RemuxVideo);
        RecodeChoices = ContainersWith(profile.RecodeVideo);
        RemuxVideo = string.IsNullOrWhiteSpace(profile.RemuxVideo) ? KeepFormat : profile.RemuxVideo.Trim();
        RecodeVideo = string.IsNullOrWhiteSpace(profile.RecodeVideo) ? KeepFormat : profile.RecodeVideo.Trim();
        ConvertThumbnails = string.IsNullOrWhiteSpace(profile.ConvertThumbnails) || ThumbnailChoices.All(c => c.Value != profile.ConvertThumbnails.Trim())
            ? ThumbnailsAsSettings
            : profile.ConvertThumbnails.Trim();
        ConcurrentFragments = profile.ConcurrentFragments;
        KeepVideo = profile.KeepVideo;
        SelectedFixup = FixupChoices.FirstOrDefault(c => c.Value == profile.FixupPolicy?.Trim()) ?? FixupChoices[0];
        PostProcessorArguments = profile.PostProcessorArguments;
        SocketTimeoutSeconds = profile.SocketTimeoutSeconds;
        Retries = profile.Retries;
        ExtractorRetries = profile.ExtractorRetries;
        SourceAddress = profile.SourceAddress;
        SelectedIpVersion = IpVersionChoices.FirstOrDefault(c => c.Value == profile.IpVersion) ?? IpVersionChoices[0];
        SelectedThumbnailPlacement = PlacementChoices.First(c => c.Value == profile.ThumbnailPlacement);
        SelectedDescriptionPlacement = PlacementChoices.First(c => c.Value == profile.DescriptionPlacement);
        SelectedInfoJsonPlacement = PlacementChoices.First(c => c.Value == profile.InfoJsonPlacement);
        SelectedSubtitlePlacement = PlacementChoices.First(c => c.Value == profile.SubtitlePlacement);
        BreakOnExisting = profile.BreakOnExisting;
        BreakOnReject = profile.BreakOnReject;
        SkipPlaylistAfterErrors = profile.SkipPlaylistAfterErrors;
        WritePlaylistMetafiles = profile.WritePlaylistMetafiles;
        ThrottledRate = profile.ThrottledRate;
        VideoMultistreams = profile.VideoMultistreams;
        PreferFreeFormats = profile.PreferFreeFormats;
        AllowUnplayableFormats = profile.AllowUnplayableFormats;
        KeepFullInfoJson = profile.KeepFullInfoJson;
        HlsSplitDiscontinuity = profile.HlsSplitDiscontinuity;
        ForceWriteArchive = profile.ForceWriteArchive;
        var range = PlaylistRange.Of(profile);
        PlaylistStart = range.Start;
        PlaylistEnd = range.End;
        MaxNewDownloads = range.MaxNew;
        PlaylistItems = range.Items;
        SelectedPlaylistOrder = PlaylistOrderChoices.FirstOrDefault(o => o.Order == profile.PlaylistOrder) ?? PlaylistOrderChoices[0];
    }

    /// <summary>
    /// "Keep the format", the usual containers, and a saved value that is not one of them (e.g. "aac>m4a/mkv" from an
    /// imported profile).
    /// </summary>
    private static List<FormChoice<string>> ContainersWith(string? saved)
    {
        List<FormChoice<string>> choices = [new(KeepFormat, Loc.T("Profile.KeepFormat")), .. Named(DownloadFormats.Containers)];
        if (!string.IsNullOrWhiteSpace(saved) && !DownloadFormats.Containers.Contains(saved.Trim()))
            choices.Add(new(saved.Trim(), saved.Trim()));
        return choices;
    }

    [RelayCommand]
    private void Cancel()
    {
        _logger.LogInformation("Profile editor closed without saving: {Title}", Title);
        IsOpen = false;
        ErrorMessage = null;
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        IsSaving = true;
        ErrorMessage = null;
        try
        {
            var profile = _editing != null ? Copy(_editing)
                : _cloneSource != null ? Copy(_cloneSource, asNew: true)
                : new DownloadProfile { Name = Name.Trim() };
            if (_wasReset)
                profile.Aria2Path = profile.StreamlinkPath = null;
            profile.Name = Name.Trim();
            profile.Description = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim();
            profile.VideoQuality = VideoQuality;
            profile.Format = Container;
            profile.AudioOnly = AudioOnly;
            profile.AudioFormat = AudioFormat;
            profile.AudioQuality = AudioQuality;
            profile.EmbedThumbnail = EmbedThumbnail;
            profile.EmbedMetadata = EmbedMetadata;
            profile.SetFileNameRules(FileNames.ToRules());
            profile.ExternalDownloader = string.IsNullOrWhiteSpace(ExternalDownloader) ? null : ExternalDownloader.Trim();
            profile.ExternalDownloaderArgs = string.IsNullOrWhiteSpace(ExternalDownloaderArgs) ? null : ExternalDownloaderArgs.Trim();
            profile.CustomArguments = string.IsNullOrWhiteSpace(CustomArguments) ? null : CustomArguments.Trim();
            profile.OnlyCustomArguments = OnlyCustomArguments;
            var extractorLines = ProfileValidator.PostProcessorLines(ExtractorArguments);
            profile.ExtractorArguments = extractorLines.Count == 0 ? null : string.Join("\n", extractorLines);
            profile.SubtitleMode = SubtitleMode switch
            {
                NoSubtitles => ProfileSubtitleMode.None,
                CustomSubtitles => ProfileSubtitleMode.Custom,
                _ => ProfileSubtitleMode.Settings
            };
            profile.DownloadAllSubtitles = AllSubtitleLanguages;
            profile.IncludeAutoGeneratedSubtitles = IncludeAutoGeneratedSubtitles;
            profile.SubtitleLanguages = SubtitleLanguages.Codes.Count == 0 ? null : string.Join(",", SubtitleLanguages.Codes);
            var format = SubtitleArgs.FromLabel(SubtitleFormat);
            profile.SubtitleFormat = format == Models.SubtitleFormat.Best ? null : format;
            profile.SubtitleFormatList = SubtitleArgs.NormalizeFormatList(SubtitleFormatList);
            profile.EmbedSubtitles = EmbedSubtitles;
            profile.SponsorBlockMode = SponsorBlock switch
            {
                SponsorBlockOptions.OffLabel => SponsorBlockMode.Off,
                SponsorBlockOptions.MarkLabel => SponsorBlockMode.Mark,
                SponsorBlockOptions.RemoveLabel => SponsorBlockMode.Remove,
                _ => null
            };
            profile.SplitChapters = SplitChapters;
            profile.RemoveChapters = string.IsNullOrWhiteSpace(RemoveChapters) ? null : RemoveChapters.Trim();
            profile.FormatString = string.IsNullOrWhiteSpace(FormatString) ? null : FormatString.Trim();
            profile.RemuxVideo = RemuxVideo == KeepFormat || string.IsNullOrWhiteSpace(RemuxVideo) ? null : RemuxVideo;
            profile.RecodeVideo = RecodeVideo == KeepFormat || string.IsNullOrWhiteSpace(RecodeVideo) ? null : RecodeVideo;
            profile.ConvertThumbnails = ConvertThumbnails == ThumbnailsAsSettings || string.IsNullOrWhiteSpace(ConvertThumbnails) ? null : ConvertThumbnails;
            profile.ConcurrentFragments = ConcurrentFragments;
            profile.KeepVideo = KeepVideo;
            profile.FixupPolicy = SelectedFixup?.Value;
            var postProcessorLines = ProfileValidator.PostProcessorLines(PostProcessorArguments);
            profile.PostProcessorArguments = postProcessorLines.Count == 0 ? null : string.Join("\n", postProcessorLines);
            profile.SocketTimeoutSeconds = SocketTimeoutSeconds;
            profile.Retries = Retries;
            profile.ExtractorRetries = ExtractorRetries;
            profile.SourceAddress = string.IsNullOrWhiteSpace(SourceAddress) ? null : SourceAddress.Trim();
            profile.IpVersion = SelectedIpVersion?.Value;
            profile.ThumbnailPlacement = SelectedThumbnailPlacement?.Value;
            profile.DescriptionPlacement = SelectedDescriptionPlacement?.Value;
            profile.InfoJsonPlacement = SelectedInfoJsonPlacement?.Value;
            profile.SubtitlePlacement = SelectedSubtitlePlacement?.Value;
            _logger.LogDebug("Profile options: KeepVideo={KeepVideo}, Fixup={Fixup}, PostProcessorLines={PostProcessorLines}, Timeout={Timeout}, Retries={Retries}, PageRetries={PageRetries}, OwnSourceAddress={OwnSourceAddress}, IpVersion={IpVersion}",
                profile.KeepVideo, profile.FixupPolicy ?? "(default)", postProcessorLines.Count, profile.SocketTimeoutSeconds, profile.Retries,
                profile.ExtractorRetries, profile.SourceAddress != null, profile.IpVersion?.ToString() ?? "(settings)");
            profile.BreakOnExisting = BreakOnExisting;
            profile.BreakOnReject = BreakOnReject;
            profile.SkipPlaylistAfterErrors = SkipPlaylistAfterErrors;
            profile.WritePlaylistMetafiles = WritePlaylistMetafiles;
            profile.ThrottledRate = string.IsNullOrWhiteSpace(ThrottledRate) ? null : ThrottledRate.Trim();
            profile.VideoMultistreams = VideoMultistreams;
            profile.PreferFreeFormats = PreferFreeFormats;
            profile.AllowUnplayableFormats = AllowUnplayableFormats;
            profile.KeepFullInfoJson = KeepFullInfoJson;
            profile.HlsSplitDiscontinuity = HlsSplitDiscontinuity;
            profile.ForceWriteArchive = ForceWriteArchive;
            _logger.LogDebug("Profile advanced yt-dlp options: {Options}", ProfileAdvancedOptions.Describe(profile));
            var range = PlaylistRange.Of(PlaylistStart, PlaylistEnd, MaxNewDownloads, PlaylistItems);
            profile.PlaylistStart = range.Start;
            profile.PlaylistEnd = range.End;
            profile.MaxNewDownloads = range.MaxNew;
            profile.PlaylistItems = range.Items;
            profile.PlaylistOrder = SelectedPlaylistOrder?.Order ?? PlaylistOrder.Normal;

            DownloadProfile saved;
            if (_editing == null)
            {
                saved = await _profiles.CreateProfileAsync(profile);
                _logger.LogInformation("Profile created: ProfileId={ProfileId}, Name={ProfileName}, Settings={Settings}, Subtitles={Subtitles}, SponsorBlock={SponsorBlock}, SplitChapters={SplitChapters}, RemoveChapters={RemoveChapters}, PlaylistRange={PlaylistRange}, PlaylistOrder={PlaylistOrder}, Format={Format}, Remux={Remux}, Recode={Recode}, Thumbnails={Thumbnails}, Fragments={Fragments}",
                    saved.Id, saved.Name, saved.GetDescription(), saved.SubtitleMode, saved.SponsorBlockMode?.ToString() ?? "app setting",
                    saved.SplitChapters, saved.RemoveChapters ?? "(none)", PlaylistRange.Of(saved).Describe(), saved.PlaylistOrder, saved.FormatString ?? "(quality)",
                    saved.RemuxVideo ?? "(none)", saved.RecodeVideo ?? "(none)", saved.ConvertThumbnails ?? "(settings)", saved.ConcurrentFragments?.ToString() ?? "(settings)");
            }
            else
            {
                profile.UpdatedAt = DateTime.UtcNow;
                saved = await _profiles.UpdateProfileAsync(profile);
                _logger.LogInformation("Profile saved: ProfileId={ProfileId}, Name={ProfileName}, Settings={Settings}, Subtitles={Subtitles}, SponsorBlock={SponsorBlock}, SplitChapters={SplitChapters}, RemoveChapters={RemoveChapters}, PlaylistRange={PlaylistRange}, PlaylistOrder={PlaylistOrder}, Format={Format}, Remux={Remux}, Recode={Recode}, Thumbnails={Thumbnails}, Fragments={Fragments}",
                    saved.Id, saved.Name, saved.GetDescription(), saved.SubtitleMode, saved.SponsorBlockMode?.ToString() ?? "app setting",
                    saved.SplitChapters, saved.RemoveChapters ?? "(none)", PlaylistRange.Of(saved).Describe(), saved.PlaylistOrder, saved.FormatString ?? "(quality)",
                    saved.RemuxVideo ?? "(none)", saved.RecodeVideo ?? "(none)", saved.ConvertThumbnails ?? "(settings)", saved.ConcurrentFragments?.ToString() ?? "(settings)");
            }

            IsOpen = false;
            if (OnSavedAsync != null)
                await OnSavedAsync(saved);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            ErrorMessage = Loc.Shown(ex.Message);
            _logger.LogWarning("Profile '{ProfileName}' was not saved: {Error}", Name, ex.Message);
        }
        catch (Exception ex)
        {
            ErrorMessage = Loc.F("ProfileEditor.TheProfileCouldNotBe", ex.Message);
            _logger.LogError(ex, "Saving profile '{ProfileName}' failed", Name);
        }
        finally
        {
            IsSaving = false;
        }
    }

    /// <summary>The saved values this dialog does not show; <paramref name="asNew"/> makes a new user profile.</summary>
    private static DownloadProfile Copy(DownloadProfile profile, bool asNew = false) => new()
    {
        Id = asNew ? 0 : profile.Id,
        Aria2Path = profile.Aria2Path,
        StreamlinkPath = profile.StreamlinkPath,
        Name = profile.Name,
        IsBuiltIn = !asNew && profile.IsBuiltIn,
        IsDefault = !asNew && profile.IsDefault,
        CreatedAt = asNew ? DateTime.UtcNow : profile.CreatedAt
    };
}
