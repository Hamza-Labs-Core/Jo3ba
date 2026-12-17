# Tartube feature parity

What Jo3ba does compared with [Tartube](https://github.com/axcore/tartube), checked against the code of **0.3.49-beta**.

## Summary

**146 Tartube features checked: 115 Done (79%), 22 Partial, 9 Missing.**

| Area | Features | Done | Partial | Missing | Done % |
|---|---:|---:|---:|---:|---:|
| [Downloading](#downloading) | 46 | 40 | 6 | 0 | 87% |
| [Subscriptions, channels and playlists](#subscriptions-channels-and-playlists) | 21 | 15 | 4 | 2 | 71% |
| [Library and organisation](#library-and-organisation) | 27 | 21 | 2 | 4 | 78% |
| [Search](#search) | 7 | 6 | 1 | 0 | 86% |
| [Scheduling and automation](#scheduling-and-automation) | 11 | 8 | 2 | 1 | 73% |
| [Playback](#playback) | 6 | 6 | 0 | 0 | 100% |
| [Import and export](#import-and-export) | 7 | 4 | 2 | 1 | 57% |
| [Settings](#settings) | 12 | 8 | 4 | 0 | 67% |
| [System integration](#system-integration) | 9 | 7 | 1 | 1 | 78% |
| **Total** | **146** | **115** | **22** | **9** | **79%** |

### Most important gaps

Ranked by how much someone who uses Tartube every day would miss each one.

| # | Gap | IDs |
|---|---|---|
| 1 | No option to shut down the computer or quit the app when downloads or a scheduled run finish. | SC10 |
| 2 | There's no Temporary folder for videos to watch once and then remove. | LI25 |
| 3 | Auto-delete works by age only; there's no "keep the newest N". | SC8 |
| 4 | A channel's playlists, shorts and streams tabs can't be added automatically. | SU17 |
| 5 | A channel or folder can't be hidden. | SU16 |
| 6 | Downloaded comments can't be viewed in the app. | LI26 |
| 7 | Formats are listed as read-only text you can't pick from, and nothing lists subtitles before downloading. | DL29 |
| 8 | Ticked channels drive checks only; there's no "Download Selected". | SU10 |
| 9 | No sound when downloads finish. | SY9 |

Also notable: there's no RSS feed export (IE7); and there's no thumbnail or font size setting (LI27).

### Needs confirming

**Importing `tartube.db` directly may fail.** The import runs `tools/convert_tartube_db.py` with Python 3 and passes it the path of a JSON file (`TartubeImportCoordinator.ConvertTartubeDbToJsonAsync`). The script treats that argument as an output folder and writes one JSON file per channel into it. The import then checks for a single file at that path, finds a folder, and stops with "Conversion completed but output file not found". No test covers this. Run a real import to confirm it. If confirmed, it's the biggest gap for a Tartube user, because the import is how they move over.

### How this was checked

- **Source of truth.** Each feature was checked in `src/MakeItOffline`: the service that does the work, the view or menu that reaches it, and a test in `tests/MakeItOffline.Tests` where there is one. `CHANGELOG.md` was used only to find where to look.
- **Statuses.**
  - **Done:** working code that a user can reach from the UI, or that runs on its own.
  - **Partial:** works, but something a Tartube user would expect is missing (named in the table).
  - **Missing:** no code, or code nothing in the UI reaches.
- **Feature list.** Built from the earlier Tartube analysis in this repo (formerly `FEATURES.md`), plus features of Tartube 2.5 that analysis left out, such as chapter splitting, renaming, hide and "don't check" flags, the Temporary folder, shut down when finished, and the completion sound.
- **Differences from the earlier `docs/feature-parity-report.md`.** That report, now replaced by this page, claimed 132 of 132 Done. It counted several features that aren't there or work differently:
  - "Download Selected" for ticked subscriptions: no such command.
  - Regex search: none.
  - Ctrl+K "command search": it only focuses the video search box.
  - Archived, Livestreams and Temporary views: not reachable, or not built.
  - A proxy list: there was none then. It was added later (DL20).
  - Playlist order: kept in the order the app found the videos, not yt-dlp's playlist index.

Paths below are relative to `src/MakeItOffline/`. `tests/.../` means `tests/MakeItOffline.Tests/` and its subfolders.

---

## Downloading

| ID | Feature | Status | Evidence | Missing / notes |
|---|---|---|---|---|
| DL1 | Single video from YouTube and other yt-dlp sites | Done | `Services/DownloadService.cs`; Add Download dialog in `Views/MainWindow.axaml` | |
| DL2 | Whole playlist | Done | `Services/PlaylistInfoService.cs`; `DownloadPlaylistCommand` in `Views/QueueView.axaml`; `tests/.../QueueViewModelTests.cs` | |
| DL3 | Whole channel | Done | Check, then **Download All** in Subscriptions (`ViewModels/SubscriptionsViewModel.cs`) | |
| DL4 | Quality and resolution choice | Done | `DownloadService.GetFormatForQuality`; Settings → Quality & formats; profile editor | |
| DL5 | Container, audio-only and audio format | Done | `DownloadService.cs` (extract audio, merge format); `Views/Settings/ProfileEditorDialog.axaml`; `tests/.../DownloadProfileTests.cs` | Only through a download profile. Containers: mp4, mkv, webm. |
| DL6 | Custom format string and extra yt-dlp arguments | Partial | `ApplyCustomArguments`; profile editor; `tests/.../ProfileValidatorTests.cs` | Extra arguments work. There's no field for a free-form format string, so `-f` must go in the extra arguments. |
| DL7 | Queue with priorities and reordering | Done | `Services/DownloadQueueManager.cs`; priority, Move Up/Down/Top/Bottom in `Views/QueueView.axaml`; `tests/.../QueueContextMenuTests.cs` | |
| DL8 | Queue survives restarts, auto-resume | Done | `DownloadQueueManager.LoadPersistedQueueAsync`; `tests/.../DownloadQueueManagerTests.cs` | |
| DL9 | Pause, resume, cancel, retry (one or all) | Done | Queue buttons and context menu; `tests/.../QueueViewModelTests.cs` | "Cancel all" is Stop queue or Clear. |
| DL10 | Resume partial files | Done | `--continue`, one fresh retry after HTTP 416 (`DownloadService.cs`); `tests/.../DownloadServiceTests.cs` | |
| DL11 | Concurrent and per-site limits | Done | `Services/DownloadThrottleService.cs`; Settings → Downloads; `tests/.../DownloadThrottleServiceTests.cs` | |
| DL12 | Speed limit | Done | `Models/BandwidthSettings.cs` (`--limit-rate`); Settings → Network; `tests/.../BandwidthSettingsTests.cs` | |
| DL13 | Alternative limits at certain hours | Partial | `BandwidthSettings.ScheduleStart/End`; Settings → Network | The window turns the one limit on or off; there's no second speed. It's checked only when a download starts. |
| DL14 | Save thumbnail, `.info.json`, `.description` | Done | `DownloadService.cs`; Settings → Downloads; `tests/.../DownloadCompanionFilesTests.cs` | |
| DL15 | Subtitles: languages, auto-generated, format, embed | Done | `ApplySubtitleArgs`; Settings → Subtitles; profile override; `tests/.../SubtitleSettingsTests.cs` | |
| DL16 | Embed thumbnail and metadata | Partial | Profile editor (`EmbedThumbnail`, `EmbedMetadata`) | Profile only; there's no global setting. |
| DL17 | Cookies from a browser or a cookies file | Done | `CookiesFromBrowser`; `Services/BrowserDetector.cs`; Settings → Network; `tests/.../CookiesFileFinderTests.cs` | A cookies file is set per site login. |
| DL18 | Site logins (user name and password) | Done | `Services/CredentialService.cs` (OS secret store); passed in a temporary yt-dlp config file; `Views/Settings/SiteLoginsPanel.axaml`; `tests/.../DownloadServiceAuthTests.cs` | |
| DL19 | Proxy (HTTP, HTTPS, SOCKS4/5) | Done | `Models/ProxySettings.cs`; Settings → Network; `tests/.../DownloadServiceProxyTests.cs` | |
| DL20 | Proxy list, rotated when one is blocked | Done | `Models/ProxyList.cs`, `Services/ProxyRotator.cs`, `DownloadService.DownloadThroughProxyListAsync`; Settings → Network → Proxy mode; `tests/.../DownloadProxyListTests.cs`, `ProxyRotatorTests.cs` | Each new download takes the next proxy. A blocked, rate-limited or dead proxy rests (10 min, 30 min, 2 h) and the download moves to the next one without using up an attempt. Downloads on a VPN route don't use the list. Subscription checks don't use any proxy. |
| DL21 | Socket timeout, retries, source address, IPv4/IPv6 | Done | `Models/NetworkOptions.cs`, `Services/NetworkArguments.cs`; Settings → Network → Advanced: timeouts, retries and IP; `tests/.../NetworkArgumentsTests.cs` | Global only: a profile sets its own through extra arguments, which win. Through a VPN route the route's short limits are used. |
| DL22 | Update yt-dlp from the app | Done | `Services/UpdateService.cs`; Settings → Tools & updates; `tests/.../UpdateServiceTests.cs` | |
| DL23 | Install or update FFmpeg | Done | `Services/FFmpegInstallerService.cs`; Settings → Tools & updates; `tests/.../FFmpegInstallerServiceTests.cs` | |
| DL24 | Choose the downloader (yt-dlp, youtube-dl, forks) and its path | Partial | Presets and custom path in Settings → Tools & updates | The command line always uses yt-dlp-only options, so youtube-dl and yt-dlc will likely fail. |
| DL25 | Livestreams: detect, wait, record, notify | Done | `Services/LivestreamMonitorService.cs`, `Services/LiveRecording.cs`; Settings → Subscriptions; `tests/.../LivestreamMonitorServiceTests.cs` | |
| DL26 | SponsorBlock (mark or remove) | Done | `DownloadService.cs`; Settings → Quality & formats, per profile; `tests/.../DownloadSponsorBlockTests.cs` | Needs FFmpeg. |
| DL27 | Download comments | Done | `--write-comments`; Settings → Downloads; `tests/.../CommentsAndExportTests.cs` | Saved in `.info.json`; there's no viewer (LI26). |
| DL28 | Live chat as a subtitle track | Done | `Models/SubtitleSettings.cs`; Settings → Subtitles; `tests/.../LiveChatSubtitleTests.cs` | |
| DL29 | List formats and subtitles before downloading | Partial | `Services/FormatListingService.cs`; **List Formats** in Add Download; `tests/.../FormatListingServiceTests.cs` | Formats are read-only text you can't pick from. Nothing in the UI lists subtitles. |
| DL30 | Refresh metadata without downloading again | Done | `Services/MetadataRefreshService.cs`; Library menus; `tests/.../MetadataRefreshServiceTests.cs` | |
| DL31 | Stop a check after N known videos | Partial | `Services/KnownVideoLimit.cs`; Settings → Subscriptions; `tests/.../KnownVideoLimitTests.cs` | Channels only, not playlists. |
| DL32 | yt-dlp download archive | Done | `--download-archive`; Settings → Downloads; `tests/.../DownloadArchiveTests.cs` | |
| DL33 | External downloaders (aria2c, streamlink) | Done | `Services/ExternalDownloaderDetector.cs`; Settings → Downloads, per profile | Streamlink falls back to yt-dlp when a login or clip is set. |
| DL34 | Classic mode (save to a folder, not the library) | Done | `SkipLibrary` in `DownloadService.cs`; option in Add Download | |
| DL35 | Clips and time ranges | Done | `--download-sections`; Add Download; `tests/.../DownloadSectionParserTests.cs` | One range per download. |
| DL36 | Split by chapters, remove chapters or slices | Done | `DownloadService.ApplyChapterOptions`; Settings → Quality & formats → profile → Chapters; `tests/.../DownloadChapterTests.cs` | Per profile. Split into chapters saves one file per chapter in a `<title> - chapters` folder next to the video; the video stays whole and is the library item. Remove chapters matching cuts chapters by title or time range. SponsorBlock "Remove segments" cuts slices (DL26). Needs FFmpeg. |
| DL37 | Dubbed and extra audio tracks | Done | `DownloadService.DownloadDubsAsync`; Settings → Downloads; `tests/.../DownloadServiceTests.cs` | |
| DL38 | Clipboard URL monitoring | Done | `Services/ClipboardMonitorService.cs`; Settings → General; `tests/.../ClipboardMonitorServiceTests.cs` | |
| DL39 | Many URLs at once, URL list from a file | Done | `Services/BatchImportService.cs`; Queue → Import file, Add multiple; `tests/.../BatchImportServiceTests.cs` | |
| DL40 | Duplicate download warning | Done | `Services/DuplicateDetectionService.cs`; Download anyway / Skip; `tests/.../DuplicateWarningTests.cs` | |
| DL41 | Download a video again | Done | `ReDownloadSelectedCommand` in Library; `tests/.../LibraryViewModelBatchTests.cs` | |
| DL42 | Progress, per-job output, errors list | Done | Queue → Downloads, Operations, Terminal, Errors; `Services/SpeedMeter.cs`; `tests/.../QueueErrorsTabTests.cs` | |
| DL43 | Merge or repair split video and audio downloads | Done | Automatic MKV re-merge in `DownloadService.cs`; Library → Tools → Repair Split (`Services/SplitDownloadRepairService.cs`); `tests/.../SplitDownloadRepairServiceTests.cs` | |
| DL44 | Playlist range: items N to M, at most N new videos | Done | `Models/PlaylistRange.cs`; `SubscriptionService` (`--playlist-start`/`--playlist-end`); **Playlist range…** in a channel's or playlist's menu; profile editor → Playlist range; `tests/.../PlaylistRangeTests.cs`, `SubscriptionPlaylistRangeTests.cs` | Per channel or playlist, else from its download profile, like Tartube's per-object options. "At most N new videos" stops a check after N new videos; later checks take the rest. |
| DL45 | Wait between downloads and between requests | Done | `DownloadThrottleService` (fixed or random pause); `Services/PacingArguments.cs` (`--sleep-requests`, `--sleep-interval`, `--max-sleep-interval`); Settings → Downloads; `tests/.../PacingArgumentsTests.cs` | Global; a profile's extra arguments win over the yt-dlp waits. |
| DL46 | Restart stalled downloads | Done | `DownloadService.RunStallWatchedAsync`; Settings → Downloads → Restart stalled downloads; `tests/.../DownloadStallRestartTests.cs` | On by default (Tartube: off): 5 minutes without progress, at most 3 restarts, then Failed. The part file is kept and resumed. Downloads on a VPN route switch route instead; live recordings and external downloaders are not watched. |

## Subscriptions, channels and playlists

| ID | Feature | Status | Evidence | Missing / notes |
|---|---|---|---|---|
| SU1 | Subscribe by URL, several at once | Done | `Services/SubscriptionService.cs`; **+ Add**; `tests/.../SubscriptionServiceAddManyTests.cs` | |
| SU2 | Check for new videos (one, all, ticked) without downloading | Done | Check, Check All, Check Selected; `tests/.../CheckAllParallelAndCancelTests.cs` | |
| SU3 | Auto-download new videos | Done | `Services/AutoDownloadService.cs`; per-row toggle; `tests/.../RuleApplyTests.cs` | |
| SU4 | Unsubscribe or remove from the library (files kept) | Done | `Data/LibraryRemoval.cs`; row menu; `tests/.../LibraryRemovalTests.cs` | |
| SU5 | Several URLs per channel | Done | `Channel.ExtraUrls`; **Edit URLs…** | Channels only. |
| SU6 | Own or shared download folder, open folder | Done | **Download folder…**, **Open folder**; `tests/.../SubscriptionDownloadFolderTests.cs` | |
| SU7 | Move misplaced videos into their channel folder | Done | `Data/MisplacedVideoMover.cs`; `tests/.../MisplacedVideoMoverTests.cs` | |
| SU8 | Download options per channel or playlist | Done | Download profile and VPN route per row; `tests/.../SubscriptionsProfileTests.cs` | |
| SU9 | Favourite channels | Partial | `Channel.IsFavorite`; `tests/.../FavouriteChannelTests.cs` | Channels only, not playlists or folders. |
| SU10 | Tick channels for a run, save the set | Partial | Row checkboxes, Check Selected, saved check profiles | Ticks drive checks only; there's no "Download Selected". |
| SU11 | Convert a channel to a playlist and back | Done | `Services/SubscriptionConversionService.cs`; `tests/.../SubscriptionConversionTests.cs` | |
| SU12 | Channel details, avatar, banner, statistics | Done | `Services/ChannelAvatarService.cs`; **Details…**; `tests/.../ChannelAvatarServiceTests.cs` | Playlists have no Details dialog. |
| SU13 | Playlist order kept | Partial | `PlaylistVideo.Position` in `Data/Repositories/PlaylistRepository.cs` | Kept in the order videos were found, not yt-dlp's playlist index, so later reordering on the site isn't followed. |
| SU14 | Rename a channel or playlist | Done | `Data/LibraryRename.cs`, `Channel.CustomName`, `Playlist.CustomName`; **Rename…** in Subscriptions and the Library sidebar, `F2`; `tests/.../LibraryRenameTests.cs` | The new name shows in the app only. Checks keep the name on the site, and folders on disk keep their names. |
| SU15 | "Don't check" / "don't download" flags | Done | `Services/SubscriptionSwitches.cs`; row menu, Details and a row label; `tests/.../SubscriptionSwitchesViewModelTests.cs` | Its own Check still runs with "Don't check" on. Tartube's flags come in with the import. |
| SU16 | Hide a channel or folder | Missing | | |
| SU17 | Add a channel's playlists or tabs (shorts, streams) | Missing | | A `/shorts` or `/streams` URL can be added by hand with Edit URLs. |
| SU18 | Export subscriptions (OPML, URL list) | Done | `Services/Import/SubscriptionListExporter.cs`; Subscriptions **Export…**; `tests/.../SubscriptionListExporterTests.cs` | YouTube feeds in OPML. Both files read back through **Import…**. |
| SU19 | Import subscriptions (Takeout CSV, OPML, URL list) | Done | `Services/Import/SubscriptionListParser.cs`; **Import…**; `tests/.../SubscriptionListParserTests.cs` | |
| SU20 | Mark a channel's videos downloaded or not | Partial | `Services/VideoStateService.cs`; Library sidebar menu; `tests/.../MarkDownloadedTests.cs` | Only "Mark all as downloaded", channels only. |
| SU21 | Find a channel's files already on disk | Done | Scan, Scan All (`ViewModels/SubscriptionsViewModel.FileScan.cs`) | |

## Library and organisation

| ID | Feature | Status | Evidence | Missing / notes |
|---|---|---|---|---|
| LI1 | Database of videos, channels, playlists with metadata | Done | EF Core + SQLite, `Data/MakeItOfflineDbContext.cs`, `Models/Data/Video.cs`; `tests/.../VideoRepositoryTests.cs` | |
| LI2 | List and thumbnail grid, details panel | Done | `Views/LibraryView.axaml` (Gallery/List, Inspector); `tests/.../LibraryViewModelTests.cs` | |
| LI3 | Large libraries | Partial | Keyset paging, `LibraryViewModel.ContinuousScroll.cs`; `tests/.../LargeLibraryTests.cs` | The list view is virtualised; the grid and continuous scroll use a non-virtualised wrap panel that keeps growing. |
| LI4 | Nested folders, drag videos into them | Done | `Models/Data/Folder.cs` (`ParentFolderId`); `Views/LibraryView.DragDrop.cs`; `tests/.../FolderTreeDragAndSourcesTests.cs` | Folders group videos in the app; files on disk don't move. |
| LI5 | System folders (New, Recent, Waiting, Bookmarks, Favourites, Unsorted, Missing, Livestreams, Archived) | Done | `ViewModels/SystemViewItem.cs`: All, Not downloaded, New, Continue watching, Watch later, Bookmarks, Favorites, Unwatched, Recent, Unsorted, Missing, Livestreams, Archived, each with a count; `tests/.../ArchivedLivestreamsAndRegexTests.cs` | Livestreams lists upcoming and live streams, like Tartube. The Temporary folder is LI25. |
| LI6 | Mark new, watched, unwatched; mark all not new | Done | Library menus; `tests/.../VideoMarksTests.cs` | |
| LI7 | Favourites, bookmarks, watch later | Done | Library menus and heart toggle; `tests/.../VideoMarksTests.cs` | |
| LI8 | Archive a video (keep from auto-delete) | Done | `ArchiveCommand`; Archived view; `tests/.../VideoRepositoryArchiveTests.cs` | |
| LI9 | Tags and collections | Done | Organize drawer, video menus; `tests/.../LibraryViewModelTagsAndCollectionsTests.cs` | |
| LI10 | Mark videos downloaded or not downloaded | Done | Library menus and batch bar; `tests/.../MarkDownloadedTests.cs` | |
| LI11 | Video properties | Done | `Views/VideoInfoDialog.axaml` | Read-only; no test. |
| LI12 | Open folder, open in browser, copy URL | Done | Library menus; Copy URL in the info dialog | |
| LI13 | Delete videos, with or without the file | Done | `Services/LibraryVideoRemover.cs`, `Services/FileTrash.cs`; row button, video menu, Delete key and **Remove…** in select mode; `tests/.../LibraryVideoRemoverTests.cs`, `tests/.../LibraryViewModelBatchTests.cs` | The question offers **Remove from library** or **Remove and delete files**, with the file count and size. Files go to the Recycle Bin or Trash where the system allows. |
| LI14 | Actions on a selection (re-download, mark, move, export) | Done | Library batch bar; `tests/.../LibraryViewModelBatchTests.cs` | |
| LI15 | Add already-downloaded files from disk | Done | **Scan Files** (`Services/FileScannerService.cs`); `tests/.../FileScannerServiceTests.cs` | |
| LI16 | Check and tidy the database | Done | `Services/DatabaseMaintenanceService.cs`; Settings → Library & storage; `tests/.../DatabaseMaintenanceServiceTests.cs` | |
| LI17 | Database backups and restore | Done | `Services/BackupService.cs`; Settings → Library & storage; `tests/.../BackupServiceTests.cs` | |
| LI18 | Several databases, switch between them | Done | `Services/DatabaseProfileService.cs`; Settings → Library & storage; `tests/.../DatabaseProfileServiceTests.cs` | |
| LI19 | Missing videos (file gone, removed by uploader) | Done | `Services/MissingVideoDetector.cs`; **Check missing files**, Missing view; `tests/.../MissingVideoTests.cs` | |
| LI20 | Disk space and storage statistics | Done | `Services/StorageOverview.cs`; Settings → Library & storage; `tests/.../StorageOverviewTests.cs` | |
| LI21 | Find duplicates | Done | `Services/LibraryDuplicateFinder.cs`; Library → Tools; `tests/.../LibraryDuplicateFinderTests.cs` | |
| LI22 | Rename a video or its file | Done | `Data/LibraryRename.cs`, `Video.OriginalTitle`; **Rename…** in a video's menu, `F2`; `tests/.../LibraryRenameTests.cs` | **Also rename the file on disk** renames the thumbnail, info file and subtitles with it, and never replaces a file. |
| LI23 | Copy (not move) a video into another folder | Missing | | A video is in one library folder. Collections can hold any video. |
| LI24 | Check for corrupted files, tidy leftover files | Partial | ffprobe checks in Repair Split | No general corrupted-file check. `StorageService.CleanupOrphanedFilesAsync` exists, but nothing in the UI calls it. |
| LI25 | Temporary folder emptied at shutdown | Missing | | |
| LI26 | Show downloaded comments | Missing | | Comments can be downloaded (DL27) but not viewed. |
| LI27 | Thumbnail and font size | Missing | | Card size comes from the layout; there's no size setting. |

## Search

| ID | Feature | Status | Evidence | Missing / notes |
|---|---|---|---|---|
| SE1 | Search title, description, uploader | Done | `Data/LibraryIndexSetup.cs`; `tests/.../VideoRepositorySearchTests.cs` | |
| SE2 | Ranked full-text search with operators | Done | SQLite FTS5 + bm25 (`Data/Repositories/VideoRepository.Search.cs`); `"phrase"`, `-word`, `OR`, `title:`, `uploader:`, `tag:`, `re:`; `tests/.../LibrarySearchQueryTests.cs` | Chinese and Japanese fall back to a slower plain match. |
| SE3 | Regex search | Done | `re:/pattern/` in the search box (`Services/Search/LibrarySearchQuery.cs`), checked on each video after the index search (`Data/Repositories/VideoRepository.Search.cs`); `tests/.../LibrarySearchQueryTests.cs`, `tests/.../ArchivedLivestreamsAndRegexTests.cs` | Ignores case. Each match has a time limit. |
| SE4 | Filters: uploader, length, size, dates, quality, format, tags | Done | `Models/LibraryFilter.cs`, `Views/Controls/LibraryFiltersPanel.axaml`; `tests/.../VideoRepositoryFilterTests.cs` | |
| SE5 | Saved searches | Done | `Services/SavedSearchService.cs`; `tests/.../SavedSearchServiceTests.cs` | |
| SE6 | Sort options | Partial | Sort menu in `Views/LibraryView.axaml` | No sort by upload date, views or likes. |
| SE7 | Find videos near a date | Done | Filters → Near date; `tests/.../LibraryNearDateFilterTests.cs` | |

## Scheduling and automation

| ID | Feature | Status | Evidence | Missing / notes |
|---|---|---|---|---|
| SC1 | Periodic background check | Done | `Services/BackgroundPollingService.cs`; Settings → Subscriptions (Check in the background, Check for new videos every); `tests/.../BackgroundPollingServiceTests.cs` | A new interval applies at once, counted from now. Can be turned off; manual checks and schedules still run. The next check time shows under the setting. |
| SC2 | Scheduled runs: once, at startup, every N, daily, weekly | Done | `Services/SchedulerService.cs`; Subscriptions → Schedules; `tests/.../SchedulerServiceTests.cs` | |
| SC3 | Choose what a schedule runs on | Partial | Chosen channels and playlists, all, or a URL; `tests/.../ScheduleTargetsTests.cs` | Library folders can't be targets. "Schedule checks…" is in channel menus only. |
| SC4 | Per-schedule limits and check-only mode | Done | Videos, MB and minutes limits; `tests/.../SchedulerServiceTests.cs` | |
| SC5 | Download rules (text or regex, duration, dates, views) with a test | Done | `Services/DownloadRuleService.cs`, `Services/RuleEvaluator.cs`; Subscriptions → Rules; `tests/.../DownloadRulesViewModelTests.cs` | |
| SC6 | Livestream alerts and recording | Done | `Services/LivestreamMonitorService.cs`; `tests/.../LivestreamMonitorServiceTests.cs` | |
| SC7 | Run a schedule missed while the app was closed | Done | `SchedulerService.cs`; `tests/.../SchedulerServiceTests.cs` | |
| SC8 | Auto-delete old downloads, archived kept | Partial | `Services/AutoDeleteService.cs`; per channel, playlist, folder; `tests/.../AutoDeleteServiceTests.cs` | By age only; there's no "keep the newest N". |
| SC9 | Pause downloads when disk space is low | Done | `DownloadQueueManager.cs`; Settings → Library & storage; `tests/.../DriveSpaceTests.cs` | |
| SC10 | Shut down or quit when downloads or a run finish | Missing | | |
| SC11 | Start downloads when the app starts | Done | "At startup" schedules; the queue resumes on start | |

## Playback

| ID | Feature | Status | Evidence | Missing / notes |
|---|---|---|---|---|
| PL1 | Play in the system's default player | Done | **Play videos with** → System default app (Settings → General → Playback); **Open with default app** in Library menus | Doesn't record watch progress. |
| PL2 | Choose an external player program | Done | `Services/ExternalPlayer.cs`, `Services/VideoLauncher.cs`, `Views/VideoPlayback.cs`; Settings → General → Playback (program, arguments with `{file}`, players found); `tests/.../ExternalPlayerTests.cs` | Doesn't mark videos watched or save where you stopped. **Open in built-in player** stays in Library menus. |
| PL3 | Player with seek, speed, fullscreen, audio and subtitle tracks | Done | LibVLC, `ViewModels/VideoPlayerViewModel.cs`, `Views/PlayerWindow.cs`; `tests/.../PlayerSeekTests.cs` | Tartube has no built-in player. |
| PL4 | Watched state, resume position | Done | Marks watched at 90%; resumes; Continue watching view; `tests/.../WatchHistoryRepositoryTests.cs` | Built-in player only. |
| PL5 | Continuous, playlist, shuffle, repeat | Done | Play All, Shuffle; `tests/.../PlaybackQueueTests.cs` | |
| PL6 | Watch online, Invidious and other mirrors | Done | `Services/MirrorService.cs`; Settings → Network; `tests/.../MirrorServiceTests.cs` | |

## Import and export

| ID | Feature | Status | Evidence | Missing / notes |
|---|---|---|---|---|
| IE1 | Import a Tartube database | Partial | `Services/Import/TartubeImportCoordinator.cs`, `TartubeImportService.cs`, `TartubeDataMapper.cs`; welcome screen and menu; `tests/.../Services/Import/` | Maps channels, playlists, videos, folders, marks and alternative destinations. Reading `tartube.db` needs Python 3 and looks broken (see [Needs confirming](#needs-confirming)). |
| IE2 | Export the library to JSON and import it back | Done | `Services/LibraryExportService.cs`; Settings → Library & storage (skip, update or replace); `tests/.../LibraryExportServiceTests.cs` | Site logins are never exported. |
| IE3 | Export to CSV or a URL list | Done | `Services/LibraryTextExportFormatter.cs`; `tests/.../LibraryTextExportTests.cs` | Format chosen by file extension. |
| IE4 | Export selected videos | Partial | Library batch bar **Export…** | JSON only. |
| IE5 | Export and import download profiles | Done | `Services/ProfilePortabilityService.cs`; `tests/.../ProfilePortabilityTests.cs` | |
| IE6 | Export and import app settings | Done | `Services/SettingsPortabilityService.cs`; Settings → Library & storage → *Your settings*; `tests/.../SettingsPortabilityServiceTests.cs` | Passwords, keys, tokens and VPN servers stay out. Import shows the changes, asks first and backs up the old settings. |
| IE7 | RSS feeds | Missing | | |

## Settings

| ID | Feature | Status | Evidence | Missing / notes |
|---|---|---|---|---|
| ST1 | Download folder, yt-dlp and FFmpeg paths | Done | Settings → Downloads, Tools & updates | |
| ST2 | Download profiles (built-in and own) | Done | `Services/ProfilesService.cs`; profile editor; `tests/.../ProfilesServiceTests.cs` | |
| ST3 | FFmpeg conversion of downloaded files | Done | `Services/ConversionService.cs`; **Convert format…**; `tests/.../ConversionServiceTests.cs` | |
| ST4 | File-name templates | Done | `Services/OutputTemplatePresets.cs`, presets and preview in the profile editor; `tests/.../OutputTemplatePresetsTests.cs` | |
| ST5 | Themes | Done | 7 themes in `Themes/`, 3 layouts; `tests/.../ThemeResourceTests.cs` | |
| ST6 | Interface languages | Done | `Services/LocalizationService.cs`, `Services/Loc.cs`, `Localization/*.json`; English, Arabic (right to left), Spanish, French, German; `tests/.../LocalizationCoverageTests.cs` | Every screen, menu, dialog, tooltip, message and notification is translated. Tool output, logs and error details that come from yt-dlp stay in English. |
| ST7 | First-run setup | Partial | `Views/WelcomeWindow.axaml` | Get started, Import Tartube library or open download settings. No guided yt-dlp or FFmpeg setup. |
| ST8 | Help | Partial | F1 shortcut and tips overlay, About | No help pages in the app. |
| ST9 | Reset to defaults | Done | Reset per page and Reset all; `tests/.../SettingsLogicTests.cs` | |
| ST10 | Log level and log viewer | Partial | Settings → Advanced; Copy log, Open log folder | No viewer in the app. |
| ST11 | Turn confirmations off | Partial | Settings → General | Three switches: delete video, remove channel, clear queue. |
| ST12 | Search settings | Done | `Services/SettingsSearch.cs`; `tests/.../SettingsLogicTests.cs` | |

## System integration

| ID | Feature | Status | Evidence | Missing / notes |
|---|---|---|---|---|
| SY1 | Tray icon, minimise and close to tray | Done | `Services/Tray/`; `tests/.../TrayViewModelTests.cs` | Close to tray is on by default. |
| SY2 | Desktop notifications | Done | `Services/DesktopNotifications/`; a switch per event; `tests/.../DesktopNotificationTests.cs` | |
| SY3 | Start with the system | Done | `Services/StartupRegistrationService.cs` (Windows, macOS, Linux); `tests/.../StartupRegistrationTests.cs` | |
| SY4 | Check for and install app updates | Done | `Services/AppUpdateService.cs`, `AppUpdateApplier.cs`; `tests/.../AppUpdateApplierTests.cs` | Checksums verified; rollback on failure. |
| SY5 | Drag and drop URLs | Done | `Services/UrlDropParser.cs`; `tests/.../UrlDropAndShortcutTests.cs` | Also `.url`, `.webloc`, `.desktop` and `.txt` lists. |
| SY6 | Keyboard shortcuts | Done | `Services/AppShortcutRouter.cs`; player keys; `tests/.../UrlDropAndShortcutTests.cs` | |
| SY7 | Context menus | Done | Library, Queue, Subscriptions; `tests/.../QueueContextMenuTests.cs` | |
| SY8 | System information (tool versions, copy logs) | Partial | About (yt-dlp, .NET, Avalonia), FFmpeg version in Settings, Copy log | No single system-info panel; About doesn't show FFmpeg or the OS. |
| SY9 | Sound when downloads finish | Missing | | Notifications only. |

---

## Beyond Tartube

Things Jo3ba does that Tartube doesn't:

- **Built-in player** (LibVLC) in its own window: resume position, dubbed audio tracks and subtitles, playback queue with shuffle and repeat, keyboard control.
- **VPN routes:** per download or per channel, through WireGuard tunnels run by the app (no system VPN change), with automatic Proton VPN setup (experimental) and failover to another server when YouTube blocks one. See [features/vpn-routes.md](features/vpn-routes.md).
- **In-app updates** from GitHub Releases with SHA-256 checks and rollback. See [features/self-update.md](features/self-update.md).
- **Dubbed audio downloads:** each dub saved as its own file next to the video.
- **Repair Split:** finds downloads left as separate video and audio files, merges them losslessly and checks the result with ffprobe.
- **Ranked full-text search** (SQLite FTS5) with search operators, filters and saved searches.
- **Tags and collections** on top of folders.
- **Site logins in the system's password store**, never written to the log or the yt-dlp command line.
- **Library tools:** Find duplicates, Missing files check, database check and compact, several databases.
- **Interface:** three layouts, seven themes, hover preview of downloaded videos (four still frames, needs FFmpeg), Settings search.
- **Privacy-safe log:** `app-*.log` hides URLs, titles, names and paths, so it can be shared.
- **`mio` command line** that drives the app's windows, plus a `--headless` mode, used for automated tests. See [../CLI.md](../CLI.md).
