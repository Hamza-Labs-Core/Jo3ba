# Settings

Settings is one panel with a list of pages on the left and the chosen page on the right. A search box above
both filters every page at once. In a window narrower than 640 px the page list becomes a drop-down and each
control moves under its text.

## Pages, in order

| # | Page (`SettingsSection`) | What is on it |
|---|---|---|
| 1 | General (`General`) | Interface language (the computer's, which a new installation starts with, or one of fifteen, British and American English among them); theme; layout style; *Library & browsing*: continuous scroll, video hover preview, card size (tiny to enormous), the days the Recent view shows (0: since the latest download session started), show nicknames, show frames, show marks; *Dragging videos into other apps*: the video file, its web address, its name, its thumbnail's path, its errors and warnings, a line before each video; *Playback*: play videos with (built-in player, system default app, another program), and for another program: players found on this computer, player program (Browse…), player arguments with `{file}`; *Notifications*: start with the system, tray icon, minimise / close to tray, system notifications with a switch per event (download finished, download failed, new videos found by a check, backup failed, livestream started or ended, low disk space or auto-delete, every operation that ends), only when the window is hidden; *Clipboard*: watch, add without asking, ignore repeats, title and thumbnail, hide after N seconds, check all the time + interval; *Confirmations*: before removing a video, before removing a channel or playlist (each, when off, with a switch to delete the files too), before clearing the queue, before deleting a tag or collection, before deleting a rule or schedule, before moving dragged videos |
| 2 | Downloads (`Downloads`) | Download folder (Browse / Open); external downloader (path, extra arguments, aria2c preset); downloads at the same time; downloads from one site at the same time; fragments at the same time; pause between downloads (seconds) and longest pause (random between the two); restart stalled downloads (stalled after, minutes; restarts before failing); resume unfinished downloads at start; quit Jo3ba when all downloads finish; *File names*: file-name template with presets and a sample name, only plain letters, names that also work on Windows, maximum length, characters to replace and what with, a name and a folder for each file type (and a folder for unfinished downloads), use these names as they are; never overwrite files; use the upload date as the file's date; *Saved with each video*: thumbnail, description, video details (.info.json), video comments, most comments per video, keep comments in the database too, get comments with checks, dubbed audio tracks, audio tracks of a video with several languages (one, every language, chosen languages) and the audio languages, embed the thumbnail, embed video details, where each of video details, description, thumbnail and subtitles goes; shortcut to the video's page (none, for this system, .url, .webloc, .desktop); *Drop zones*: name, profile and folder of each, add and remove; *Custom downloads*: name and profile of each, check for new videos first, download YouTube videos from a mirror first and which mirror, wait before each video (shortest and longest), only videos with subtitles and their languages, livestreams (all, leave out, only), add and remove; *Advanced: unfinished files & archive*: keep unfinished (.part) files, use the yt-dlp download archive, where it is kept (one file, or one beside the videos in each folder), use it outside the library too, archive file path; *Advanced: failed downloads*: retries of a failed download, wait before the first retry (doubles for each next one), wait when the site limits downloads (minutes, HTTP 429; holds that site's other downloads), wait after a failed download; *Advanced: waits yt-dlp makes*: wait between requests, wait before each download, longest wait before each download, wait before each subtitle file; *Advanced: listing formats and subtitles*: extra arguments for the list of formats, extra arguments for the list of subtitles; *Advanced: errors and warnings to ignore*: videos not found, copyright, age restriction, own list, lines are regular expressions |
| 3 | Quality & formats (`Quality`) | Video quality; highest resolution for all downloads; *SponsorBlock*: mode and segments; *Download profiles* (built-in and own, editor with subtitles, SponsorBlock, playlist range (from and to, or an item list) and order, *Chapters*: split into chapters, remove chapters matching; *Format and conversion*: format string, remux video, re-encode video, thumbnail format, fragments at the same time; *Advanced yt-dlp options*: stop a check at the first downloaded or left-out video, the list's own files, skip the rest after errors, throttled rate, several video streams, free formats, unplayable formats, HLS split, full .info.json, list checked videos in the archive) |
| 4 | Subtitles (`Subtitles`) | `SubtitleSettingsPanel`, bound to `MainWindowViewModel.Subtitles`: save subtitles, all or chosen languages, languages to save, include auto-generated, include live chat, subtitle format, own format list with fallbacks, convert to this format, embed in video file |
| 5 | Subscriptions (`Subscriptions`) | Check in the background (on or off, with the next check time); check for new videos every N minutes (applies at once); stop checking a channel after N known videos (also for playlists; count videos that rules leave out); mark videos that are no longer listed, and up to which age; *Stop each batch*: after N videos, N MB/GB, N minutes; *Livestreams*: watch upcoming and live streams, check interval, notify when a stream starts / ends, sound an alarm when a stream starts (chime, bell, beeps or a sound file, with Play), stop watching after N hours, look for new streams in feeds (days back), record automatically, record from the beginning, recordings at once, end a recording after N minutes without data, when a stream ends |
| 6 | Network (`Network`) | *Signing in*: cookies from a browser, browser profile, keyring (Linux); *Accounts*: site logins (user name and password or a cookies file); *Other logins* (advanced): video password, two-factor code, Adobe Pass TV provider, user name and password, use a .netrc file and its place, use yt-dlp's own config file and its path; *Speed limit*: on/off, maximum KB/s with presets, whether speed limits are for each download or for all downloads together; *Other limits at set hours*: on/off, from, until, days, limit the speed and maximum speed during these hours, downloads at once during these hours; *Proxy*: on/off, proxy mode (one proxy or rotate through a list), kind, server, port, user name, password, proxy list; *Advanced: timeouts, retries and IP*: connection timeout, retries, page retries, source address, IP version (automatic, IPv4 only, IPv6 only), geo-restriction bypass (with a country code or an address block), proxy for country checks, user agent, referer, don't check security certificates, read video details without encryption; *Proton VPN*: automatic setup (with a browser choice), import a folder of WireGuard files, clear blocked servers, server list, countries; *Advanced: manual external gateways*; *Mirrors (Invidious / Piped)*: on/off, use for Open in browser, use as download fallback, mirror instances (add, test, remove, choose the active one) |
| 7 | Library & storage (`Library`) | *Databases*: active database, rename, switch, open folder, remove from list, create a new database, add an existing .db file; *Your library*: export, import (choose the folders, channels and playlists, with or without videos), separator in CSV exports, data folder, rebuild the search index, database maintenance (check, tidy & compact), deleted videos (let checks find them again), timestamps and comments of all videos (read again, clear); *Library folders*: move files with their library folder; *Scan Files*: how names and titles are matched, number of characters; *Your settings*: export settings, import settings (shows the changes, asks first, backs up the old settings); *Backups*: mode, how many, back up now, open folder, restore; *Clips*: names, folder, title for clips without one, exact cuts, open the folder when they are done; *Storage*: drives and free space, pause downloads below N GB free, empty the Temporary folder when Jo3ba closes, or open it then, library size (Analyze, largest videos, size per channel), auto-delete master switch (asks before it turns on) with its defaults (older than N days, only if watched, keep favourites, count from the upload date, remove from the library and keep the files, also run after downloads), preview per item, Delete now (asks first); *Download history*: the whole library's downloads or upload dates per day, week or month, or its file sizes or lengths, as bars or a line |
| 8 | Tools & updates (`Tools`) | *yt-dlp*: program path with downloader presets (yt-dlp, yt-dlp_x86, youtube-dl; or the name or path of any other fork; a note says what is left out), leave out yt-dlp's own options for other downloaders, installed version + update, check at start, install without asking, update before downloads; JavaScript runtime (yt-dlp's choice, Deno, Node.js, Bun, QuickJS) and its program; *FFmpeg*: program path, installed version, Check, Install / Update FFmpeg; *Streamlink*: where it is, Install / Update Streamlink (Windows; elsewhere how to install it); *Jo3ba*: version, check for app updates, download update / restart and update, check at start, include beta versions |
| 9 | Advanced (`Advanced`) | Log detail; *Terminal*: what Queue → Terminal shows of yt-dlp (commands, output, leave out progress lines, leave out JSON, errors and warnings of checks, errors and warnings of downloads); *Downloader log*: summaries (commands, output stages, errors, metadata, progress) and the full text (commands, output, leave out progress lines, leave out JSON, errors and warnings); SponsorBlock server; *Splunk logging* (see [splunk.md](splunk.md)); reset all settings |

## How a page is built

- `Views/SettingsView.axaml` holds the search box, the page list and one `SettingsPage` per section. A
  `SettingsPage` shows the page title, its description and a **Reset to defaults** button.
- Each page's fields live in their own file: `Views/Settings/Sections/<Name>Section.axaml`. Its `DataContext`
  is the `MainWindowViewModel`; the Settings logic is `MainWindowViewModel.SettingsScreen`
  (`ViewModels/Settings/SettingsViewModel.cs`).
- Every field is a `SettingRow` (`Views/Settings/SettingRow.cs`): `Title`, a one-line `Description`, optional
  `Keywords` for search, and the control as its content. Use the `Stacked` class for wide controls (paths, lists),
  `Nested` for an option that depends on the row above, and wrap rarely needed rows in
  `<Expander Classes="SettingsAdvanced" Header="Advanced: …">`. Group rows under
  `<TextBlock Classes="SettingsGroupTitle" Text="…"/>`.
- Give every control `AutomationProperties.Name` (usually the row title); the CLI tests find controls by it.
- Toggles are `ToggleSwitch` with empty `OnContent`/`OffContent`; numbers are `NumericUpDown` with the unit as a
  `TextBlock Classes="Meta"` next to it; folders and programs get a TextBox plus **Browse…**.

## Saving, checking and resetting

- Settings save by themselves 0.4 s after a change and when the panel closes (`SettingsAutoSaver`). The header
  says *All changes saved*, *Not saved: N fields need fixing* or that saving failed (with **Try again** and the
  error to copy). Every save is logged with the names of the changed settings, never their values.
- All pages bind to the application's single `AppSettings` object; no page keeps a copy of its own.
- `SettingsValidator` checks values; a problem appears under its row through
  `Problem="{Binding SettingsScreen.Problems.<Field>}"`. Errors hold the save, warnings do not. To check a new
  field, add a constant to `SettingsFields`, a check to `SettingsValidator`, and a property to `SettingsProblems`.
- `SettingsDefaults.Reset(settings, section)` decides what each page's **Reset to defaults** touches. Add a new
  setting there, under its page.

## Exporting and importing settings

`Services/SettingsPortabilityService.cs` writes the settings file and reads it back. The file has `format`
(`jo3ba-settings`), `formatVersion`, `appVersion`, `exportedAtUtc`, `pathsFromThisComputer` and `settings`, which
holds the same names and values as `settings.json`.

- `Secrets` (proxy user and password, Splunk token, DeepL key, VPN routes and gateways) and `ThisComputerOnly`
  (records such as the welcome screen, update checks and starting with the system) are never written, and are kept
  when a file has them.
- `ProgramPaths` (programs, their arguments and yt-dlp's config file) are written but never taken from a file: add every
  new setting that chooses a program or what is passed to one. `CreatedPaths`
  are taken when they, or the folder they go in, exist.
- A newer `formatVersion` is refused; unknown settings are ignored; a value of the wrong kind is skipped.
- Import only sets the values that changed, in the objects the app already holds, so watchers keep working.

A new setting is exported by itself. If it is a secret or belongs to one computer, add it to one of these lists.

## Adding a setting

1. Add the property to `AppSettings` (or its nested settings class).
2. Add one `SettingRow` to the page's section file.
3. Add its default to `SettingsDefaults` under the same page, and a check to `SettingsValidator` if it can be
   wrong.
4. Test the logic in `tests/MakeItOffline.Tests`; reach the control from `tests/MakeItOffline.Cli.Tests/Tour.cs`
   (`SettingsAsync`) so `CoverageTests` passes, and add a CLI test that it is saved and used.

Some settings belong to one channel, playlist or library folder and are not on a Settings page: its download
profile, its own file names (in **Download profile…**), VPN route, library folder and **Auto-delete…** (switch and own
days) are in its menus in Subscriptions and the Library. Auto-delete there only works while the Settings switch is on.
**Remember URLs I haven't added** (`Download.RememberPendingUrls`, `Download.PendingUrls`) is in **Add Multiple** in the
Queue. The kept URLs stay on this computer: a settings export leaves them out.

File names (`Models/FileNameRules.cs`, `Services/FileNameTemplate.cs`) can be set in three places, and the first one
set is used whole: the channel's or playlist's own (`Channel.FileNames`, `Playlist.FileNames`, JSON), the download
profile's (template and the file-name columns of `DownloadProfile`), then `AppSettings.Download.FileNames`. They
hold no path except the folders by file type (`TypeFolders`, `DownloadProfile.FileTypeFolders`): a sub-folder of the
video's folder or a full path, mapped with `AppPaths.MapLegacy` when read; a profile import keeps only sub-folders. A
file whose type has a folder of its own, or a name used as it is (`ExactTypeNames`), cannot be found by the video's
name: the download records the path yt-dlp reports in `Video.SeparateFiles` (`Data/SeparateFiles.cs`), and code that
needs a video's files calls `MisplacedVideoMover.CompanionFiles(Video)`, not the overload with a path.

## Network options and the proxy list

- **Who wins.** For timeouts, retries, source address and IP version (`AppSettings.Network`,
  `Services/NetworkArguments.cs`): through a VPN route, the route's own short limits, with the source address and
  IP version left out; then a download profile's extra arguments (an option they set is not added again); then
  Settings; then yt-dlp's defaults for empty fields. Profiles have no network fields of their own: their extra
  arguments are the per-profile override.
- **Proxy mode.** **Use a proxy** stays the on/off switch. `ProxySettings.UseList` picks the list over the one
  proxy, so settings saved before the list existed keep working. The list (`ProxySettings.ProxyList`, checked by
  `Models/ProxyList.cs`) is used per download by `DownloadService`, with `Services/ProxyRotator.cs` handing out the
  next proxy and keeping blocked ones resting. A download on a VPN route never uses the list.
- **What uses the proxy.** Everything that reads from a site, through `Services/SettingsProxy.cs`: downloads, checks,
  playlist lists, comments and metadata by yt-dlp, and the app's own requests for feeds and pictures, also the web
  pictures the windows show (`Services/SettingsProxyHandler.cs`). Checks take the next free proxy of the list and do not
  try another one when it fails. While the list has no usable proxy nothing is requested. One proxy that is on but not
  valid is ignored with a warning in the log, and requests go out without it. "Play online" does not use it: the player opens the address it gets without a proxy.
- **Proxies FFmpeg cannot use.** FFmpeg takes only `http://` proxies and connects directly with any other (SOCKS,
  `https://`). `Services/FFmpegProxy.cs` then keeps it off the network: yt-dlp downloads HLS itself, a part of a video is
  cut out of the whole one (`WholeVideoForParts`), and what only FFmpeg can fetch, such as an HLS livestream, fails with
  the reason.
- **Passwords.** Proxy addresses are never logged with their user name and password: `ProxyList.Redact`, and
  `LoginConfigFiles.Redact` for the download output and error messages.

## Where new settings go

Put a setting on the page whose description in the list fits it (`SettingsViewModel.Categories`): General for
how the app looks and behaves (including which player plays videos), Downloads for what one download does and saves, Quality & formats for quality,
profiles and SponsorBlock, Subtitles for subtitles, Subscriptions for checks and livestreams, Network for
sign-in, speed, proxy, VPN and mirrors, Library & storage for the database, backups and disk space, Tools &
updates for yt-dlp, FFmpeg and app updates, and Advanced for logging and anything most people never change.
Rules and schedules are tabs of the Subscriptions screen, not settings. A schedule's own speed limit, downloads at
once and priority (its **Limits**) replace those of Settings → Network and Downloads for its downloads only.

A new page needs a value in `SettingsSection` (the order of the enum is the order of the list), an entry in
`SettingsViewModel.Categories`, a `SettingsPage` in `SettingsView.axaml`, a case in `SettingsDefaults.Reset`, and
its section file.
