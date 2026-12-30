using System;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Puts the settings of one Settings page back to how a new installation has them.
/// Only preferences are reset: imported VPN servers, installed versions, the welcome screen flag and the like are
/// records of what happened and stay as they are.
/// </summary>
/// <remarks>
/// Objects that services hold on to (clipboard, window, notifications, bandwidth, backups, updates) are changed in place, so the services
/// see the new values. Plain objects without change notifications (download, subtitle, proxy and Splunk settings)
/// are replaced by an updated copy, so that the Settings page shows the new values.
/// </remarks>
public static class SettingsDefaults
{
    /// <summary>The settings of a new installation. A settings file that names no language is older and keeps English.</summary>
    public static AppSettings NewInstallation() => new() { Language = LocalizationService.ComputersLanguage };

    public static void Reset(AppSettings settings, SettingsSection section)
    {
        var defaults = NewInstallation();
        switch (section)
        {
            case SettingsSection.General:
                settings.Language = defaults.Language;
                settings.Theme = defaults.Theme;
                settings.DarkMode = defaults.DarkMode;
                settings.UiLayout = defaults.UiLayout;
                settings.ConfirmBeforeDeleteVideo = defaults.ConfirmBeforeDeleteVideo;
                settings.ConfirmBeforeRemoveChannel = defaults.ConfirmBeforeRemoveChannel;
                settings.DeleteVideoFilesWithoutAsking = defaults.DeleteVideoFilesWithoutAsking;
                settings.DeleteChannelFilesWithoutAsking = defaults.DeleteChannelFilesWithoutAsking;
                settings.ConfirmBeforeClearQueue = defaults.ConfirmBeforeClearQueue;
                settings.ConfirmBeforeDeleteTagOrCollection = defaults.ConfirmBeforeDeleteTagOrCollection;
                settings.ConfirmBeforeDeleteRuleOrSchedule = defaults.ConfirmBeforeDeleteRuleOrSchedule;
                settings.ConfirmBeforeMoveVideos = defaults.ConfirmBeforeMoveVideos;
                settings.ContinuousScrollMode = defaults.ContinuousScrollMode;
                settings.EnableHoverPreview = defaults.EnableHoverPreview;
                settings.LibraryCardSize = defaults.LibraryCardSize;
                settings.LibrarySort = defaults.LibrarySort;
                settings.LibrarySortDescending = defaults.LibrarySortDescending;
                settings.PlaylistSort = defaults.PlaylistSort;
                settings.PlaylistSortDescending = defaults.PlaylistSortDescending;
                settings.AutoPlayNext = defaults.AutoPlayNext;
                settings.ShowNicknames = defaults.ShowNicknames;
                settings.LibraryShowFrames = defaults.LibraryShowFrames;
                settings.LibraryShowMarks = defaults.LibraryShowMarks;
                settings.RecentViewDays = defaults.RecentViewDays;
                settings.DragVideoFilePath = defaults.DragVideoFilePath;
                settings.DragVideoUrl = defaults.DragVideoUrl;
                settings.DragVideoName = defaults.DragVideoName;
                settings.DragThumbnailPath = defaults.DragThumbnailPath;
                settings.DragVideoMessages = defaults.DragVideoMessages;
                settings.DragSeparator = defaults.DragSeparator;
                settings.VideoPlayer = defaults.VideoPlayer;
                settings.ExternalPlayerPath = defaults.ExternalPlayerPath;
                settings.ExternalPlayerArguments = defaults.ExternalPlayerArguments;
                ResetClipboard(settings.ClipboardMonitor, defaults.ClipboardMonitor);
                ResetWindow(settings.Window, defaults.Window);
                ResetNotifications(settings.Notifications, defaults.Notifications);
                break;

            case SettingsSection.Downloads:
                settings.DownloadFolder = defaults.DownloadFolder;
                settings.MaxConcurrentDownloads = defaults.MaxConcurrentDownloads;
                settings.PerDomainConcurrentLimit = defaults.PerDomainConcurrentLimit;
                settings.DelayBetweenDownloadsMs = defaults.DelayBetweenDownloadsMs;
                settings.DelayBetweenDownloadsMaxMs = defaults.DelayBetweenDownloadsMaxMs;
                settings.Pacing = defaults.Pacing;
                settings.AutoResumeEnabled = defaults.AutoResumeEnabled;
                settings.QuitWhenDownloadsFinish = defaults.QuitWhenDownloadsFinish;
                settings.KeepPartialDownloads = defaults.KeepPartialDownloads;
                settings.Download = Change(settings.Download, download =>
                {
                    download.ExternalDownloader = defaults.Download.ExternalDownloader;
                    download.ExternalDownloaderArgs = defaults.Download.ExternalDownloaderArgs;
                    download.Aria2Path = defaults.Download.Aria2Path;
                    download.StreamlinkPath = defaults.Download.StreamlinkPath;
                    download.WriteThumbnail = defaults.Download.WriteThumbnail;
                    download.WriteInfoJson = defaults.Download.WriteInfoJson;
                    download.WriteDescription = defaults.Download.WriteDescription;
                    download.WriteComments = defaults.Download.WriteComments;
                    download.MaxComments = defaults.Download.MaxComments;
                    download.StoreComments = defaults.Download.StoreComments;
                    download.CheckComments = defaults.Download.CheckComments;
                    download.DownloadDubs = defaults.Download.DownloadDubs;
                    download.AudioTracks = defaults.Download.AudioTracks;
                    download.AudioLanguages = defaults.Download.AudioLanguages;
                    download.EmbedThumbnail = defaults.Download.EmbedThumbnail;
                    download.EmbedMetadata = defaults.Download.EmbedMetadata;
                    download.ConcurrentFragments = defaults.Download.ConcurrentFragments;
                    download.ThumbnailPlacement = defaults.Download.ThumbnailPlacement;
                    download.DescriptionPlacement = defaults.Download.DescriptionPlacement;
                    download.InfoJsonPlacement = defaults.Download.InfoJsonPlacement;
                    download.SubtitlePlacement = defaults.Download.SubtitlePlacement;
                    download.IgnoreNotFoundErrors = defaults.Download.IgnoreNotFoundErrors;
                    download.IgnoreCopyrightErrors = defaults.Download.IgnoreCopyrightErrors;
                    download.IgnoreAgeRestrictedErrors = defaults.Download.IgnoreAgeRestrictedErrors;
                    download.IgnoredMessages = defaults.Download.IgnoredMessages;
                    download.IgnoredMessagesAreRegex = defaults.Download.IgnoredMessagesAreRegex;
                    download.FormatListingArguments = defaults.Download.FormatListingArguments;
                    download.SubtitleListingArguments = string.Empty;
                    download.NoOverwrites = defaults.Download.NoOverwrites;
                    download.UseServerFileTime = defaults.Download.UseServerFileTime;
                    download.InternetShortcut = defaults.Download.InternetShortcut;
                    // Drop zones are made by the user, like download profiles: a reset keeps them
                    download.FileNames = defaults.Download.FileNames.Clone();
                    download.UseDownloadArchive = defaults.Download.UseDownloadArchive;
                    download.DownloadArchivePath = defaults.Download.DownloadArchivePath;
                    download.ArchivePlace = defaults.Download.ArchivePlace;
                    download.ArchiveOutsideLibrary = defaults.Download.ArchiveOutsideLibrary;
                });
                break;

            case SettingsSection.Quality:
                settings.PreferredQuality = defaults.PreferredQuality;
                settings.Download = Change(settings.Download, download =>
                {
                    download.HighestResolution = defaults.Download.HighestResolution;
                    download.SponsorBlockMode = defaults.Download.SponsorBlockMode;
                    download.SponsorBlockCategories = [.. defaults.Download.SponsorBlockCategories];
                });
                break;

            case SettingsSection.Subtitles:
                settings.Subtitle = defaults.Subtitle;
                settings.Download = Change(settings.Download, download => download.WriteSubtitles = defaults.Subtitle.AutoDownload);
                break;

            case SettingsSection.Subscriptions:
                settings.SubscriptionPollingIntervalMinutes = defaults.SubscriptionPollingIntervalMinutes;
                settings.SubscriptionBackgroundChecks = defaults.SubscriptionBackgroundChecks;
                settings.StopCheckAfterKnownVideos = defaults.StopCheckAfterKnownVideos;
                settings.StopPlaylistCheckAfterKnownVideos = defaults.StopPlaylistCheckAfterKnownVideos;
                settings.CountFilteredVideosAsKnown = defaults.CountFilteredVideosAsKnown;
                settings.TrackRemovedVideos = defaults.TrackRemovedVideos;
                settings.TrackRemovedWithinDays = defaults.TrackRemovedWithinDays;
                settings.BatchStopAfterVideos = defaults.BatchStopAfterVideos;
                settings.BatchStopAfterSize = defaults.BatchStopAfterSize;
                settings.BatchStopSizeUnit = defaults.BatchStopSizeUnit;
                settings.BatchStopAfterMinutes = defaults.BatchStopAfterMinutes;
                settings.Livestreams = defaults.Livestreams;
                break;

            case SettingsSection.Network:
                settings.Download = Change(settings.Download, download =>
                {
                    download.CookiesFromBrowser = defaults.Download.CookiesFromBrowser;
                    download.BrowserProfile = defaults.Download.BrowserProfile;
                    download.CookiesKeyring = defaults.Download.CookiesKeyring;
                });
                ResetBandwidth(settings.Bandwidth, defaults.Bandwidth);
                settings.Proxy = defaults.Proxy;
                settings.Network = defaults.Network;
                settings.Mirror = defaults.Mirror;
                settings.VpnCountries = defaults.VpnCountries;
                // Only the typed ones go: the imported servers stay, and routes are chosen from this list
                settings.VpnGateways = VpnRoutes.ManagedGateways(settings);
                settings.OtherLogins = defaults.OtherLogins;
                break;

            case SettingsSection.Library:
                settings.Backup.Mode = defaults.Backup.Mode;
                settings.Backup.KeepCount = defaults.Backup.KeepCount;
                settings.WarnBelowFreeGb = defaults.WarnBelowFreeGb;
                settings.PauseDownloadsBelowFreeGb = defaults.PauseDownloadsBelowFreeGb;
                settings.EmptyTemporaryOnExit = defaults.EmptyTemporaryOnExit;
                settings.OpenTemporaryOnExit = defaults.OpenTemporaryOnExit;
                settings.MoveFilesWithLibraryFolder = defaults.MoveFilesWithLibraryFolder;
                settings.CsvSeparator = defaults.CsvSeparator;
                settings.FileMatchMethod = defaults.FileMatchMethod;
                settings.FileMatchCharacters = defaults.FileMatchCharacters;
                settings.Clips = defaults.Clips;
                settings.AutoDeleteEnabled = defaults.AutoDeleteEnabled;
                settings.AutoDeleteOlderThanDays = defaults.AutoDeleteOlderThanDays;
                settings.AutoDeleteOnlyWatched = defaults.AutoDeleteOnlyWatched;
                settings.AutoDeleteKeepFavorites = defaults.AutoDeleteKeepFavorites;
                settings.AutoDeleteAfterDownloads = defaults.AutoDeleteAfterDownloads;
                settings.AutoDeleteCountFromUploadDate = defaults.AutoDeleteCountFromUploadDate;
                settings.AutoDeleteRemoveFromLibraryOnly = defaults.AutoDeleteRemoveFromLibraryOnly;
                break;

            case SettingsSection.Tools:
                settings.YtDlpPath = defaults.YtDlpPath;
                settings.FilterYtDlpOptions = defaults.FilterYtDlpOptions;
                settings.FFmpegPath = defaults.FFmpegPath;
                settings.JavaScriptRuntime = defaults.JavaScriptRuntime;
                settings.JavaScriptRuntimePath = defaults.JavaScriptRuntimePath;
                settings.Update.CheckForUpdatesOnStartup = defaults.Update.CheckForUpdatesOnStartup;
                settings.Update.AutoUpdateYtDlp = defaults.Update.AutoUpdateYtDlp;
                settings.Update.UpdateYtDlpBeforeDownloads = defaults.Update.UpdateYtDlpBeforeDownloads;
                settings.Update.CheckForAppUpdatesOnStartup = defaults.Update.CheckForAppUpdatesOnStartup;
                settings.Update.IncludePrereleases = defaults.Update.IncludePrereleases;
                break;

            case SettingsSection.Advanced:
                settings.LogLevel = defaults.LogLevel;
                settings.LogDownloaderCommands = defaults.LogDownloaderCommands;
                settings.LogDownloaderOutput = defaults.LogDownloaderOutput;
                settings.LogDownloaderErrors = defaults.LogDownloaderErrors;
                settings.LogDownloaderMetadata = defaults.LogDownloaderMetadata;
                settings.LogDownloaderProgress = defaults.LogDownloaderProgress;
                settings.LogDownloaderFullCommands = defaults.LogDownloaderFullCommands;
                settings.LogDownloaderFullOutput = defaults.LogDownloaderFullOutput;
                settings.LogDownloaderFullErrors = defaults.LogDownloaderFullErrors;
                settings.LogDownloaderLeaveOutJson = defaults.LogDownloaderLeaveOutJson;
                settings.LogDownloaderLeaveOutProgress = defaults.LogDownloaderLeaveOutProgress;
                settings.TerminalCommands = defaults.TerminalCommands;
                settings.TerminalOutput = defaults.TerminalOutput;
                settings.TerminalCheckErrors = defaults.TerminalCheckErrors;
                settings.TerminalDownloadErrors = defaults.TerminalDownloadErrors;
                settings.TerminalLeaveOutJson = defaults.TerminalLeaveOutJson;
                settings.TerminalLeaveOutProgress = defaults.TerminalLeaveOutProgress;
                settings.Splunk = defaults.Splunk;
                settings.Download = Change(settings.Download, download => download.SponsorBlockApiUrl = defaults.Download.SponsorBlockApiUrl);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(section), section, "There is no such Settings page");
        }
    }

    /// <summary>Every page back to its defaults.</summary>
    public static void ResetAll(AppSettings settings)
    {
        foreach (var section in Enum.GetValues<SettingsSection>())
        {
            Reset(settings, section);
        }
    }

    private static DownloadSettings Change(DownloadSettings? current, Action<DownloadSettings> change)
    {
        var copy = current?.Clone() ?? new DownloadSettings();
        change(copy);
        return copy;
    }

    private static void ResetClipboard(ClipboardMonitorSettings target, ClipboardMonitorSettings defaults)
    {
        target.Enabled = defaults.Enabled;
        target.AutoAddToQueue = defaults.AutoAddToQueue;
        target.ContinuousMonitoring = defaults.ContinuousMonitoring;
        target.PollingIntervalSeconds = defaults.PollingIntervalSeconds;
        target.NotificationStyle = defaults.NotificationStyle;
        target.NotificationTimeoutSeconds = defaults.NotificationTimeoutSeconds;
        target.ShowPreviewInfo = defaults.ShowPreviewInfo;
        target.AutoSubscribeToChannels = defaults.AutoSubscribeToChannels;
        target.IgnoreDuplicates = defaults.IgnoreDuplicates;
    }

    /// <summary>The tray choices; whether the "still running in the tray" notice was shown is a record and stays.</summary>
    private static void ResetWindow(WindowSettings target, WindowSettings defaults)
    {
        target.ShowTrayIcon = defaults.ShowTrayIcon;
        target.MinimizeToTray = defaults.MinimizeToTray;
        target.CloseToTray = defaults.CloseToTray;
        target.StartWithSystem = defaults.StartWithSystem;
    }

    private static void ResetNotifications(NotificationSettings target, NotificationSettings defaults)
    {
        target.Enabled = defaults.Enabled;
        target.DownloadFinished = defaults.DownloadFinished;
        target.DownloadFailed = defaults.DownloadFailed;
        target.NewVideos = defaults.NewVideos;
        target.BackupFailed = defaults.BackupFailed;
        target.Livestreams = defaults.Livestreams;
        target.Storage = defaults.Storage;
        target.OnlyWhenInBackground = defaults.OnlyWhenInBackground;
    }

    private static void ResetBandwidth(BandwidthSettings target, BandwidthSettings defaults)
    {
        target.LimitEnabled = defaults.LimitEnabled;
        target.LimitKbps = defaults.LimitKbps;
        target.LimitIsForAllDownloads = defaults.LimitIsForAllDownloads;
        target.ScheduleEnabled = defaults.ScheduleEnabled;
        target.TimedLimitsEnabled = defaults.TimedLimitsEnabled;
        target.ScheduleStart = defaults.ScheduleStart;
        target.ScheduleEnd = defaults.ScheduleEnd;
        target.ScheduleDays = defaults.ScheduleDays;
        target.TimedLimitSpeed = defaults.TimedLimitSpeed;
        target.TimedLimitKbps = defaults.TimedLimitKbps;
        target.TimedMaxConcurrentDownloads = defaults.TimedMaxConcurrentDownloads;
    }
}
