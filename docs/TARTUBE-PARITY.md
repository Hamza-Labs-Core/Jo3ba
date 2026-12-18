# Tartube feature parity

What Jo3ba does compared with [Tartube](https://github.com/axcore/tartube). Jo3ba was checked at the code of `main` at `865457c` (after 0.3.50-beta). Every row was checked against Tartube's source code at commit [`4e7830e`](https://github.com/axcore/tartube/tree/4e7830e5788687010501540348d34f786772b983).

## Summary

**154 Tartube features checked: 120 Done (78%), 22 Partial, 12 Missing.**

| Area | Features | Done | Partial | Missing | Done % |
|---|---:|---:|---:|---:|---:|
| [Downloading](#downloading) | 58 | 51 | 3 | 4 | 88% |
| [Subscriptions, channels and playlists](#subscriptions-channels-and-playlists) | 21 | 15 | 3 | 3 | 71% |
| [Library and organisation](#library-and-organisation) | 30 | 22 | 6 | 2 | 73% |
| [Search](#search) | 5 | 4 | 1 | 0 | 80% |
| [Scheduling and automation](#scheduling-and-automation) | 12 | 7 | 3 | 2 | 58% |
| [Playback](#playback) | 4 | 3 | 0 | 1 | 75% |
| [Import and export](#import-and-export) | 5 | 4 | 1 | 0 | 80% |
| [Settings](#settings) | 12 | 8 | 4 | 0 | 67% |
| [System integration](#system-integration) | 7 | 6 | 1 | 0 | 86% |
| **Total** | **154** | **120** | **22** | **12** | **78%** |

This list has more rows than the earlier list of 143 (whose Done share was 78%), so the two shares can't be compared. The earlier list missed many Tartube options, and some of its rows were Jo3ba features that Tartube doesn't have. See [How this was checked](#how-this-was-checked).

### Most important gaps

Ranked by how much someone who uses Tartube every day would miss each one.

| # | Gap | IDs |
|---|---|---|
| – | None of the gaps ranked here remain; the Partial and Missing rows below list what is left. | – |

### How this was checked

- **Tartube side.** Each row was checked in Tartube's source at commit `4e7830e5788687010501540348d34f786772b983` (22 November 2026). The Tartube column names the file and identifier: download options are keys in `options.py`, app settings are attributes of `TartubeApp` in `mainapp.py`, settings windows are tabs in `config.py` (`setup_<name>_tab`), and menus and dialogues are in `mainwin.py`.
- **Jo3ba side.** Each feature was checked in `src/MakeItOffline`: the service that does the work, the view or menu that reaches it, and a test in `tests/MakeItOffline.Tests` where there is one. `CHANGELOG.md` was used only to find where to look.
- **Statuses.**
  - **Done:** working code that a user can reach from the UI, or that runs on its own.
  - **Partial:** works, but something a Tartube user would expect is missing (named in the table).
  - **Missing:** no code, or code nothing in the UI reaches.
- **Statuses are as on `main`.** Features merged after 0.3.50-beta were checked in the code and counted: background checks (SC1, #176), the proxy list and network options (DL20, DL21, #187), the Livestreams and Archived views, regex search, deleting files, an external player, Don't check and Don't download, exporting subscriptions and settings, renaming, and chapters (LI5, SE3, LI13, PL2, SU15, SU18, IE6, SU14, SU22, LI22, DL36, #189), the full interface translation (ST6, #190), and playlist ranges, waits between downloads and stall restarts (DL44, DL45, DL55, #196). Then reverse and random playlist order, geo-restriction bypass and user agent (DL44, DL46, DL47), quitting when downloads or a schedule finish (SC10), Download Selected (SU10), a second speed, number of downloads and days at set hours (DL13), the Temporary folder emptied at shutdown (LI25, #204), and picking a format and subtitles before downloading (DL29, #204), and cutting clips and removing slices from a downloaded video, with the Video clips view and editable timestamps (LI28, LI29, LI30, #205). Then renaming a channel's or playlist's folder on disk and exporting a library folder (SU14, SU18, #208), and the playlist item list, referer and skipping certificate checks (DL44, DL47, #207). Then download history graphs and the livestream alarm (LI31, SY9, #209). Then exporting a single channel or playlist on its own (SU18, #211). Then format strings, embedding, remuxing and re-encoding, fragments at the same time, ignored errors, chosen file names, companion-file sub-folders and the known-video limit for playlists (DL6, DL16, DL31, DL49, DL52, DL53, DL54, DL60, #212).
- **Changes from the earlier list of 143.** That list was built from a written analysis of Tartube, not from its code.
  - 20 rows were removed because Tartube doesn't have the feature. They are listed in [Not in Tartube](#not-in-tartube).
  - 31 rows were added for Tartube features the list missed (DL44–DL60, SU22–SU24, LI28–LI33, SC12–SC14, PL7, ST13).
  - Several rows were reworded to match what Tartube really does. For example, Tartube's "shut down" quits Tartube, not the computer (SC10), and its only sound is the livestream alarm (SY9).
  - The `tartube.db` import was fixed in PR #166, so IE1 is now Done.

Paths in the Jo3ba column are relative to `src/MakeItOffline/`. `tests/.../` means `tests/MakeItOffline.Tests/` and its subfolders.

---

## Downloading

| ID | Feature | Tartube | Status | Jo3ba evidence | Missing / notes |
|---|---|---|---|---|---|
| DL1 | Single video from YouTube and other yt-dlp sites | `mainwin.AddVideoDialogue` | Done | `Services/DownloadService.cs`; Add Download dialog in `Views/MainWindow.axaml` | |
| DL2 | Whole playlist | `media.Playlist` | Done | `Services/PlaylistInfoService.cs`; `DownloadPlaylistCommand` in `Views/QueueView.axaml`; `tests/.../QueueViewModelTests.cs` | |
| DL3 | Whole channel | `media.Channel` | Done | Check, then **Download All** in Subscriptions (`ViewModels/SubscriptionsViewModel.cs`) | |
| DL4 | Quality and resolution choice | `options.py`: `video_format_list`; `mainapp.py`: `video_res_default` | Done | `DownloadService.GetFormatForQuality`; Settings → Quality & formats; profile editor | |
| DL5 | Container, audio-only and audio format | `options.py`: `merge_output_format`, `extract_audio`, `audio_format`, `audio_quality` | Done | `DownloadService.cs` (extract audio, merge format); `Views/Settings/ProfileEditorDialog.axaml`; `tests/.../DownloadProfileTests.cs` | Only through a download profile. Containers: mp4, mkv, webm. |
| DL6 | Custom format string and extra yt-dlp arguments | `options.py`: `extra_cmd_string`; `mainwin.ExtractorCodeDialogue` | Done | `ApplyCustomArguments`; `ProfileValidator.ValidateFormatString`; profile editor and Add Download (**Format**); `tests/.../DownloadParityOptionsTests.cs`, `DownloadParityLogicTests.cs` | A profile and the Add Download dialog take a free-form format string (`-f`), checked before it is used, next to the extra arguments. |
| DL7 | Queue with priorities and reordering | Progress list menu **Download next**, **Download last** (`mainwin.py`) | Done | `Services/DownloadQueueManager.cs`; priority, Move Up/Down/Top/Bottom in `Views/QueueView.axaml`; `tests/.../QueueContextMenuTests.cs` | |
| DL8 | Queue survives restarts | `mainapp.py`: `classic_pending_flag` (Classic Mode only) | Done | `DownloadQueueManager.LoadPersistedQueueAsync`; `tests/.../DownloadQueueManagerTests.cs` | |
| DL9 | Stop now, stop after current videos, retry | Menus **Stop now**, **Stop after current videos**, **Re-download** (`mainwin.py`) | Done | Queue buttons and context menu; `tests/.../QueueViewModelTests.cs` | Jo3ba can also pause and resume. |
| DL10 | Resume partial files | yt-dlp default; `options.py`: `force_overwrites` | Done | `--continue`, one fresh retry after HTTP 416 (`DownloadService.cs`); `tests/.../DownloadServiceTests.cs` | |
| DL11 | Number of simultaneous downloads | `mainapp.py`: `num_worker_default`, `num_worker_apply_flag` | Done | `Services/DownloadThrottleService.cs`; Settings → Downloads; `tests/.../DownloadThrottleServiceTests.cs` | Jo3ba also has per-site limits. |
| DL12 | Speed limit | `mainapp.py`: `bandwidth_default`, `bandwidth_apply_flag` | Done | `Models/BandwidthSettings.cs` (`--limit-rate`); Settings → Network; `tests/.../BandwidthSettingsTests.cs` | |
| DL13 | Alternative limits at certain hours and days | `mainapp.py`: `alt_bandwidth`, `alt_num_worker`, `alt_start_time`, `alt_stop_time`, `alt_day_string` | Done | `BandwidthSettings` (`TimedLimitsEnabled`, `ScheduleStart/End`, `ScheduleDays`, `TimedLimitKbps`, `TimedMaxConcurrentDownloads`); `DownloadQueueManager.DownloadsAtOnceNow`; Settings → Network → **Other limits at set hours**; `tests/.../BandwidthSettingsTests.cs` | Every day, weekdays, weekends or one day of the week. The number of downloads follows the hours as the queue runs; a download's speed is set when it starts. |
| DL14 | Save thumbnail, `.info.json`, `.description` | `options.py`: `write_thumbnail`, `write_info`, `write_description` | Done | `DownloadService.cs`; Settings → Downloads; `tests/.../DownloadCompanionFilesTests.cs` | |
| DL15 | Subtitles: languages, auto-generated, format, embed | `options.py`: `write_subs`, `write_auto_subs`, `subs_lang_list`, `subs_format`, `embed_subs` | Done | `ApplySubtitleArgs`; Settings → Subtitles; profile override; `tests/.../SubtitleSettingsTests.cs` | |
| DL16 | Embed thumbnail and metadata | `options.py`: `embed_thumbnail`, `embed_metadata`, `add_metadata` | Done | Settings → Downloads (**Embed the thumbnail**, **Embed video details**); profile editor; `tests/.../DownloadParityOptionsTests.cs` | Settings decide for downloads without a profile; a profile decides for its own downloads. |
| DL17 | Cookies from a browser or a cookies file | `options.py`: `cookies_from_browser`, `cookies_path`, `no_cookies` | Done | `CookiesFromBrowser`; `Services/BrowserDetector.cs`; Settings → Network; `tests/.../CookiesFileFinderTests.cs` | A cookies file is set per site login. |
| DL18 | Site logins (user name and password) | `options.py`: `username`, `password` | Done | `Services/CredentialService.cs` (OS secret store); passed in a temporary yt-dlp config file; `Views/Settings/SiteLoginsPanel.axaml`; `tests/.../DownloadServiceAuthTests.cs` | Other login types: DL51. |
| DL19 | Proxy (HTTP, HTTPS, SOCKS4/5) | `options.py`: `proxy` | Done | `Models/ProxySettings.cs`; Settings → Network; `tests/.../DownloadServiceProxyTests.cs` | |
| DL20 | Proxy list, rotated when one is blocked | `mainapp.py`: `dl_proxy_list`, `dl_proxy_cycle_list`; `config.py`: `setup_operations_proxies_tab` | Done | `Models/ProxyList.cs`, `Services/ProxyRotator.cs`, `DownloadService.DownloadThroughProxyListAsync`; Settings → Network → Proxy mode; `tests/.../DownloadProxyListTests.cs`, `ProxyRotatorTests.cs` | Each new download takes the next proxy. A blocked, rate-limited or dead proxy rests (10 min, 30 min, 2 h) and the download moves to the next one. Downloads on a VPN route don't use the list, and subscription checks don't use any proxy. |
| DL21 | Socket timeout, retries, source address, IPv4/IPv6 | `options.py`: `socket_timeout`, `retries`, `extractor_retries`, `source_address`, `force_ipv4`, `force_ipv6` | Done | `Models/NetworkOptions.cs`, `Services/NetworkArguments.cs`; Settings → Network → Advanced: timeouts, retries and IP; `tests/.../NetworkArgumentsTests.cs` | Socket timeout, retries, extractor retries, source address, IPv4 or IPv6. Global only: a profile sets its own through extra arguments, which win. Through a VPN route the route's short limits are used. |
| DL22 | Update yt-dlp from the app | `updates.py`; `mainapp.py`: `ytdl_update_dict` | Done | `Services/UpdateService.cs`; Settings → Tools & updates; `tests/.../UpdateServiceTests.cs` | |
| DL23 | Install or update FFmpeg | Menu **Install FFmpeg...** (`mainwin.py`, MS Windows) | Done | `Services/FFmpegInstallerService.cs`; Settings → Tools & updates; `tests/.../FFmpegInstallerServiceTests.cs` | |
| DL24 | Choose the downloader (yt-dlp, youtube-dl, forks) and its path | `mainapp.py`: `ytdl_fork`, `ytdl_path`, `ytdl_path_custom_flag` | Partial | Presets and custom path in Settings → Tools & updates | The command line always uses yt-dlp-only options, so youtube-dl and yt-dlc will likely fail. |
| DL25 | Livestreams: detect, wait, record, notify | `mainapp.py`: `enable_livestreams_flag`, `livestream_max_days`, `livestream_auto_notify_flag`, `livestream_auto_dl_start_flag`, `livestream_auto_dl_stop_flag`, `livestream_dl_mode` | Done | `Services/LivestreamMonitorService.cs`, `Services/LiveRecording.cs`; Settings → Subscriptions; `tests/.../LivestreamMonitorServiceTests.cs` | Tartube can also open the stream in the browser when it starts (`livestream_auto_open_flag`); Jo3ba can't. |
| DL26 | SponsorBlock (mark or remove) | `mainapp.py`: `sblock_fetch_flag`, `custom_sblock_mirror`; `media.Video.slice_list` | Done | `DownloadService.cs`; Settings → Quality & formats, per profile; `tests/.../DownloadSponsorBlockTests.cs` | Needs FFmpeg. |
| DL27 | Download comments | `options.py`: `check_fetch_comments`, `dl_fetch_comments`, `store_comments_in_db` | Done | `--write-comments` with `--extractor-args youtube:max_comments=N` (`Services/VideoComments.cs`); Settings → Downloads (Video comments, Most comments per video); **Get comments** in a video's menu; `tests/.../CommentsAndExportTests.cs`, `tests/.../VideoCommentsTests.cs` | Saved in the `.info.json` next to the video, like `dl_fetch_comments`; shown by LI26. Off by default; 500 per video by default (0 = all). Not stored in the database (`store_comments_in_db`): the file goes with the video. |
| DL28 | Live chat as a subtitle track | `options.py`: `subs_lang_list` (`live_chat`) | Done | `Models/SubtitleSettings.cs`; Settings → Subtitles; `tests/.../LiveChatSubtitleTests.cs` | |
| DL29 | List formats and subtitles before downloading | Menus **Available formats**, **Available subtitles**; `mainwin.FormatsSubsDialogue` | Done | `Services/FormatListingService.cs` (yt-dlp `-J`); **List Formats** in Add Download → **Format for this download** and **Subtitles for this download**; `DownloadService.ApplyPickedChoices`; `tests/.../FormatListingServiceTests.cs`; `tests/MakeItOffline.Cli.Tests/AddDownloadChoiceTests.cs` | Pick one format (a picture without sound gets the best sound) and tick written or auto-generated subtitle languages, for that download only, ahead of its profile. Kept across restarts with the queued download. In Add Download only, not from a video in the library. |
| DL30 | Refresh metadata without downloading again | Menu **Reload metadata** (`mainwin.py`) | Done | `Services/MetadataRefreshService.cs`; Library menus; `tests/.../MetadataRefreshServiceTests.cs` | |
| DL31 | Stop a check after N known videos | `mainapp.py`: `operation_check_limit`, `operation_download_limit`, `operation_limit_flag` | Done | `Services/KnownVideoLimit.cs`; `SubscriptionService.PlaylistKnownVideoLimit`; Settings → Subscriptions (**Also for playlists**); `tests/.../KnownVideoLimitTests.cs` | Channels, and playlists when switched on. Jo3ba downloads a channel or playlist from what its check found, so the limit also ends the download there. |
| DL32 | yt-dlp download archive | `mainapp.py`: `allow_ytdl_archive_flag`; `options.py`: `force_write_archive` | Done | `--download-archive`; Settings → Downloads; `tests/.../DownloadArchiveTests.cs` | |
| DL33 | External downloaders (aria2c, streamlink) | `options.py`: `external_downloader`, `external_arg_string`; `mainapp.py`: `streamlink_path` | Done | `Services/ExternalDownloaderDetector.cs`; Settings → Downloads, per profile | Streamlink falls back to yt-dlp when a login or clip is set. |
| DL34 | Classic mode (save to a folder, not the library) | `mainapp.py`: `classic_dir_list`, `classic_pending_list`; menu **Classic Mode** | Done | `SkipLibrary` in `DownloadService.cs`; option in Add Download | |
| DL35 | Clips and time ranges | `config.CustomDLEditWin.setup_clips_tab`; `mainapp.py`: `video_timestamps_clip_mode` | Done | `--download-sections`; Add Download; `tests/.../DownloadSectionParserTests.cs` | One range per download. Clips from a video already downloaded: LI28. |
| DL36 | Split by chapters, remove chapters or slices | `options.py`: `split_chapters`; `config.CustomDLEditWin.setup_slices_tab` | Done | `DownloadService.ApplyChapterOptions`; Settings → Quality & formats → profile → Chapters; `tests/.../DownloadChapterTests.cs` | Per profile. **Split into chapters** saves one file per chapter in a `<title> - chapters` folder and keeps the whole video. **Remove chapters matching** cuts chapters by title or time range, while downloading. Needs FFmpeg. Cutting a video already downloaded: LI28, LI29. |
| DL38 | Clipboard URL monitoring | Menu **Enable automatic copy/paste** (`mainwin.py`) | Done | `Services/ClipboardMonitorService.cs`; Settings → General; `tests/.../ClipboardMonitorServiceTests.cs` | |
| DL39 | Many URLs at once | `mainwin.AddBulkDialogue`, menu **Add many channels/playlists...** | Done | `Services/BatchImportService.cs`; Queue → Import file, Add multiple; `tests/.../BatchImportServiceTests.cs` | |
| DL40 | Duplicate download warning | `mainwin.DuplicateVideoDialogue`; `mainapp.py`: `classic_duplicate_remove_flag` | Done | `Services/DuplicateDetectionService.cs`; Download anyway / Skip; `tests/.../DuplicateWarningTests.cs` | |
| DL41 | Download a video again | Menu **Re-download this video** (`mainwin.py`) | Done | `ReDownloadSelectedCommand` in Library; `tests/.../LibraryViewModelBatchTests.cs` | |
| DL42 | Progress, per-job output, errors list | Progress, Output and Errors/Warnings tabs (`mainwin.py`) | Done | Queue → Downloads, Operations, Terminal, Errors; `Services/SpeedMeter.cs`; `tests/.../QueueErrorsTabTests.cs` | |
| DL44 | Playlist range, reverse or random order | `options.py`: `playlist_start`, `playlist_end`, `playlist_items`, `playlist_reverse`, `playlist_random`, `max_downloads` | Done | `Models/PlaylistRange.cs`, `Models/PlaylistOrder.cs`; `SubscriptionService` (`--playlist-start`, `--playlist-end`, `--playlist-items`, `--playlist-reverse`, `--playlist-random`); **Playlist range…** in a channel's or playlist's menu; profile editor → Playlist range and Order; `tests/.../PlaylistRangeTests.cs`, `PlaylistItemsTests.cs`, `SubscriptionPlaylistRangeTests.cs`, `SubscriptionPlaylistItemsTests.cs`, `SubscriptionPlaylistOrderTests.cs` | From item and to item, or an item list such as `1,3,5-7`, and at most N new videos per check, per channel or playlist, else from its download profile. Normal, reversed or random order from the download profile. |
| DL45 | Wait between downloads | `options.py`: `min_sleep_interval`, `max_sleep_interval`, `sleep_requests`, `sleep_subtitles`; `config.CustomDLEditWin.setup_delay_tab` | Done | `DownloadThrottleService` (fixed or random pause between downloads); `Services/PacingArguments.cs` (`--sleep-requests`, `--sleep-interval`, `--max-sleep-interval`); Settings → Downloads; `tests/.../PacingArgumentsTests.cs` | Global settings; a profile's extra arguments win. The wait before subtitles (`--sleep-subtitles`) goes in extra arguments. |
| DL46 | Geo-restriction bypass | `options.py`: `geo_bypass`, `geo_bypass_country`, `geo_bypass_ip_block`, `geo_verification_proxy` | Done | `NetworkOptions.GeoBypass`, `GeoBypassCountry`; `NetworkArguments.ApplySiteAccess`; Settings → Network → Advanced; `tests/.../SiteAccessArgumentsTests.cs` | yt-dlp's default, always, a country, or never; used for downloads and checks. An IP block and a verification proxy go in profile extra arguments; VPN routes are the other way round a block. |
| DL47 | User agent, referer, skip certificate checks | `options.py`: `user_agent`, `referer`, `no_check_certificate`, `prefer_insecure`, `force_encoding` | Done | `NetworkOptions.UserAgent`, `Referer`, `SkipCertificateChecks`; `NetworkArguments.ApplySiteAccess`; Settings → Network → Advanced; `tests/.../SiteAccessArgumentsTests.cs`, `SubscriptionPlaylistItemsTests.cs` | User agent, referer and skipping certificate checks, for downloads and checks. `prefer_insecure` and `force_encoding` (rarely needed) through profile extra arguments. |
| DL48 | File-name rules: ASCII only, Windows-safe, trimmed, no overwriting, no server time | `options.py`: `restrict_filenames`, `windows_filenames`, `trim_filenames`, `no_overwrites`, `nomtime` | Partial | `Models/FileNameRules.cs`, `Services/FileNameTemplate.cs`; Settings → Downloads → File names, profile editor, a channel's or playlist's **Download profile…**; `tests/.../FileNameTemplateTests.cs` | ASCII only, Windows-safe, a maximum length and characters to replace, globally, per profile and per channel or playlist (channel or playlist, then profile, then Settings). No setting for no overwriting or for the server's file time. |
| DL49 | Metadata files in sub-folders, or deleted after the download | `options.py`: `move_description`, `move_info`, `move_thumbnail`, `keep_description`, `keep_info`, `keep_thumbnail` | Done | `Services/CompanionFilePlacer.cs`; Settings → Downloads (**Where these files go**); scan, move, rename and player find the sub-folders; `tests/.../DownloadParityOptionsTests.cs`, `DownloadParityLogicTests.cs` | Video details, description, thumbnail and subtitles each stay next to the video, go in `.data`, `.thumbs` or `.subs`, or are deleted after the download. |
| DL50 | Internet shortcut files (`.url`, `.webloc`, `.desktop`) | `options.py`: `write_link`, `write_url_link`, `write_webloc_link`, `write_desktop_link` | Missing | | |
| DL51 | Other logins: two-factor code, video password, Adobe Pass, `.netrc`, yt-dlp's own config file | `options.py`: `two_factor`, `video_password`, `ap_mso`, `ap_username`, `net_rc`; `config.py`: `setup_advanced_configuration_tab` | Missing | | Jo3ba ignores yt-dlp's own config file. |
| DL52 | Remux or recode while downloading, convert thumbnails | `options.py`: `remux_video`, `recode_video`, `convert_thumbnails`, `pp_args`, `keep_video`, `fixup_policy` | Done | `DownloadService.ApplyConversions`; profile editor (**Remux video**, **Re-encode video**, **Thumbnail format**); **Convert format…** after the download (ST3); `tests/.../DownloadParityOptionsTests.cs` | `pp_args`, `keep_video` and `fixup_policy` go in the extra arguments. |
| DL53 | Download fragments in parallel | `options.py`: `concurrent_fragments` | Done | `DownloadService.ApplyConcurrentFragments`; Settings → Downloads (**Fragments at the same time**) and the profile editor; `tests/.../DownloadParityOptionsTests.cs` | 1 to 16; a profile overrides Settings. |
| DL54 | Ignore known errors and warnings | `mainapp.py`: `ignore_http_404_error_flag`, `ignore_yt_copyright_flag`, `ignore_yt_age_restrict_flag`, `ignore_custom_msg_list`, `ignore_custom_regex_flag` | Done | `Services/IgnoredMessages.cs`; Settings → Downloads → **Advanced: errors and warnings to ignore**; `tests/.../DownloadParityOptionsTests.cs`, `DownloadParityLogicTests.cs` | A download with an ignored error is skipped, not failed or retried; ignored warnings are not shown. Text or regular expressions. |
| DL55 | Restart stalled downloads | `mainapp.py`: `operation_auto_restart_flag`, `operation_auto_restart_time`, `operation_auto_restart_max` | Done | `DownloadService.RunStallWatchedAsync`; Settings → Downloads → Restart stalled downloads; `tests/.../DownloadStallRestartTests.cs` | On by default (Tartube: off): 5 minutes without progress, at most 3 restarts, then Failed with the part file kept. A download on a VPN route moves to another route instead. Live recordings and external downloaders aren't watched. |
| DL56 | Update yt-dlp automatically | `mainapp.py`: `operation_auto_update_flag` | Done | `Settings.Update.AutoUpdateYtDlp`, `Services/InitializationService.cs`; Settings → Tools & updates | Jo3ba updates at startup; Tartube before a download. |
| DL57 | Choose the JavaScript runtime yt-dlp uses (deno, node, bun, QuickJS) | `mainapp.py`: `js_runtime_flag`, `js_runtime_choice`, `js_runtime_path`; `config.py`: `setup_downloader_js_runtime_tab` | Partial | `DownloadService.ApplyJavaScriptRuntime` | Node.js is passed when yt-dlp supports it, and yt-dlp finds Deno itself. There's no choice or path. |
| DL58 | Custom downloads: each video on its own, from an Invidious or other mirror, with delays, only with subtitles, livestream filters | `config.CustomDLEditWin`; `mainapp.py`: `custom_dl_reg_dict` | Missing | | Download profiles cover yt-dlp options, not these modes. |
| DL59 | Drop zones in Classic Mode, each with its own download options | `mainwin.DropZoneBox`, `mainwin.AddDropZoneDialogue`; `mainapp.py`: `classic_dropzone_list` | Missing | | URLs can be dropped on the window (SY5), with one profile. |
| DL60 | Download a video with a chosen file name | Menus **Download with name...**, **Re-download with name...**; `mainwin.OutputOverrideDialogue` | Done | `Services/ChosenFileName.cs`; Add Download (**File name**); `tests/.../DownloadParityOptionsTests.cs`, `DownloadParityLogicTests.cs` | Checked with the library's file-name rules. |

## Subscriptions, channels and playlists

| ID | Feature | Tartube | Status | Jo3ba evidence | Missing / notes |
|---|---|---|---|---|---|
| SU1 | Subscribe by URL, several at once | `mainwin.AddChannelDialogue`, `AddPlaylistDialogue`, `AddBulkDialogue` | Done | `Services/SubscriptionService.cs`; **+ Add**; `tests/.../SubscriptionServiceAddManyTests.cs` | |
| SU2 | Check for new videos (one, all, ticked) without downloading | Menus **Check**, **Check all** (`mainwin.py`) | Done | Check, Check All, Check Selected; `tests/.../CheckAllParallelAndCancelTests.cs` | |
| SU3 | Download new videos | Menus **Download**, **Download all**; scheduled downloads | Done | `Services/AutoDownloadService.cs`; per-row toggle; `tests/.../RuleApplyTests.cs` | |
| SU4 | Remove a channel or playlist, files kept | `mainwin.DeleteContainerDialogue`; `mainapp.py`: `delete_container_files_flag` | Done | `Data/LibraryRemoval.cs`; row menu; `tests/.../LibraryRemovalTests.cs` | Tartube can also delete the files. |
| SU6 | Own or shared download folder, open folder | `mainwin.SetDestinationDialogue`; `media.GenericContainer.external_dir` | Done | **Download folder…**, **Open folder**; `tests/.../SubscriptionDownloadFolderTests.cs` | |
| SU8 | Download options per channel or playlist | Menu **Apply download options...** (`mainwin.ApplyOptionsDialogue`) | Done | Download profile and VPN route per row; `tests/.../SubscriptionsProfileTests.cs` | |
| SU9 | Favourite channels, playlists and folders | `media.GenericContainer.fav_flag` | Partial | `Channel.IsFavorite`; `tests/.../FavouriteChannelTests.cs` | Channels only, not playlists or folders. |
| SU10 | Tick channels for a run, save the set | `mainapp.py`: `profile_dict`; menus **Mark for checking/downloading**, **Create profile** | Done | Row checkboxes, Check Selected, **Download Selected**, saved check profiles; `SubscriptionsViewModel.DownloadSelectedAsync`; `tests/.../SubscriptionDownloadSelectedTests.cs` | Download Selected checks the ticked channels and playlists and queues the new videos, skipping Don't download. |
| SU11 | Convert a channel to a playlist and back | `mainapp.TartubeApp.convert_remote_container` | Done | `Services/SubscriptionConversionService.cs`; `tests/.../SubscriptionConversionTests.cs` | |
| SU12 | Channel and playlist properties: statistics, download history, errors | `config.ChannelPlaylistEditWin` (`general`, `history`, `errors_warnings` tabs) | Partial | `Services/ChannelAvatarService.cs`; **Details…**; `tests/.../ChannelAvatarServiceTests.cs` | Channels have a Details dialog with avatar, banner, counts and a download history graph (LI31). Playlists have none. No errors list. |
| SU14 | Rename a channel, playlist or folder | `mainapp.TartubeApp.rename_container`; `mainwin.RenameContainerDialogue` | Done | `Data/LibraryRename.cs`, `Data/LibraryRename.Folders.cs`, `Channel.CustomName`, `Playlist.CustomName`; **Rename…** in Subscriptions and the Library sidebar, `F2`, with **Also rename its folder on disk**; library folders in the folder tree; `tests/.../LibraryRenameTests.cs`, `tests/.../LibraryRenameFolderTests.cs` | The folder on disk is renamed only when that box is ticked, and not while a check or a download of it runs. Library folders exist only in Jo3ba, so they have no folder on disk. |
| SU15 | "Disable checking/downloading", "Just disable downloading", "Always simulate" | `media.GenericContainer.dl_disable_flag`, `dl_sim_flag`; `config.ChannelPlaylistEditWin.setup_general_tab` | Done | `Services/SubscriptionSwitches.cs`, `Channel.DontCheck`/`DontDownload`, `Playlist.DontCheck`/`DontDownload`; row menu, Details and a row label; `tests/.../SubscriptionSwitchesViewModelTests.cs` | **Don't check** skips the channel in Check All, schedules and background checks; its own Check still runs. **Don't download** checks but never downloads, like "Always simulate". Tartube's flags come in with the import. |
| SU16 | Hide a folder | `media.Folder.hidden_flag`; menu **Hide folder** | Missing | | Tartube hides folders only, not channels. |
| SU17 | Add a channel's playlists | `config.ChannelPlaylistEditWin.setup_assoc_playlist_tab` | Done | `Services/ChannelTabs.cs`, `Services/SubscriptionService.ChannelSources.cs`; checkboxes in **+ Add**, **Add its playlists, Shorts and Streams…** in a channel's menu; `tests/.../SubscriptionServiceChannelSourcesTests.cs`, `SubscriptionsChannelSourcesTests.cs` | Lists the channel's playlists like Tartube, and its Videos, Shorts and Live tabs too. Each one is its own playlist subscription under the channel, with the channel's settings; a video in several is one library item. YouTube channels only. |
| SU18 | Export channels, playlists and folders, with or without videos (JSON, CSV, text) | `mainapp.TartubeApp.export_from_db`; `mainwin.ExportDialogue` | Done | `Services/Import/SubscriptionListExporter.cs` (Subscriptions **Export…**, OPML or URL list); `Services/LibraryExportService.cs` (IE2); `Services/LibraryFolderExport.cs` (**Export folder…** in a library folder's menu; **Export…** in a channel's or playlist's menu in Subscriptions, the Library's sidebar and the library folder tree); `tests/.../SubscriptionListExporterTests.cs`, `tests/.../LibraryFolderExportTests.cs`, `tests/.../LibrarySourceExportTests.cs` | All channels and playlists without videos, the full library with videos, one library folder with its videos, or one channel (its videos and playlists) or playlist (its videos), with the tags, collections and download profiles they use (JSON that Import Data reads, CSV or a URL list). Rules, schedules, settings and logins stay out. |
| SU19 | Import subscriptions (YouTube Takeout CSV) | `wizwin.py`: Import YouTube subscriptions; menu **Import YouTube subscriptions...** | Done | `Services/Import/SubscriptionListParser.cs`; **Import…**; `tests/.../SubscriptionListParserTests.cs` | Jo3ba also reads OPML and URL lists. |
| SU20 | Mark a channel's videos downloaded or not | Menus **Mark video** / **Mark videos** (`mainwin.py`) | Partial | `Services/VideoStateService.cs`; Library sidebar menu; `tests/.../MarkDownloadedTests.cs` | Only "Mark all as downloaded", channels only. |
| SU21 | Find a channel's files already on disk | `refresh.py`; menu **Refresh database...** | Done | Scan, Scan All (`ViewModels/SubscriptionsViewModel.FileScan.cs`) | |
| SU22 | Nicknames: a display name apart from the folder name | `media.GenericMedia.nickname`; `mainwin.SetNicknameDialogue`; `mainapp.py`: `catalogue_show_nickname_flag` | Done | `Channel.CustomName`, `Playlist.CustomName`, `Video.OriginalTitle` (`Data/LibraryRename.cs`); **Rename…**, `F2`; `tests/.../LibraryRenameTests.cs` | The new name is shown everywhere in the app; checks keep the name on the site, and folders on disk keep theirs. |
| SU23 | Reset channel and playlist names from video metadata | `mainwin.ResetContainerDialogue`; menu **Reset channel/playlist names...** | Missing | | |
| SU24 | Search and replace in channel and playlist URLs | `config.SystemPrefWin.setup_files_urls_tab`; `mainapp.py`: `url_change_confirm_flag`, `url_change_regex_flag` | Missing | | URLs can be edited one channel at a time. |

## Library and organisation

| ID | Feature | Tartube | Status | Jo3ba evidence | Missing / notes |
|---|---|---|---|---|---|
| LI1 | Database of videos, channels, playlists with metadata | `media.py`; `mainapp.TartubeApp.save_db` | Done | EF Core + SQLite, `Data/MakeItOfflineDbContext.cs`, `Models/Data/Video.cs`; `tests/.../VideoRepositoryTests.cs` | |
| LI2 | List and thumbnail grid, details | `mainwin.SimpleCatalogueItem`, `ComplexCatalogueItem`, `GridCatalogueItem`; `mainapp.py`: `catalogue_mode_list` | Done | `Views/LibraryView.axaml` (Gallery/List, Inspector); `tests/.../LibraryViewModelTests.cs` | |
| LI3 | Large libraries | `mainapp.py`: `catalogue_page_size` (pages) | Partial | Keyset paging, `LibraryViewModel.ContinuousScroll.cs`; `tests/.../LargeLibraryTests.cs` | The list view is virtualised; the grid and continuous scroll use a non-virtualised wrap panel that keeps growing. |
| LI4 | Nested folders, move videos into them | `media.Folder`; `mainwin.MoveVideoDialogue`, `MoveContainerDialogue` | Done | `Models/Data/Folder.cs` (`ParentFolderId`); `Views/LibraryView.DragDrop.cs`; `tests/.../FolderTreeDragAndSourcesTests.cs` | Folders group videos in the app; files on disk don't move. Tartube moves the files. |
| LI5 | System folders (All, New, Recent, Waiting, Bookmarks, Favourites, Unsorted, Missing, Livestreams, Video Clips, Temporary) | `mainapp.py`: `fixed_all_folder`, `fixed_new_folder`, `fixed_recent_folder`, `fixed_waiting_folder`, `fixed_bookmark_folder`, `fixed_fav_folder`, `fixed_misc_folder`, `fixed_missing_folder`, `fixed_live_folder`, `fixed_clips_folder`, `fixed_temp_folder` | Partial | `ViewModels/SystemViewItem.cs`: All, Not downloaded, New, Continue watching, Watch later, Bookmarks, Favorites, Unwatched, Recent, Unsorted, Missing, Livestreams, Archived, Video clips, Temporary, each with a count; `tests/.../ArchivedLivestreamsAndRegexTests.cs`, `tests/.../VideoCutViewModelTests.cs` | Temporary (LI25) and Video clips (LI28) are views too. Tartube's Recent folder has a days setting (`fixed_recent_folder_days`). |
| LI6 | Mark new, watched, unwatched; mark all not new | `media.Video.new_flag`; menus **Mark as new**, **Mark as not new** | Done | Library menus; `tests/.../VideoMarksTests.cs` | |
| LI7 | Favourites, bookmarks, waiting list | `media.Video.fav_flag`, `bookmark_flag`, `waiting_flag` | Done | Library menus and heart toggle (waiting list = Watch later); `tests/.../VideoMarksTests.cs` | |
| LI8 | Archive a video (keep from auto-delete) | `media.Video.archive_flag`; menu **Mark as archived** | Done | `ArchiveCommand`; Archived view; `tests/.../VideoRepositoryArchiveTests.cs` | |
| LI10 | Mark videos downloaded or not downloaded | Menus **Mark as downloaded**, **Mark as not downloaded** | Done | Library menus and batch bar; `tests/.../MarkDownloadedTests.cs` | |
| LI11 | Video properties, editable | `config.VideoEditWin` (`general`, `descrip`, `timestamps`, `slices`, `comments`, `errors_warnings` tabs) | Partial | `Views/VideoInfoDialog.axaml` | Read-only. Tartube can set the video's file, change its marks and edit its description, timestamps and slices. No test. |
| LI12 | Open folder, open in browser, copy URL | Menus **Open destination(s)**, **Watch on website**, **Copy** | Done | Library menus; Copy URL in the info dialog | |
| LI13 | Delete videos, with or without the file | `mainwin.DeleteVideoDialogue`; `mainapp.py`: `delete_video_files_flag`, `show_delete_video_dialogue_flag` | Done | `Services/LibraryVideoRemover.cs`, `Services/FileTrash.cs`; row button, video menu, Delete key and **Remove…** in select mode; `tests/.../LibraryVideoRemoverTests.cs`, `tests/.../LibraryViewModelBatchTests.cs` | The question offers **Remove from library** or **Remove and delete files**, with the file count and size. Files go to the Recycle Bin or Trash where the system allows. |
| LI14 | Actions on a selection (re-download, mark, move, export) | Video catalogue menus on several videos (`mainwin.py`) | Done | Library batch bar; `tests/.../LibraryViewModelBatchTests.cs` | |
| LI15 | Add already-downloaded files from disk | `refresh.py`; `mainapp.py`: `match_method`, `match_first_chars` | Done | **Scan Files** (`Services/FileScannerService.cs`); `tests/.../FileScannerServiceTests.cs` | Tartube can match names only by their first N characters. |
| LI16 | Check and repair the database | Menu **Check database integrity**; `config.SystemPrefWin.setup_files_database_tab` | Done | `Services/DatabaseMaintenanceService.cs`; Settings → Library & storage; `tests/.../DatabaseMaintenanceServiceTests.cs` | |
| LI17 | Database backups | `mainapp.py`: `db_backup_mode`; `config.py`: `setup_files_backups_tab` | Done | `Services/BackupService.cs`; Settings → Library & storage; `tests/.../BackupServiceTests.cs` | Jo3ba can also restore one. |
| LI18 | Several databases, switch between them | `mainapp.py`: `data_dir_alt_list`, `data_dir_use_list_flag` | Done | `Services/DatabaseProfileService.cs`; Settings → Library & storage; `tests/.../DatabaseProfileServiceTests.cs` | |
| LI19 | Missing videos (file gone, removed by uploader) | `mainapp.py`: `track_missing_videos_flag`, `track_missing_time_days`; `fixed_missing_folder` | Done | `Services/MissingVideoDetector.cs`; **Check missing files**, Missing view; `tests/.../MissingVideoTests.cs` | |
| LI20 | Disk space and library statistics | `mainapp.py`: `show_free_space_flag`, `disk_space_warn_flag`; `config.py`: `setup_files_statistics_tab`, `FolderEditWin.setup_statistics_tab` | Done | `Services/StorageOverview.cs`; Settings → Library & storage; `tests/.../StorageOverviewTests.cs` | |
| LI21 | Remove duplicate videos | `tidy.TidyManager.remove_duplicate` | Done | `Services/LibraryDuplicateFinder.cs`; Library → Tools; `tests/.../LibraryDuplicateFinderTests.cs` | |
| LI24 | Tidy files: corrupted or missing videos, thumbnails, metadata and archive files | `tidy.py`; `mainwin.TidyDialogue` (`corrupt_flag`, `exist_flag`, `del_thumb_flag`, `convert_webp_flag`, `move_data_flag`, `del_archive_flag`) | Partial | ffprobe checks in Repair Split; Check missing files (LI19) | No general corrupted-file check, and no bulk delete or move of companion files. `StorageService.CleanupOrphanedFilesAsync` exists, but nothing in the UI calls it. |
| LI25 | Temporary folder emptied at shutdown | `mainapp.py`: `fixed_temp_folder`, `delete_on_shutdown_flag`; menu **Temporary download** | Done | `Services/TemporaryVideos.cs` (emptied in `App.OnShutdownRequested`); **Temporary download** in Add Download; **Move to Temporary folder** / **Keep** in a video's menu; **Temporary** view; Settings → Library & storage → Empty the Temporary folder when Jo3ba closes; `tests/.../TemporaryVideosTests.cs` | A `Temporary Videos` folder in the download folder. At close its videos leave the library and their files in it are deleted for good; files outside it are never touched. |
| LI26 | Show downloaded comments | `config.VideoEditWin.setup_comments_tab`; `mainapp.py`: `comment_show_formatted_flag` | Done | **Comments…** in a video's menu opens `Views/VideoCommentsDialog.axaml` (`ViewModels/VideoCommentsViewModel.cs`, `Services/VideoComments.cs`); `tests/.../VideoCommentsTests.cs`, `tests/.../VideoCommentsViewModelTests.cs` | Like the Comments tab of Tartube's video window: author, date, likes, text, creator, pinned and hearted marks, replies indented under their comment. Sort by top comments or newest first, and search text and authors. **Get comments** fetches them (again) without downloading the video. |
| LI27 | Thumbnail size | `mainapp.py`: `thumb_size_custom`, `thumb_size_list` | Missing | | Card size comes from the layout; there's no size setting. |
| LI28 | Create clips from a downloaded video, Video Clips folder | Menu **Create video clips...**; `mainwin.PrepareClipDialogue`; `mainapp.py`: `split_video_name_mode`, `split_video_clips_dir_flag`, `fixed_clips_folder` | Done | `Services/VideoCutService.cs`, `VideoCutPlan.cs`; video menu **Create clips…** (`Views/VideoCutDialog.axaml`); **Video clips** view (`LibraryShow.VideoClips`, `Video.ClipOfVideoId`); `tests/.../VideoCutServiceTests.cs`, `VideoCutPlanTests.cs` | FFmpeg stream copy, or **Exact cuts** to re-encode. Clips go to a `<file> - clips` folder beside the video, named by number and title, and become library entries in the Video clips view and the video's channel. Tartube's other name modes and clip destinations are not offered. |
| LI29 | Remove slices from a downloaded video | Menu **Remove video slices...**; `mainwin.PrepareSliceDialogue`; `media.Video.slice_list` | Done | `VideoCutService.RemoveSlicesAsync`; video menu **Remove slices…**; `tests/.../VideoCutServiceTests.cs` | Kept parts are cut and joined into a new file, which then takes the video's place; the original is put back on any failure. Length and timestamps are updated. Slices are not kept with the video as Tartube's `slice_list` is. |
| LI30 | Video timestamps: read from the description, edit | `config.VideoEditWin.setup_timestamps_tab`; `mainapp.py`: `video_timestamps_extract_descrip_flag`; `media.Video.stamp_list` | Done | `Services/VideoTimestamps.cs`; video menu **Timestamps…** (`Views/VideoTimestampsDialog.axaml`), saved in `Video.Timestamps`; `tests/.../VideoTimestampsTests.cs` | Read from the `.info.json` chapters or the description, edited as text, and the source of Create clips and Remove slices. |
| LI31 | Download history graphs | `config.py`: `setup_history_tab` (channel, folder, all); `mainapp.py`: `graph_data_type`, `graph_plot_type` | Partial | `Services/DownloadHistoryService.cs`, `Views/Controls/HistoryChart.cs`; channel **Details… → Download history**, **Settings → Library & storage → Download history**; `tests/.../DownloadHistoryServiceTests.cs` | Videos downloaded, or their size, per day, week or month, for a channel and for the whole library, as a bar chart. No graph per playlist or library folder, no upload-date or duration graph, no line plot. |
| LI32 | Errors and warnings kept on each video and channel | `config.VideoEditWin.setup_errors_warnings_tab`; `media.GenericMedia.error_list`, `warning_list` | Partial | Queue → Errors (`tests/.../QueueErrorsTabTests.cs`) | Errors are listed in the queue, not on the video or channel. |
| LI33 | Drag videos into other apps (file path, URL or name) | `config.SystemPrefWin.setup_windows_drag_tab`; `mainapp.py`: `drag_video_path_flag`, `drag_video_source_flag` | Missing | | |

## Search

| ID | Feature | Tartube | Status | Jo3ba evidence | Missing / notes |
|---|---|---|---|---|---|
| SE1 | Search the video list | Video catalogue filter (`mainwin.py`) | Done | `Data/LibraryIndexSetup.cs`; `tests/.../VideoRepositorySearchTests.cs` | |
| SE3 | Regex search | `mainapp.py`: `catalogue_use_regex_flag` | Done | `re:/pattern/` in the search box (`Services/Search/LibrarySearchQuery.cs`), checked on each video after the index search (`Data/Repositories/VideoRepository.Search.cs`); `tests/.../LibrarySearchQueryTests.cs`, `tests/.../ArchivedLivestreamsAndRegexTests.cs` | Ignores case. Each match has a time limit. |
| SE4 | Choose which fields to search: name, description, author, comments | `mainapp.py`: `catalogue_filter_name_flag`, `catalogue_filter_descrip_flag`, `catalogue_filter_author_flag`, `catalogue_filter_comment_flag` | Partial | `title:`, `uploader:` operators (`Data/Repositories/VideoRepository.Search.cs`); `tests/.../LibrarySearchQueryTests.cs` | Comments aren't searched. |
| SE6 | Sort by upload time, name, download time, database order | `mainapp.py`: `catalogue_sort_mode` (`default`, `alpha`, `receive`, `dbid`) | Done | Sort menu in `Views/LibraryView.axaml`; `VideoRepository.ApplySorting`; `tests/.../UploadDateSortTests.cs`, `tests/.../SearchQueryPlanTests.cs` | Upload date (Tartube's default), title, date downloaded and date added (database order), each either way, also in channel and playlist views. Videos without an upload date come last both ways; they get one from their `.info.json` after start or on the next check. Indexed for large libraries. |
| SE7 | Find videos near a date | Menu **Find videos by date**; `mainwin.CalendarDialogue` | Done | Filters → Near date; `tests/.../LibraryNearDateFilterTests.cs` | |

## Scheduling and automation

| ID | Feature | Tartube | Status | Jo3ba evidence | Missing / notes |
|---|---|---|---|---|---|
| SC2 | Scheduled downloads: at intervals, at startup, at set times | `media.Scheduled.start_mode`; `config.ScheduledEditWin.setup_start_tab` | Done | `Services/SchedulerService.cs`; Subscriptions → Schedules; `tests/.../SchedulerServiceTests.cs` | |
| SC3 | Choose what a schedule runs on | `media.Scheduled.media_list`; `config.ScheduledEditWin.setup_media_tab` | Partial | Chosen channels and playlists, all, or a URL; `tests/.../ScheduleTargetsTests.cs` | Library folders can't be targets. "Schedule checks…" is in channel menus only. |
| SC4 | Per-schedule stop limits and check-only mode | `media.Scheduled.autostop_time_flag`, `autostop_videos_flag`, `autostop_size_flag`, `dl_mode` | Done | Videos, MB and minutes limits; `tests/.../SchedulerServiceTests.cs` | |
| SC5 | Download filters: title text or regex, dates, views, file size, age limit | `options.py`: `match_title_list`, `reject_title_list`, `date_after`, `date_before`, `min_views`, `max_views`, `min_filesize`, `max_filesize`, `age_limit`, `match_filter` | Partial | `Services/DownloadRuleService.cs`, `Services/RuleEvaluator.cs`; Subscriptions → Rules; `tests/.../DownloadRulesViewModelTests.cs` | Rules cover title, uploader, duration, dates, views, resolution and subtitles. No file size or age limit. |
| SC6 | Livestream alerts and recording | `mainapp.py`: `livestream_auto_notify_flag`, `livestream_auto_dl_start_flag`, `scheduled_livestream_flag` | Done | `Services/LivestreamMonitorService.cs`; `tests/.../LivestreamMonitorServiceTests.cs` | |
| SC8 | Auto-delete or remove old downloads | `mainapp.py`: `auto_delete_flag`, `auto_delete_days`, `auto_delete_watched_flag`, `auto_delete_type_flag`, `auto_remove_flag`, `auto_remove_days` | Partial | `Services/AutoDeleteService.cs`; per channel, playlist, folder; `tests/.../AutoDeleteServiceTests.cs` | By days since download, with "only watched" and "keep favourites". No count from the upload date and no "remove from the database only". |
| SC9 | Stop downloads when disk space is low | `mainapp.py`: `disk_space_stop_flag`, `disk_space_stop_limit` | Done | `DownloadQueueManager.cs`; Settings → Library & storage; `tests/.../DriveSpaceTests.cs` | |
| SC10 | Quit the app when downloads or a scheduled download finish | `mainapp.py`: `halt_after_operation_flag`; `media.Scheduled.shutdown_flag` | Done | `Services/QuitWhenDone.cs`; Settings → Downloads → **Quit Jo3ba when all downloads finish**; schedule form → Advanced → **Quit Jo3ba when this run finishes**; `tests/.../QuitWhenDoneTests.cs` | Quits Jo3ba, never the computer, after a 30-second notice with **Stay open**. |
| SC11 | Start downloads when the app starts | `media.Scheduled.start_mode` (`start`) | Done | "At startup" schedules; the queue resumes on start | |
| SC12 | Stop all downloads after a time, a number of videos or an amount of data | `mainapp.py`: `autostop_time_flag`, `autostop_videos_flag`, `autostop_size_flag` | Done | `AppSettings.BatchStopAfterVideos`, `BatchStopAfterSize`, `BatchStopAfterMinutes`; Settings → Subscriptions | Applies to each batch from Download All, a schedule or a rule. |
| SC13 | Per-schedule speed and download limits, priority when schedules overlap | `config.ScheduledEditWin.setup_limits_tab`, `setup_conflicts_tab`; `media.Scheduled.exclusive_flag`, `join_mode` | Missing | | |
| SC14 | Start a schedule some time after the app starts | `media.Scheduled.start_mode` (`start_after`) | Missing | | "At startup" runs at once. |

## Playback

| ID | Feature | Tartube | Status | Jo3ba evidence | Missing / notes |
|---|---|---|---|---|---|
| PL1 | Play in the system's default player | `mainapp.TartubeApp.watch_video_in_player` | Done | **Play videos with** → System default app (Settings → General → Playback); **Open with default app** in Library menus | Doesn't record watch progress. Another program: see PL2 in [Not in Tartube](#not-in-tartube). |
| PL4 | Watching a video marks it as watched | `mainwin.py`: **Play video** calls `mark_video_new(video, False)` | Done | Marks watched at 90%; resumes; Continue watching view; `tests/.../WatchHistoryRepositoryTests.cs` | Built-in player only. |
| PL6 | Watch online, on Invidious, HookTube or another front-end | Menus **Watch on website**, **Watch on Invidious**, **Watch on HookTube**; `mainapp.py`: `custom_invidious_mirror` | Done | `Services/MirrorService.cs`; Settings → Network; `tests/.../MirrorServiceTests.cs` | |
| PL7 | Download and watch | Menu **Download and watch**; `mainapp.py`: `watch_after_dl_list` | Missing | | |

## Import and export

| ID | Feature | Tartube | Status | Jo3ba evidence | Missing / notes |
|---|---|---|---|---|---|
| IE1 | Import a Tartube database | (Jo3ba feature that reads `tartube.db`) | Done | `Services/Import/TartubeImportCoordinator.cs`, `TartubeImportService.cs`, `TartubeDataMapper.cs`; welcome screen and menu; `tests/.../Services/Import/` | Maps channels, playlists, videos, folders, marks and alternative destinations. Reading `tartube.db` needs Python 3. Fixed in PR #166. |
| IE2 | Export the library to JSON and import it back | `mainapp.TartubeApp.export_from_db`, `import_into_db` | Done | `Services/LibraryExportService.cs`; Settings → Library & storage (skip, update or replace); `tests/.../LibraryExportServiceTests.cs` | Site logins are never exported. |
| IE3 | Export to CSV or plain text | `mainwin.ExportDialogue`; `mainapp.py`: `export_csv_separator` | Done | `Services/LibraryTextExportFormatter.cs`; `tests/.../LibraryTextExportTests.cs` | Format chosen by file extension. |
| IE4 | Export part of the library | `mainapp.TartubeApp.export_from_db(media_list)` | Partial | Library batch bar **Export…**; **Export…** of one channel, playlist or library folder (SU18) | Selected videos (JSON only), or one channel, playlist or library folder at a time. Tartube exports several chosen channels, playlists and folders together. |
| IE5 | Export and import download options | `mainapp.TartubeApp.export_download_options`, `import_download_options` | Done | `Services/ProfilePortabilityService.cs`; `tests/.../ProfilePortabilityTests.cs` | Tartube also exports FFmpeg option sets and custom downloads (`export_custom_dl_manager`). |

## Settings

| ID | Feature | Tartube | Status | Jo3ba evidence | Missing / notes |
|---|---|---|---|---|---|
| ST1 | Download folder, yt-dlp and FFmpeg paths | `mainapp.py`: `data_dir`, `ytdl_path`, `ffmpeg_path` | Done | Settings → Downloads, Tools & updates | |
| ST2 | Download option sets (built-in and own) | `options.OptionsManager`; `config.OptionsEditWin`; `config.py`: `setup_options_dl_list_tab` | Done | `Services/ProfilesService.cs`; profile editor; `tests/.../ProfilesServiceTests.cs` | |
| ST3 | FFmpeg conversion of downloaded files | Menu **Process with FFmpeg...**; `ffmpeg_tartube.py` | Done | `Services/ConversionService.cs`; **Convert format…**; `tests/.../ConversionServiceTests.cs` | |
| ST4 | File-name templates | `options.py`: `output_format`, `output_template`, `output_format_list` | Done | `Services/OutputTemplatePresets.cs`, `Services/FileNameTemplate.cs`; presets, a sample name and checks in Settings → Downloads, the profile editor and a channel's or playlist's **Download profile…**; `tests/.../FileNameTemplateTests.cs` | Tartube also has a template per file type (`output_path_list`). |
| ST5 | Themes | Menu **Change theme...** (`mainwin.ChangeThemeDialogue`, MS Windows) | Done | 7 themes in `Themes/`, 3 layouts; `tests/.../ThemeResourceTests.cs` | |
| ST6 | Interface languages | `mainapp.py`: `override_locale`; `po/` | Done | `Services/LocalizationService.cs`, `Services/Loc.cs`, `Localization/*.json`; English, Arabic (right to left), Spanish, French, German; `tests/.../LocalizationCoverageTests.cs` | Every screen, menu, dialog, tooltip, message and notification is translated. Output and error details from yt-dlp stay in English. |
| ST7 | First-run setup | `wizwin.SetupWizWin` | Partial | `Views/WelcomeWindow.axaml` | Get started, Import Tartube library or open download settings. No guided yt-dlp or FFmpeg setup. |
| ST8 | Help | Menus **Show tutorial...**, **About...**; `mainapp.py`: `show_newbie_dialogue_flag` | Partial | F1 shortcut and tips overlay, About | No help pages in the app. |
| ST9 | Reset to defaults | Download options **Completely reset all download options** (`config.OptionsEditWin.setup_name_tab`) | Done | Reset per page and Reset all; `tests/.../SettingsLogicTests.cs` | |
| ST10 | Downloader output: Output tab, terminal and log file | `config.SystemPrefWin.setup_output_outputtab_tab`, `setup_output_terminal_tab`, `setup_output_log_tab` | Done | Queue → Terminal, Show terminal; Settings → Advanced (log level, Copy log, Open log folder) | No log viewer in the app. |
| ST11 | Turn confirmations off | `mainapp.py`: `show_delete_video_dialogue_flag`, `show_delete_container_dialogue_flag`, `dialogue_move_video_flag` | Partial | Settings → General | Three switches: delete video, remove channel, clear queue. |
| ST13 | FFmpeg option sets: file-name changes, optimisation presets, saved and shared | `config.FFmpegOptionsEditWin`; `mainapp.py`: `ffmpeg_reg_dict` | Partial | **Convert format…** (`Services/ConversionService.cs`) | No saved FFmpeg option sets. |

## System integration

| ID | Feature | Tartube | Status | Jo3ba evidence | Missing / notes |
|---|---|---|---|---|---|
| SY1 | Tray icon, start in and close to tray | `mainapp.py`: `show_status_icon_flag`, `open_in_tray_flag`, `close_to_tray_flag` | Done | `Services/Tray/`; `tests/.../TrayViewModelTests.cs` | Close to tray is on by default. |
| SY2 | Desktop notifications | `mainwin.MainWin.notify_desktop`; `mainapp.py`: `operation_dialogue_mode` | Done | `Services/DesktopNotifications/`; a switch per event; `tests/.../DesktopNotificationTests.cs` | |
| SY4 | Check for app updates | Menu **Check for updates**; `mainapp.TartubeApp.on_menu_check_version` | Done | `Services/AppUpdateService.cs`, `AppUpdateApplier.cs`; `tests/.../AppUpdateApplierTests.cs` | Jo3ba also installs them, with checksums and rollback. |
| SY5 | Drag and drop URLs | `mainwin.DropZoneBox`; Videos tab drop target | Done | `Services/UrlDropParser.cs`; `tests/.../UrlDropAndShortcutTests.cs` | Also `.url`, `.webloc`, `.desktop` and `.txt` lists. |
| SY7 | Context menus | `mainwin.py` popup menus | Done | Library, Queue, Subscriptions; `tests/.../QueueContextMenuTests.cs` | |
| SY8 | System information (tool versions, folders, test a command) | Menus **Show Tartube install folder**, **Test system command**; `config.SystemPrefWin.setup_general_application_tab` | Partial | About (yt-dlp, .NET, Avalonia), FFmpeg version in Settings, Copy log | No single system-info panel; About doesn't show FFmpeg or the OS. |
| SY9 | Sound an alarm when a livestream starts | `mainapp.TartubeApp.play_sound`; `mainapp.py`: `sound_custom`, `livestream_auto_alarm_flag` | Done | `Services/LivestreamAlarm.cs`; **Settings → Subscriptions → Livestreams → Sound an alarm when a stream starts**; `tests/.../LivestreamAlarmTests.cs` | A built-in sound (chime, bell, beeps) or a sound file, played with LibVLC beside the notification, once per stream. No alarm for one video only. |

---

## Not in Tartube

These rows were in the earlier list, but Tartube's code doesn't have the feature. They aren't counted above. The ones Jo3ba has are in [Beyond Tartube](#beyond-tartube).

| Old ID | Feature | What Tartube has instead | Jo3ba |
|---|---|---|---|
| DL37 | Dubbed and extra audio tracks | Only `audio_multistreams` in `options.py` | Done |
| DL43 | Merge or repair split video and audio downloads | Nothing | Done (Repair Split) |
| SU5 | Several URLs per channel | One `source` URL per channel | Done |
| SU7 | Move misplaced videos into their channel folder | Moving a video moves its file | Done |
| SU13 | Playlist order kept | Videos are sorted by upload time, name, download time or database order | Partial |
| LI9 | Tags and collections | Folders only | Done |
| LI22 | Rename a video or its file | Download with a chosen name (DL60) | Done |
| LI23 | Copy (not move) a video into another folder | A video is in one container | Missing |
| SE2 | Ranked full-text search with operators | A plain text or regex filter | Done |
| SE5 | Saved searches | Nothing | Done |
| SC1 | Periodic background check | Scheduled downloads at regular intervals (SC2) | Done |
| SC7 | Run a schedule missed while the app was closed | Nothing | Done |
| PL2 | Choose an external player program | The system's default player only | Done |
| PL3 | Built-in player | Nothing | Done |
| PL5 | Continuous play, shuffle, repeat | Nothing | Done |
| IE6 | Export and import app settings | Nothing (only download options, FFmpeg options and custom downloads) | Done |
| IE7 | RSS feeds | Only a stored RSS URL per channel, used to spot livestreams | Missing |
| ST12 | Search settings | Nothing | Done |
| SY3 | Start with the system | Nothing | Done |
| SY6 | Keyboard shortcuts | Menu mnemonics only | Done |

---

## Beyond Tartube

Things Jo3ba does that Tartube doesn't:

- **Built-in player** (LibVLC) in its own window: resume position, dubbed audio tracks and subtitles, playback queue with shuffle and repeat, keyboard control.
- **VPN routes:** per download or per channel, through WireGuard tunnels run by the app (no system VPN change), with automatic Proton VPN setup (experimental) and failover to another server when YouTube blocks one. See [features/vpn-routes.md](features/vpn-routes.md).
- **In-app updates** from GitHub Releases with SHA-256 checks and rollback. See [features/self-update.md](features/self-update.md).
- **Dubbed audio downloads:** each dub saved as its own file next to the video.
- **Repair Split:** finds downloads left as separate video and audio files, merges them losslessly and checks the result with ffprobe.
- **Ranked full-text search** (SQLite FTS5) with search operators, filters by length, size, quality and format, and saved searches.
- **Tags and collections** on top of folders.
- **Subscriptions:** several URLs per channel, moving misplaced videos into their channel folder, background checks, and running schedules missed while the app was closed.
- **Site logins in the system's password store**, never written to the log or the yt-dlp command line.
- **Library tools:** Find duplicates, Missing files check, database check and compact, several databases, backup restore.
- **Playback with another program:** any player, with its own arguments (PL2).
- **Settings export and import**, without passwords or keys (IE6).
- **Interface:** three layouts, seven themes, hover preview of downloaded videos (four still frames, needs FFmpeg), Settings search, keyboard shortcuts, start with the system.
- **Privacy-safe log:** `app-*.log` hides URLs, titles, names and paths, so it can be shared.
- **`mio` command line** that drives the app's windows, plus a `--headless` mode, used for automated tests. See [../CLI.md](../CLI.md).
