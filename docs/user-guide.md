# Jo3ba User Guide

This guide covers Jo3ba 1.0.0-beta.75.

## Contents

1. [Install](#install)
2. [First start](#first-start)
3. [The main window](#the-main-window)
4. [Download videos](#download-videos)
5. [The Queue](#the-queue)
6. [Download profiles](#download-profiles)
7. [The Library](#the-library)
8. [Play videos](#play-videos)
9. [Subscriptions](#subscriptions)
10. [Move from Tartube](#move-from-tartube)
11. [Settings](#settings)
12. [Network: cookies, logins, proxy, VPN and mirrors](#network-cookies-logins-proxy-vpn-and-mirrors)
13. [Storage, backups and databases](#storage-backups-and-databases)
14. [Updates](#updates)
15. [Keyboard shortcuts](#keyboard-shortcuts)
16. [Known limits](#known-limits)
17. [Troubleshooting](#troubleshooting)
18. [Where files are kept](#where-files-are-kept)

---

## Install

Download the archive for your system from
[GitHub Releases](https://github.com/Hamza-Labs-Core/Jo3ba/releases):

| System | File |
|---|---|
| Windows x64 | the Windows x64 `.zip` |
| Linux x64 | the Linux x64 `.tar.gz` |
| macOS on Apple Silicon | the macOS arm64 `.tar.gz` |

`SHA256SUMS.txt` on the same page lists the checksum of each file. Each build is self-contained: you do not need
to install .NET. There is no installer and no build for Intel Macs.

1. Extract the archive into a folder you can write to, for example a folder in your home or user folder. The
   app updates itself in place, so avoid read-only folders such as `C:\Program Files`.
2. Start the program in that folder (the `.exe` file on Windows). On Linux, make it executable with `chmod +x` first.

What else you need:

- **yt-dlp** does the downloading and is not included. Install it so that `yt-dlp` is on your PATH, or choose
  the program in **Settings → Tools & updates → yt-dlp program**.
- **FFmpeg** is needed to join video and audio, embed subtitles and thumbnails, use SponsorBlock, download clips,
  convert formats and repair split downloads. **Settings → Tools & updates → Install / Update FFmpeg** installs it
  on Windows and Linux. On macOS, install it yourself (for example `brew install ffmpeg`) and choose it under
  **FFmpeg program**.
- **VLC** on Linux: the player uses the system's VLC (libvlc). Install it with your package manager, for example
  `sudo apt install vlc`. Windows and macOS builds include it.
- **Python 3** only if you import a Tartube database (see [Move from Tartube](#move-from-tartube)).

---

## First start

The welcome screen offers two shortcuts:

- **Open download settings** opens **Settings → Downloads**. Set the **Download folder** there. Each channel gets
  its own folder inside it. The default is a folder in your Videos folder (Movies on macOS).
- **Import Tartube library** opens the Tartube import.

The welcome screen also says whether **yt-dlp** and **FFmpeg** were found. For each, **Install** downloads it into
Jo3ba's tools folder (FFmpeg on Windows and Linux; on macOS install it with Homebrew), **Choose…** uses a copy you
already have, and **Look again** checks again.

Later, **Settings → Tools & updates** shows the **Installed version** of yt-dlp. If it shows none, see
[Troubleshooting](#troubleshooting).

---

## The main window

The main window has three areas: **Library**, **Queue** and **Subscriptions**. The top bar also has
**Add Download**, **Import** (the Tartube import), **Settings** (gear) and **More options** (**View Logs**,
**Keyboard Shortcuts**, **About**, **Exit**). The search box at the top searches the library.

**Settings → General → Layout style** switches between three layouts (Cinema Vault, Archival Deck and Three-Pane
Studio). **Theme** chooses one of eight color themes; **Jo3ba Gold** matches the logo. Both change right
away.

---

## Download videos

### Add a download

1. Click **Add Download** (or press `Ctrl+N` or `Ctrl+D`).
2. Paste a video or playlist URL under **Video or Playlist URL**. A YouTube channel's address opens **+ Add** in
   Subscriptions with the address filled in.
3. Optionally:
   - **List Formats** asks the site which formats and subtitles it has for this video. Then:
     - **Format for this download** picks one format (best first, with its resolution, codecs and size). The first
       entry, **Profile's quality**, keeps what the profile or Settings choose. A format with a picture but no sound
       gets the best sound added.
     - **Subtitles for this download** lists the written subtitles, then the auto-generated ones. Tick the
       languages to save with this download. They are saved in the format Settings → Subtitles chooses. With none
       ticked, the profile or Settings decides.
     - Changing the URL clears both lists, so a pick never goes to another video.
   - **Save to** changes the folder for this download.
   - **Classic mode (don't add to library)** saves the file to the chosen folder only. It does not appear in the
     Library.
   - **Temporary download (emptied when Jo3ba closes)** saves the video in the library's Temporary folder. See
     [Temporary folder](#temporary-folder).
   - **VPN route** chooses how this download connects. See [VPN routes](features/vpn-routes.md).
   - **Download profile** chooses quality and format. See [Download profiles](#download-profiles).
   - **Clip / Time Range** downloads only part of the video, for example from `0:30` to `2:15`. Leave one field
     empty to start at the beginning or run to the end. Every time range is saved as its own file, such as
     "Video (2).mp4".
   - **Format** takes a yt-dlp format string, for example `137+140` or `bv*[height<=720]+ba/b`. It wins over the
     profile's quality.
   - **File name** names the downloaded file (without the extension, which yt-dlp chooses). Characters a file name
     can't have are refused. If another file has the name, a number is added.
   - **Add to the library without downloading** only fetches the video's details and lists it as not downloaded.
4. Click **Download**.

### Other ways to add downloads

- **Queue → Add URL**, **Add Multiple** or **Import File** (a text file of URLs).
- In **Add Multiple**, put URLs on lines of their own or several on one line. Text beside a URL is ignored. Lines without
  a URL stay in the list and are not added. **Download profile** applies to all of them.
- **Add Multiple** has more choices. **Classic mode (don't add to library)** saves the videos to the folder you
  choose, without library entries. Only the video is saved there, without the thumbnail, description and details files. **Remember URLs I haven't added** keeps what you typed for the next time, also after
  Jo3ba closes.
- **Add Multiple** and **Import File** can also put the videos into a library folder, and **Add to the library without
  downloading** only lists them as not downloaded. Videos that are there already stay in the list.
- **Download outside the library…**, in the menu of a video or a queue row and in the bar of selected videos, opens
  **Add Multiple** with those URLs and **Classic mode** ticked.
- **Drag and drop**: drop a link from a browser, selected URL text, a `.url`, `.webloc` or `.desktop` shortcut, or a
  `.txt` file of URLs onto the window. One link opens Add Download. Several links are queued.
- **Video and audio files** dropped on the window are added to the library. They stay where they are on your disk. With a
  library folder open in the Library, they go into that folder. A file whose name or details give the address of a video
  that has no file yet is linked to that video.
- **Drop zones**: make them in **Settings → Downloads → Drop zones**, each with a name, a download profile and a
  folder. While you drag links over the window, the zones show; links dropped on a zone are queued with its profile
  and folder.

### Custom downloads

A custom download is a named way of downloading channels, playlists and library folders, like Tartube's custom
downloads. Make them in **Settings → Downloads → Custom downloads** with **Add a custom download**. Each has:

- a **name** and a **download profile** (**Use settings** keeps each channel's or playlist's own profile);
- **Check for new videos first**: off queues only the videos the library already knows and has not downloaded;
- **Download YouTube videos from a mirror first**: the active mirror of **Settings → Network**, or one you pick. When
  the mirror can't download a video, YouTube itself is tried. Logins and cookies are never sent to the mirror;
- **Wait before each video**: a number of seconds, or a random wait between two numbers;
- **Only videos with subtitles**: only videos with subtitles made by their creator (auto-generated captions don't
  count), optionally in the languages you type (`en, fr`);
- **Livestreams**: all videos, or leave out or take only livestreams, live and upcoming streams, or finished ones.
  Streams that are live when it runs are recorded, unless the choice leaves them out. With **Only videos with
  subtitles**, only **Only live streams, recorded now** records; the others wait for the end of a stream;
- **Cut each video into clips at its timestamps**: once a video is downloaded, it is cut at its chapters or the times in
  its description. The whole video is kept. Videos without timestamps, and those SponsorBlock removed parts from, are
  not cut.

Choose **Export…** on a custom download to save just that set as a Jo3ba JSON file. On the other
installation, use **Import…** next to **Add a custom download**. The file includes the profile and
the mirror it uses, and importing adds them if you don't have them. A new mirror stays switched off until you make it
the active mirror in **Settings → Network**. An external downloader is never in the file, because it is a program on
your computer. Extra arguments that could reach your files, logins or other servers are left out, and the message names
them. The imported set gets a numbered name if the old name is taken. Existing queued downloads don't change.

To run one, choose **Custom download…** in the menu of a channel, a playlist or a library folder (a folder takes its
subfolders and the videos you moved into it by themselves too), or tick channels and playlists in Subscriptions and click **Custom download…** above the list. **Custom
download all…** takes every channel and playlist, and the videos that belong to none; those with **Don't check** on are not checked. Pick the custom
download and click **Run custom download**. **Stop** ends a run; videos already in the queue stay there. Each video is queued as a download of its own. A video that the
subtitle or livestream choice leaves out shows **Skipped by its custom download** in the queue and stays not
downloaded. Videos without subtitles and streams that had not ended are looked at again after a day, the others when you
change the choice. Channels and playlists with **Don't download** on are left out.
- **Clipboard**: copy a YouTube, Vimeo or Dailymotion link, then open **Add Download**: the link is filled in, and a
  video's title is shown. Jo3ba does not look at the clipboard otherwise, unless you turn on **Settings → General →
  Watch the clipboard for video links**; it then offers to download links you copy. Jo3ba looks when its window comes to
  the front, or always with **Check the clipboard all the time**. **Add copied links to the queue without asking**
  skips the question.
- The tray icon's menu has **Add download…**.

### Duplicates

If a video is already in the library or the queue, the app says so and offers **Download anyway**, **Skip** and
**Open folder**.

### Livestreams

A URL of an upcoming or running livestream asks whether to **Record** it or **Queue anyway**. See
[Livestreams](#livestreams).

---

## The Queue

The Queue has four tabs:

- **Downloads**: what is downloading, waiting, finished or failed, with speed and progress. The toolbar has **Add
  URL**, **Add Multiple**, **Import File**, **Start**, **Stop**, **Pause All**, **Resume All**, **Retry Failed**,
  **Clear Done** and **Clear Queue**, and **Concurrent downloads**. **Stop** lets the running downloads finish and starts
  no more, also when a video is added or a check finds one, until you click **Start** or **Resume All**. While
  downloads wait for that, a line above the status bar says so on every page.
- **Operations**: background work such as channel checks, scans, imports, metadata refreshes and auto-delete runs. The last 300
  stay until Jo3ba closes; older ones only while they run or have videos to download.
  Each one says what it did. A check's operation has **Download All** for the new videos it found.
- **Terminal**: the live output of yt-dlp and other tools, after the command that was run (passwords are hidden).
  Right-click for **Copy**, **Copy all** and **Select all**. The tab **Library changes** opens with the first change and
  lists what Jo3ba did to your files and library since it started: renames, moves, deletions, conversions, clips, scans,
  repairs, imports and backups. You can close it; the next change opens it again.
- **Errors**: failed downloads and failed operations, with **Retry**, **Copy error details** and **Clear Errors**.

Right-click a download for **Pause**, **Resume**, **Retry**, **Cancel**, **Set Priority** (High, Normal, Low),
**Move Up**, **Move Down**, **Move to Top**, **Move to Bottom**, **Copy URL**, **Open output folder**, **Open URL in
browser**, **Open on** (a mirror), **Download outside the library…**, **Show in library**, **Open terminal**,
**Details…** and **Remove**. **Same channel or playlist** selects or cancels every download of the video's channel or
playlist; a recording in progress is left alone. A finished download also has **Play** and **Convert format…**; others have **Download and
watch**, which puts the download first and plays it.

Tick downloads, or click **Select all**, to act on several at once: **Pause**, **Resume**, **Retry**, **Move to Top**,
**Cancel**, **Remove** and **Select none** appear in the toolbar. Each works on the ticked downloads it fits.

The queue is kept when you close the app. **Settings → Downloads → Resume unfinished downloads when the app
starts** continues downloads that were running.

**Settings → Downloads → Quit Jo3ba when all downloads finish** closes Jo3ba when the queue has nothing waiting or
downloading. A notice gives you 30 seconds to click **Stay open**. It quits Jo3ba only, never the computer.

When a download fails because the site needs a login, it offers **Add login**. Save the login, then retry.

### Failed downloads: retries and waits

A download that fails with an error a retry may fix (a network error, "Too many requests", an unknown error) is
tried again by itself. Errors a retry can't fix, such as a login, a removed video or a full drive, are not retried.
**Settings → Downloads → Advanced: failed downloads** sets how:

- **Retries of a failed download**: how often it is tried again before it is Failed (2 by default; 0 turns retries
  off).
- **Wait before the first retry**: 5 seconds by default. Each next retry waits twice as long.
- **Wait when the site limits downloads**: after "429 Too Many Requests", wait this many minutes before trying again
  (twice as long each next time), and start no other download from that site meanwhile. 0 (the default) waits as
  for other errors. 15 minutes is a good start for a site that limits you often.
- **Wait after a failed download**: no new download starts for this many seconds after one failed (0 by default).
  **Pause between downloads** still counts from the start of each download, whether it worked or not.

The queue row says **Trying again in …** while a download waits. **Retry** in its menu tries a Failed download again
at once.

Up to 32 downloads can run at the same time. **Downloads from one site at the same time** still applies.

yt-dlp can keep a download archive, a list of what it downloaded, and skip those videos later (**Settings → Downloads**,
off by default). Choose **Where the archive is kept**: one file, or a `ytdl-archive.txt` in each folder with its videos.
**Also outside the library** uses it for downloads that are not added to the library. A download skipped because of the
archive says so.

---

## Download profiles

A profile is a saved set of quality, format and yt-dlp options. Manage them in **Settings → Quality & formats →
Download profiles**.

- Built-in profiles: **Best Quality**, **1080p**, **720p**, **480p**, **Audio Only (MP3)** and
  **Audio Only (Best)**. **Clone** one to change it.
- **New profile** opens the editor: name, audio only, video quality, container, audio format and quality, embed
  thumbnail and metadata, subtitles, SponsorBlock, chapters, file-name template, external downloader and extra
  yt-dlp arguments, and a playlist range (see [Playlist ranges](#playlist-ranges)). Under **Format and conversion**:
  a format string (`-f`) used instead of the quality, **Remux video** and **Re-encode video** to another container
  (needs FFmpeg), the thumbnail format, and fragments downloaded at the same time. Options that run programs or write
  files elsewhere (such as `--exec`, `--netrc-cmd`, `--downloader`, `--ffmpeg-location` and `-o`) are not allowed, also when shortened
  or in an imported profile.
  - **Reset to defaults** puts every option back to a new profile's and keeps the name and description. **Cancel** takes it back.
  - **Container**: MP4, MKV, WebM, MOV, AVI or FLV, used when picture and sound are merged. AVI and FLV hold few formats
    and no thumbnail: Jo3ba merges into MKV when a video doesn't fit, and leaves the thumbnail out.
  - **Keep the files from before merging or converting** leaves them next to the video. They are not library items.
  - **Faults in a file**: what yt-dlp does about known faults (fix when possible, nothing, only warn, always fix).
  - **Audio format**: MP3, M4A, AAC (an `.m4a` file), Opus, Vorbis (`.ogg`), FLAC or WAV. FLAC and WAV ignore the audio
    quality, and WAV files cannot hold a thumbnail.
  - **Use only these options**: a download follows the profile's extra arguments and ignores the rest of the profile and
    of Settings, logins too. Jo3ba still adds the folder and file name, the VPN route or proxy and what it needs to
    follow the download.
  - **Extractor arguments**: one site per line, as yt-dlp's `--extractor-args` takes them, such as
    `youtube:player_client=android`.
  - On a VPN route, a proxy in the extra arguments is left out, and a format only picks what yt-dlp can download through
    the route. If an option cannot be kept on the route, the download stops and says why.
  - **Post-processor arguments**: one per line, as yt-dlp's `--ppa` takes them, such as
    `Merger+ffmpeg_o:-movflags +faststart`.
- **Advanced yt-dlp options** holds rarely needed options. Those under **Channels and playlists** act when the list is
  checked or while its videos wait in the queue. The others act on each download.
- Under **Network**, a profile can have its own timeout, retries, page retries, source address and IP version. Empty
  fields follow Settings → Network.
- **Chapters** (needs FFmpeg; without it the video downloads whole and a notice says why):
  - **Split into chapters** also saves one file per chapter, in a `<title> - chapters` folder next to the video,
    named `001 Chapter title.mp4` and so on. The video itself stays whole and is the item in the library. The
    chapter files are not library items: they are not moved or deleted with the video.
  - **Remove chapters matching** cuts chapters out of the file. Enter a regular expression for chapter titles, for
    example `(?i)intro|outro`, or a time range that starts with `*`, for example `*10:15-15:00`. The editor
    refuses a pattern that is not valid.
  - To cut sponsor reads and other SponsorBlock segments, choose **Remove segments** under SponsorBlock. Removing
    chapters or segments changes the file itself.
- **File names** set how downloaded files are named. See [File names](#file-names).
- The export arrow on a profile row saves just that profile. **Export…** above the list saves all profiles.
  Use **Import…** to read either JSON file.

Without a profile, downloads follow **Settings → Quality & formats → Video quality** and the other settings.
**Highest resolution for all downloads**, on the same page, holds for every download, also when its profile or the format
you pick asks for more. It does not limit a profile that uses only its own yt-dlp options, a `-f` in a profile's own
options, or recordings made with Streamlink.
Choose a profile when adding a download, or give a channel or playlist its own with **Download profile…** in its
menu.

### File names

Choose how downloaded files are named in **Settings → Downloads → File names**, in a download profile, or for one
channel or playlist with **Download profile…** → **Its own file names** in its menu.

- **File-name template**: pick a preset (**Title**, **Upload date - Title**, **Channel - Title**, **Playlist index -
  Title**, **Title [ID]** and more) or type a yt-dlp output template, for example `%(upload_date)s - %(title)s.%(ext)s`.
  To build a name of your own, choose a part such as **Duration**, **Resolution** or **Playlist name** and click
  **Add to name**: it goes to the end of the name.
  A sample name shows the result. The template sets the file name only; the folder is always the download folder
  or the channel's or playlist's folder, so `/`, `\` and `..` are refused, as are unknown fields and a template
  without `%(ext)s`.
- Under **Names and folders by file type**, select a type, enter a template and check the preview. Switch types to set more
  names. Clear an entry to restore that type's default. Leave the main template and any custom template ending
  in `.%(ext)s`. A template only changes the name when yt-dlp creates that file.
  - For subtitles, `lesson.%(ext)s` gives `Talk.cc-lesson.ar.srt` for an Arabic SRT next to `Talk.mp4`.
    The language and extension come from the subtitle track. The preview uses English SRT as an example.
  - Thumbnails, descriptions, video metadata and annotations also keep the video name, followed by
    `art-`, `desc-`, `info-` or `notes-` and the name you entered. This keeps the files together in the library.
  - For chapters, use a number such as `%(section_number)03d - %(section_title)s.%(ext)s`.
    Turn on chapter splitting in the profile. Chapters stay in the video's chapters folder.
  - Playlist thumbnails, descriptions and metadata can have independent names. A download of one video from
    a playlist usually creates only video files and their companions.
  - **Use these names as they are** leaves out the video's name in front. The library still moves, renames and deletes
    these files with their video. Use a field such as `%(id)s`: a name without fields is the same file for every video.
  - **Folder for selected file type**: a folder name makes a sub-folder next to the video. A full path puts the files of
    all videos there; they stay there when a video moves.
  - The type **Unfinished downloads** takes only a folder. A finished video moves to its own folder. Livestream
    recordings and youtube-dl do not use it.
- **Only plain letters, digits, - and _**: no spaces, accents or other characters (yt-dlp's `--restrict-filenames`).
- **Names that also work on Windows**: replaces characters Windows can't use, also on Linux and macOS
  (`--windows-filenames`).
- **Maximum file-name length**: cuts long names, keeping the extension (`--trim-filenames`). 0 means no limit.
- **Characters to replace** and **Replace with**: for example replace `#&` with `-` in titles and other fields.
- **Never overwrite files** (Settings → Downloads): a file of the same name is kept and the download skipped.
- **Use the upload date as the file's date** (on by default): off, files keep the time they were downloaded.
- **Shortcut to the video's page** (Settings → Downloads): a `.url`, `.webloc` or `.desktop` file next to each
  download that opens the video's page.
- Which rules apply: a channel's or playlist's own file names first, then its download profile's, then Settings.
  Each level is used whole. When a video is in more than one playlist, the playlist with its own file names wins.
- A playlist index in the name is the video's place in that playlist in the library.
- Files already downloaded keep their names, and the library finds files with any name. To give them the names the
  format gives them now, use **Rename files to the file-name format…** (see [Tools](#tools)).
- A video the site gave no title for is saved under its ID, such as `youtube video #abc.mp4`. When a check finds its real
  title in the list, it renames the entry and, once the check has finished, the video and every file named after it
  (pictures, subtitles, dubbed tracks, info files, descriptions), also in sub-folders. The video stays downloaded.
  - **Queue → Operations** and **Terminal** show each rename, and why a video kept its name: another video already has
    that name, or the file is open in another program.
  - A picture or other file that already has the right name stays as it is, and the one named after the ID keeps its name.

---

## The Library

The Library lists the videos in your library. The left sidebar lists your channels and playlists, with
**Filter libraries…** and **All Videos** at the top. Right-click a channel or playlist there for its actions,
such as **Check for new videos**, **Check and download** (looks for new videos first, then downloads everything not
downloaded yet), **Download pending videos** (only what Jo3ba already knows), **Scan**, **Rename…**, **Repair split downloads…**,
**Rename files to the file-name format…** and **Auto-delete…**.

A channel's page lists the channel's **Playlists** above its videos. Click one to see its videos, and click it again to
go back to the whole channel. Playlists without a channel are in the left sidebar.

### Views

The strip above the list switches views: **All videos**, **Not downloaded**, **New**, **Continue watching**,
**Watch later**, **Bookmarks**, **Favorites**, **Unwatched**, **Recent**, **Unsorted**, **Missing**,
**Livestreams**, **Archived**, **Video clips** and **Temporary**. Each view shows how many videos it has.

- **Unsorted** lists videos that are in no channel, playlist or library folder.
- A downloaded video is **New** until you watch it. **Mark as new** in its menu sets the mark again. **Mark all as not new** clears the mark for the list.
- **Not downloaded** lists videos without a file, including those whose file was deleted with **Delete video file
  only** or by auto-delete.
- **Missing** lists videos whose file is gone from disk or that were removed from the site. **Check missing
  files** checks every downloaded video again. When a video's file is gone but its folder has the same name with
  another extension (it was remuxed, re-encoded or converted after the download), or one file with the video's ID in
  brackets in its name (it was renamed), the library points at that file instead and the video is not missing.
  Unfinished pieces and files another video of the library uses are never taken.
- **Livestreams** lists streams that have not started yet or are live now.
- **Archived** lists the videos you archived with **More → Archive (keep)** in a video's menu. Auto-delete keeps them.
  **Unarchive** takes a video out.
- **Video clips** lists the clips you cut from downloaded videos with **Create clips…** (see
  [Timestamps, clips and slices](#timestamps-clips-and-slices)), like Tartube's Video Clips folder.
- **Temporary** lists the videos in the Temporary folder. See [Temporary folder](#temporary-folder).
- **Recent** lists the videos downloaded, or found by a check, in the last 7 days. **Settings → General → Recent
  view shows the last … days** changes the days; 0 shows only the videos downloaded or found since the latest check or
  download started.

Finished downloads, and videos that a check finds, appear in the Library by themselves, where the sort order puts them. If you have scrolled down, the
rows you are reading stay in place. While a video's menu is open, the list waits until you close it. The Library sorts by
**Upload date** at first, newest first. With **Date downloaded**, videos that are not downloaded come after all others.

Right-click a view for **Mark all videos as**, **Descriptions**, **Export…** and **Details…**. They work on the videos
the view shows now, with the selected channel, the search and the filters.

### Temporary folder

Like Tartube's Temporary Videos folder, the Temporary folder holds videos you only want for now. It is a folder
named `Temporary Videos` inside the download folder.

- To put a video in it, tick **Temporary download** in Add Download, or use **Move to Temporary folder** in a
  video's menu (or **More marks** for the selected videos). Moving takes the video's file and its thumbnail,
  subtitles and `.info.json` into the folder. A video that isn't downloaded is only marked.
- For a video in the library that isn't downloaded, choose **Download temporarily** in its menu. When the folder is
  emptied, the file goes and the video is listed as not downloaded again.
- **Keep (take out of Temporary)** keeps a video: it stops being temporary and its files move back to the download
  folder.
- When Jo3ba closes, the Temporary folder is emptied: its videos leave the library and their files in the folder
  are deleted for good (not to the Recycle Bin or Trash). Files outside the folder are never touched. A temporary
  video whose file is somewhere else stays in the library and stops being temporary.
- To keep the folder's contents when Jo3ba closes, turn off **Settings → Library & storage → Empty the Temporary
  folder when Jo3ba closes**. **Open the Temporary folder when Jo3ba closes** can then show it at exit, when it has
  files.

### Search and filters

Type in the search box. The search understands:

- `word`, which is also found inside longer words: `tube` finds YouTube
- `"exact phrase"`, or a word in quotes, to find whole words only
- `-word` or `NOT word` to leave out a word, `a OR b` for either word. `-cat` also leaves out "education"; `-"cat"` leaves
  out only the whole word
- `title:word`, `uploader:word`, `description:word`, `comments:word`, `tag:name`
- `re:/pattern/` for a regular expression. It ignores case and looks in the title, uploader and description. For
  example, `re:/episode \d+/` finds "Episode 12". Spaces are allowed between the slashes.
- `title:re:/pattern/` to look in one field, and `-re:/pattern/` to leave out videos that match
- a link or a YouTube video ID on its own, to find that video

YouTube can list a video with an English title while its own title is in another language. A check of its channel or
playlist keeps the listed title as well: the search finds both, and the video's details and tooltip show the other one.

Jo3ba knows everything about a video only after it downloaded it. For a video that a check only listed, or whose file
was found on disk, **Details** fills in what is missing when you open it: from the video's files, or else from the
site. If the site does not answer, the window says why. A date with **≈** is estimated from the channel's list.

**Search in**, in the search help (**?**), chooses where words without a field name are looked for: titles,
descriptions, uploaders and the saved comments. Comments are off at first. The first time you turn them on, Jo3ba
reads the comments saved in every video's `.info.json` in the background; after that, new downloads and **Get
comments** keep them up to date. `comments:word` always looks in the comments.

A pattern that is not valid shows a message under the search box. The rest of the search still runs. Regex search
checks each video, so it is slower than word search on a large library. It stops after 10 seconds and says so. Add a
word or a filter to make it faster.

**Filters** narrows by status (downloaded or not downloaded, in any view), uploader, length, file size, upload or download dates, quality, format and tag. **Find
videos near date** finds videos within a number of days of a date. **Save search…** keeps the search and filters
under a name. The sort list sorts by relevance, title, uploader, duration, file size, date downloaded, date
created, upload date or database order (the order in which videos were added). The arrow next to it turns the order around: for upload date, newest or oldest first.
Jo3ba remembers both for the next start. A playlist opens in its own order, **Playlist order**. A sort you choose while a
playlist is shown applies to all playlists and is remembered apart from the one for the rest of the Library. Videos that are not downloaded are placed by the approximate date a check
found, and equal ones follow the site's order. Videos without any date, such as YouTube Shorts that are not
downloaded, come last either way. Jo3ba fills in missing upload dates from
the videos' `.info.json` files shortly after start, and from the next check of their channel or playlist.

**Settings → General → Continuous virtualized scroll** loads videos as you scroll instead of using pages.
**Video hover preview** shows preview frames when you point at a downloaded video's thumbnail. **Card size** makes
the gallery's cards and thumbnails tiny, small, medium, large or enormous.

Drag videos from the list or the gallery out of Jo3ba into another app, such as a file manager, a player or a chat:
**Settings → General → Dragging videos into other apps** chooses what they get: the video file (on at first), its
web address, its name, its thumbnail's path and the errors of its last download, with a line before each video.

### Organize

**Organize** opens a drawer with **Library folders**, **Saved searches**, **Tags** and **Collections**. Library
folders and collections group videos inside the app. Files on disk are not moved, unless you turn on **Settings →
Library & storage → Move files with their library folder**: a video put in the library folder "Music › Live" then moves,
with its thumbnail, subtitles and other files, to `Music/Live` in the download folder. A file is never overwritten; when
the name is taken there, the video's files stay and Jo3ba says so. Moving a whole library folder into another, or
renaming one, moves no files.

Dragging videos onto a library folder asks first. To skip the question, turn off **Settings → General → Confirm before
moving dragged videos**.

To put videos into another channel or playlist, choose **Move to channel or playlist…** in a video's menu or for the
selected videos, or drag them onto a channel or playlist in the sidebar. Jo3ba asks before it moves anything:

- **To a channel**: the videos leave the channel they are in, and their files move to the new channel's folder. They
  stay in their playlists.
- **To a playlist**: the videos are added to it and stay in their channel. Only files of videos that are in no channel
  move, to the playlist's folder.

A video stays as it is when its file cannot be found, when it is being downloaded, or when a file with its name is there
already. Checks leave the moved videos where you put them.

Right-click a library folder and choose **Export folder…** to save it on its own: its subfolders, the channels and
playlists in it and the videos it shows, with their tags and collections. The channels of those videos come too.
Save it as JSON to bring it into another library with **Settings → Import Data…**, or as a CSV spreadsheet or a list
of URLs. Rules, schedules, settings and site logins are not part of it.

A single channel or playlist can be exported the same way: choose **Export…** in its menu in **Subscriptions**
(right-click the row, or its **⋯** button), in the Library's sidebar, or on its line in the library folder tree. A
channel brings its videos and its playlists; a playlist brings its videos. The channels of those videos, and the tags,
collections and download profiles they use, come too. Library folders, rules, schedules, settings and site logins
do not. Importing the file twice adds nothing twice.

**Settings → Import Data…** shows the library folders, channels and playlists of the file. Tick what you want, with or
without the videos. It reads Jo3ba's JSON, CSV and address lists, and the exports Tartube makes (JSON, CSV and text). A
list that holds only names and addresses adds to your library and replaces nothing. Importing a part adds to your
schedules and takes nothing out of them.

A library folder's menu also has **Details…** (its counts, size and length, newest videos, download history and the
errors and warnings of the last checks of its channels and playlists, its subfolders included), **Schedule checks…**
(a new schedule for the channels and playlists in it, or one you already have) and **Hide folder**. A hidden folder and its subfolders leave
the tree; their videos stay in the library. **Show hidden folders** under the tree shows them all again.

**Mark the folder's own videos as** and **Remove the folder's own videos…** work on the videos put in the folder itself,
not on those of its channels, playlists and subfolders. **Empty folder…** takes everything in it out of the library, and
asks whether to keep or delete the files. The folder itself stays.

**Descriptions → Update from saved files**, in the menu of a video, channel, playlist, folder or view, reads the
description again from the `.description` or `.info.json` file saved with the video. **Clear descriptions** asks first; it
also clears descriptions you typed. The saved files are not changed.

**Select** lets you tick several videos and then tag them, add them to a folder or collection, mark them, refresh
their metadata, mark them downloaded or not downloaded, **Remove…** them, or **Export…** their details to JSON.
**Watch…** plays them, downloads and plays them, opens them in the browser or on a mirror (up to 20 at once), or opens
their folders. **Convert format…** converts them one after the other. **Download outside the library…** saves copies to
a folder you choose.

### A video's menu

Right-click a video for **Play** or **Play online**, **Open in built-in player**, **Open with default app**, **Download and watch**,
**Open in browser**, **Open on** (one of your mirrors),
**Details…**, **Open folder**, marks (watched, watch later, bookmark, **Archive (keep)**), **Tag with**, **Tags…**,
**Convert format…** (needs FFmpeg; choose a preset, an encoder speed and a file-name ending such as `_small`, and
**Save options** to keep them under a name), **Refresh metadata**, **Comments…**, **Get comments**, **Timestamps…**,
**Create clips…** and **Remove slices…** (both need FFmpeg), **Mark as downloaded**
or **Mark as not downloaded**, **Mark as missing**, **Record livestream**, **Download again** and
**Remove from library…**. Opening a video in the browser or on a mirror clears its New and Watch later marks.

**Download again** replaces the file you have. While it waits in the queue you can still play the video. When it starts,
the old file is renamed to `.old`; it is deleted once the new file is saved, or put back otherwise. Subtitles and other
files the site does not give again are kept.

Under **More**, **Show yt-dlp command…** shows the command that downloads the video, to copy it or to **Test** it
without downloading anything. Passwords are hidden. A video that uses a VPN route or a proxy list can't be tested,
because the test would not go through it.

In **Download options…**, **Edit profile…** changes the chosen download profile without going to Settings. A built-in
profile opens as a copy.

**More options** in **Convert format…** can convert the thumbnail, make a GIF or a picture, merge a video with the
audio file of the same name, choose the encoder and quality, optimize for a purpose, limit the bitrate and change the
new file's name. **FFmpeg command** shows what will run.

**Delete the original file afterwards** moves the original to the Recycle Bin and points your library to the new file.
Subtitles, the info file and the thumbnail named after the video get the new name. A file that another library video
uses, or whose new name is taken, stays as it is.

To share one saved FFmpeg preset, open **Convert format…**, choose the saved preset, and click **Export…**
beside **Output preset**. Save any changes before exporting. Use **Import…** there to load a Jo3ba preset.
It is selected for review. Conversion starts only when you request it. Name conflicts produce numbered
copies. The file has all options of the preset. Extra FFmpeg arguments can be in it when they only say how to encode;
others, such as those that name a file or an address, are refused and named.

Jo3ba accepts its own custom download and FFmpeg JSON files up to 64 KiB. Tartube JSON files use a
different format.

**Tag with** works like marks of your own (Tartube's Mark video menu, with your own marks): it lists your tags, the
video's own ticked, and a click ticks or unticks one. It lists the video's tags and your most used ones, up to 15; use
**Tags…** for the rest or to make a new tag. Click a tag in **Organize → Tags**, or a tag on a row, to see only the
videos with that tag.

**Details…** shows everything about the video and lets you change it: edit its description and marks (favourite, new,
watch later, bookmarked, watched) and press **Save properties**, or use **Change file…** to pick the file on disk that
is this video (nothing is moved; the video becomes downloaded with that file). **Errors and warnings** shows what went
wrong in its last download, also marked ⚠ on its row; a successful download or **Clear errors and warnings** clears it.
**Audio tracks and subtitles** lists the dubbed audio tracks and subtitles saved as files with the video, in every
language, with each file's name.

Dubbed audio tracks (`Talk.es.m4a`) and subtitles (`Talk.ar.vtt`, also in the `.subs` sub-folder) are part of their
video in every language: renaming the video's file renames them, moving its videos into a channel's folder moves them,
and removing the video with its files, or auto-delete, deletes them. **Scan** never takes a dubbed track for the
video itself.

**Play online** opens an undownloaded video in Jo3ba without saving it or adding it to Downloads. Click
the triangle in the list row or on the thumbnail, or right-click the video in the list or gallery. Playback uses your regular
internet connection, independently of download VPN routes and profiles. Jo3ba uses the JavaScript runtime from
**Settings → Tools & updates** and asks yt-dlp to check for a working stream with both picture and sound.
If the stream fails before playback advances, Jo3ba requests a fresh address once. Switching videos
cancels the retry. If playback fails, **Copy details** copies the video ID when known and the player’s
error with the stream host, or the yt-dlp error with its exit code and recent warnings. The full app log
keeps the same details. You can also
choose **Open in browser**. Upcoming streams must start first.
**Play All** and **Shuffle** still use local files.

**Download and watch** queues the video to download first, then plays it in the built-in player while it
downloads, from the address yt-dlp gives for a single file with picture and sound. When there is no such address, the
video plays once its download ends. A video already downloaded just plays.

For several videos, select them and choose **Watch… → Download and watch**. Those with a file play at once, and each of
the others joins the player's list when its download ends. **Download temporarily and watch** does the same with the
files in the Temporary folder. A player program chosen in Settings starts when all downloads have ended.

**Download with name…** (**Download again with name…** for a downloaded video) asks for the name its file gets. If
another file has that name, a number is added.

**Refresh metadata** fetches the title, description, counts and thumbnail again without downloading the video. For
a downloaded video, the info file and thumbnail are written again next to the video. The video file is never
renamed or moved.

**Reload metadata from file** reads the title, description, date and counts from the `.info.json` file saved with the
video, and the size and length from the video itself. It works offline and for videos that are gone from the site. An
info file of another video is refused. For several videos, select them and use the same buttons in the toolbar;
**Cancel** stops after the current video.

### Comments

**Comments…** in a video's menu shows the comments saved with it: author, date, likes and text, with replies
indented under the comment they answer. Marks show the creator's own comments, a pinned comment and comments the
creator hearted. Sort by **Top comments** (pinned first, then the most liked) or **Newest first**, and type in
**Search comments** to find text or an author; a matching reply is shown with the comment it answers. **Search in**
chooses authors, comments or the creator, and **Regular expression** reads the search as a pattern. **Clear comments**
removes them from the database; if the `.info.json` file holds comments, they show again next time.

Comments are saved in the video's `.info.json` file, next to the video, as Tartube and yt-dlp do. These are
the ways to get them:

- **Settings → Downloads → Video comments** saves them with every download. It is off by default, because it makes
  downloads of popular videos slower.
- **Get comments**, in a video's menu or in the comments window, fetches them for one downloaded video without
  downloading it again. Fetching again replaces the saved comments with the current ones.

**Settings → Downloads → Get comments with checks** also gets the comments of the videos in checked channels and
playlists, with one request for each video. It shows while **Keep comments in the database too** is on. The comments are
read after the check. A video without comments is asked only once. Reading stops after 10 failures in a row, or when the
site asks to confirm that you are not a bot; the next check goes on. Checks of single videos and **Refresh metadata**
also get comments when **Video comments** and **Keep comments in the database too** are on.

**Settings → Downloads → Most comments per video** limits how many are fetched (500 by default; 0 fetches all).

**Settings → Downloads → Keep comments in the database too** also stores the comments Jo3ba gets in its database, so
they can be read and searched when the `.info.json` file is gone. It is off by default: the database can grow a lot. For
videos you already have, use **Settings → Library & storage → Read comments again**.

### Timestamps, clips and slices

**Timestamps…** in a video's menu shows its timestamps (chapters), one a line: a time and a title, such as
`1:30 Intro`, or with an end, `1:30-2:45 Intro`. Times can be `90`, `1:30` or `1:02:03`. The first time, they come
from the chapters in the video's `.info.json` file, or else from a list of times in its description. **Read
chapters** and **Read description** read them again, and **Save** keeps your list with the video. A list saved empty
stays empty.

**Create clips…** cuts parts of a downloaded video into new files. It starts with one clip for each timestamp; edit
the lines, one clip a line. A clip without an end runs to the next clip, or to the end of the video. The clips are
saved in a `<video file name> - clips` folder next to the video, named with their number and title, and added to
the library: they are in the **Video clips** view, and in the video's channel and library folder. The video itself
is not changed. If you stop halfway, the clips that are done stay.

**Settings → Library & storage → Clips** changes the names (for example `My video 01 Intro`), the folder (beside the
video, the video's own folder, or a **Video clips** folder in the download folder), the title of clips without one,
whether cuts are exact, and whether the folder opens when the clips are done. To cut every video as it downloads, use a
[custom download](#custom-downloads) with **Cut each video into clips at its timestamps**.

**Remove slices…** cuts parts out of a downloaded video, such as an advert or an intro: write one slice a line,
with a start and an end, such as `0:00-0:15 Intro`. **Insert timestamps** fills in the video's timestamps to pick
from, and **Insert SponsorBlock parts** adds the parts SponsorBlock marked, if the video was downloaded with
SponsorBlock set to mark segments and its details saved. **Save list** keeps the slices with the video without cutting
it; they are there the next time you open the window, until they are cut out. Jo3ba writes a new file next to the video first, and only then puts it in the video's place. If anything
fails, or you close the window while it works, the video stays as it was. The video's length and timestamps are
updated afterwards.

Both copy the video and audio as they are by default: quick and without loss, but each part starts at the key
frame just before its time, which can be a few seconds early. Tick **Exact cuts (re-encode, slower)** to cut at the
exact time; the parts are then encoded again. Both need FFmpeg (Settings → Tools & updates). To cut only part of a
video while downloading it, use **Clip / Time Range** in Add Download instead.

### Removing videos

To see what the site offers for a video in the library, right-click it in the list or gallery and choose
**Formats and subtitles…**. Jo3ba opens **Add Download** with the video’s address and fetches the choices.
Pick a format, tick any subtitle languages you want and click **Download**. If Jo3ba shows a duplicate
warning, **Download anyway** keeps those choices for this download. **Cancel** leaves the queue unchanged.

Right-click a video or library folder and choose **Download options…** to set a download profile and VPN route.
Choose **Inherit** for either setting to clear that choice. A choice supplied when queueing takes priority.
Otherwise Jo3ba uses the video’s choice, then its channel, then its playlists in name order. Folder defaults
come next, starting with the video’s own folder and its parents, then the channel’s and playlists’ folders.
If none apply, Jo3ba follows Settings. These choices leave the location of files unchanged.

The same dialog has two independent switches. **Don't check** skips a folder’s channels and playlists in
group and scheduled checks. You can still check a channel or playlist directly. For a video, the switch
leaves its details alone when the video appears in a listing and stops livestream polling.
**Don't download** keeps new videos in the library and leaves them out of automatic downloads, recordings
and pending batches. You can still download them manually. Both switches apply to subfolders. Clearing
a parent’s switch preserves the choices you made on individual items.

Remove a video with its row's bin button, **Remove from library…** in its menu, or the `Delete` key in the video
list. In **Select** mode, **Remove…** and the `Delete` key remove all ticked videos.

Jo3ba asks first. The question names the videos, and how many of their files are on disk and their size. Choose:

- **Remove from library**: the videos leave the library. Their files stay on disk.
- **Remove and delete files**: the videos leave the library and their files are deleted. This is the video file
  and the side files Jo3ba wrote for it: the thumbnail, the `.info.json` file, subtitles, the description and an
  unfinished download. Other files in the folder are not touched. The button is off when no file is on disk. Checks of
  its channel or playlist don't add or download it again. To get it back, add its address, or use **Settings → Library &
  storage → Deleted videos → Let checks find them again**, which is for all of them.
- **Delete video file only**: only the video file (and an unfinished download) is deleted, to free space. The video
  stays in the library with its details, description, thumbnail, info file and subtitles, and is marked **File
  deleted**. It is then in the **Not downloaded** view, checks of its channel don't queue it again, and **Download
  again** in its menu gets it back.

Deleted files go to the Recycle Bin on Windows and to the Trash on macOS and Linux. A file on another drive than
your home folder on macOS or Linux is deleted for good, and so is a file on a network drive on Windows. A file that another video in the library also uses is
kept. If a video's file can't be deleted (it is open, or its drive is not connected), that video stays in the
library and Jo3ba says why. Every deleted file is written to the log.

To skip the question, turn off **Settings → General → Confirm before removing a video**. Videos are then removed
from the library and their files are kept, unless you turn on **Delete its files too**. Removing channels and playlists
has the same two settings.

### Rename a video

Right-click a video and choose **Rename…**, or select it and press `F2`. Type the new title and choose **Rename**.

- The new title shows in the library and search finds it. **Refresh metadata** keeps it.
- The title on the site stays in the video's details and in the tooltip of its title.
- Leave the box empty to go back to the title on the site.
- Tick **Also rename the file on disk** to give the video's file the new title as its name. Its thumbnail, info file
  and subtitles are renamed with it, so `Talk.en.vtt` becomes `New title.en.vtt`. The folder stays the same.
- A file name can't have `\ / : * ? " < > |`, can't end with a dot or a space, and can't be a name Windows keeps for
  itself, such as `CON`. These rules apply on every system, so a library can move between them.
- If a file with the new name is already there, nothing is renamed and the dialog says so. A file is never
  replaced. If one file can't be renamed, the files already renamed are put back.

### Tools

The **Tools** menu in the Library header has:

- **Open Folder**: the library folder.
- **Scan Files**: finds videos of your library that are already on disk and marks them downloaded. It matches by
  video ID first (from the `.info.json` file or `[ID]` in the file name), then by title, and skips unfinished
  downloads. **Settings → Library & storage → Scan Files** chooses how names and titles are compared: automatic, the
  whole name, only the first characters, or all but the last ones. A part that fits several files or videos matches
  none of them.
  - Media files that no video of the library has, audio files too, are added as new videos, with the details of their
    `.info.json` file if there is one. Auto-delete counts their days from the scan, not from the file's date.
  - A file that may belong to a video still waiting for its download is named in the result and not added.
  - If a file was added without a web address and a check lists its video later, the next scan joins the two and keeps
    the marks, tags and watch history.
  - A video whose file you deleted outside Jo3ba shows as **File deleted**. Checks and **Download all** do not download
    it again; **Download again** in its menu does. If the file comes back, the next scan links it again. A clip cannot
    be downloaded again, so it is marked as missing until its file is back.
  - If a drive is unplugged, a folder cannot be read or the library folder is empty, its videos stay as they are, and
    the result names the folder.
  - Missing lengths are read from the files, which needs FFmpeg. A missing upload date is taken from the file until the
    real one is known. That date is only for showing, sorting and searching: rules, auto-delete and file names ignore it.
  - **Remove from library only** keeps the file, so the next scan adds the video again. To keep it out, delete the
    file or move it out of the scanned folders.
- **Find Duplicates**: lists videos that are in the library more than once, by video ID and optionally by file
  contents. **Check if files exist on disk** shows which copies are on disk. Removing a duplicate keeps its file
  unless you tick **Also delete files**, which asks first. **Remove copies that are not downloaded** clears every copy
  without a file at once when another copy is on the disk. Copies you marked as favorite, bookmarked or to watch later stay.
- **Tidy files…**: checks the downloaded videos and tidies the files saved with them, like Tartube's Tidy up files.
  It looks for files that cannot be played (with ffprobe, slower), videos whose file is gone, and missing thumbnails
  and `.info.json` files, and it can delete thumbnails, descriptions and info files, or move them into or out of the
  `.thumbs` and `.data` sub-folders, and delete `.annotations.xml` files. It can also convert WebP thumbnails to JPEG,
  and delete the download archive (the list yt-dlp uses to skip videos it already has; without it they can be
  downloaded again). **Scan** lists what it found and what it
  would change; nothing changes until you choose **Apply the chosen changes** and answer the question. Untick a
  change to leave it out. Only files inside the library's folders (the download folder and the folders of your
  channels and playlists) are touched, and deleted files go to the Recycle Bin or Trash.
  The check for files that cannot be played needs FFmpeg's ffprobe. When it is not found, the option is turned off
  and the window says so, with **Open FFmpeg settings**, which opens Settings → Tools & updates to install FFmpeg or
  choose where it is. Back in Tidy files, the option turns on by itself. If ffprobe goes missing before a scan, the
  result says the check was skipped.
  To tidy one source, right-click a channel, playlist or library folder and choose **Tidy files…**. Only that source's
  own videos and files are changed. It can also remove videos without a web address.
  With **Files that cannot be played** ticked, **Delete files that cannot be played** deletes the ones it finds. Each file
  is checked once more first, and the videos stay in the library as not downloaded, so you can download them again.
- **Rename files to the file-name format…**: files downloaded before you changed the file-name format keep their old
  names; this gives them the names the format gives them now. It is also in a channel's or playlist's menu in the
  Library's sidebar, for only its videos. Each new name comes from the video's saved details (its `.info.json`, or
  else what the library knows: title, ID, uploader, channel, upload date, length) and the file-name rules its download
  would use now (the channel's or playlist's own, else its download profile's, else Settings). The extension and the
  folder stay, and the thumbnail, info file, description and subtitles named after the video are renamed with it.
  The window lists every file whose name would change; a file whose new name is taken (by a file on disk or another
  video in the list) or cannot be a file name is shown with the reason and left alone. Untick any you want to keep and
  choose **Rename**. If one file of a video can't be renamed, that video's files are put back. **Undo** gives the
  files their old names back while the window is open.
- **Repair Split**: finds downloads left as separate video and audio files (such as `.f137.mp4` and `.f140.m4a`)
  and merges them with FFmpeg without re-encoding. Choose a folder and options, then **Scan Folders**. Per row:
  **Merge**, **Check & Delete Splits** (deletes the pieces only after the merged file is checked with ffprobe),
  **Delete Splits** and **Remove** (takes the row off the list; files are not touched). It also lists a single piece
  left beside a finished video, such as `.f251.mp4` next to the `.mp4`.
  After a check of a channel or playlist, Jo3ba deletes such leftover pieces of its downloaded videos by itself. It does
  so only for sound pieces, and only when the finished video has picture and sound, is as long as the piece, and the
  same sound is heard in it from the start to the end. A piece without sound stays; you can delete it in
  Repair Split. A piece the library or a conversion uses, one of a video in the queue and one less than an hour old stay too, and
  nothing is deleted while any download profile keeps the downloaded files (`--keep-video`). The Queue shows what was
  deleted and why a piece was kept. The deleted pieces do not go to the Recycle Bin.

---

## Play videos

In list view, click the triangle beside the other actions on a video row. It plays the local file when
available or starts **Play online**. You can also click the play button on the thumbnail.

The built-in player opens in its own window. Choose another video in the library to save your position
and switch to the new video in the same window. If a stream is still loading, the new selection cancels
that lookup. **Play All** and **Shuffle** in the Library header play the videos of the current view
one after another.

- When a video ends, the player stops there. Tick **Auto-play next** in the player to go on to the next video of the
  view; Jo3ba remembers the choice. **Play All**, **Shuffle** and repeating all videos always go on.
- **Speed**, **Audio** and **CC** menus choose the speed, the audio track (including dubbed tracks) and subtitles.
  Subtitles start off. Click **CC** or press `C` to turn them on.
- Playback progress is saved. At 90% the video is marked watched and taken off Watch later. When the player
  closes, the Library keeps its place: a video that no longer belongs to the open view stays until you change the view
  or refresh.

See [Keyboard shortcuts](#keyboard-shortcuts) for the player keys.

### Use another player

**Settings → General → Playback → Play videos with** chooses what plays videos:

- **Built-in player**, the default. It saves where you stopped and marks videos watched.
- **System default app**: the app your system opens video files with. It gets one video at a time.
- **Another program**: a player such as mpv, VLC, MPC-HC or IINA. Pick one from **Players found on this computer**,
  or type its path or use **Browse…**. **Player arguments** are passed to it. `{file}` stands for the video; on
  its own it stands for every video of **Play All** or **Shuffle**. Without `{file}` the videos come last. For
  example, `--fs {file}` starts mpv in fullscreen.

The play buttons, **Play** in a video's menu, **Play All**, **Shuffle**, and **Play** in the Queue and Find
Duplicates all use this choice. A video's menu still has **Open in built-in player** and **Open with default app**.

When Jo3ba successfully opens a video in another player, it marks the video **Watched** and clears **New**
and **Watch later**. A missing file or a failed launch leaves those marks unchanged. For **Play All** or
**Shuffle**, Jo3ba marks only the first playable video it hands to the other player. It cannot tell how far
you watched or which later videos played. Your saved position in the built-in player stays unchanged.
If you use **Auto-delete only watched**, these videos count as watched for that rule.

Jo3ba starts the player directly, never through a command shell, so file names can't run commands. If the player
can't start, a notice says why. The log notes which player started and how many files it got.

---

## Subscriptions

Subscriptions lists your channels and playlists on the **Channels** and **Playlists** tabs, with **Schedules** and
**Rules** tabs next to them.

### Add channels and playlists

Click **+ Add**, paste one or more channel or playlist URLs (one per line), optionally choose **Auto-download new
videos**, a **VPN route** and a **Download profile**, and click **Add Subscription**. The dialog then shows what
happened to each URL. A URL of a channel you already have is added to that channel instead of making a second one.

With several URLs, each gets a line where you can choose its type, name and library folder, or leave it out.
**Library folder for all** puts them all in one folder.

You can subscribe to a channel or playlist on any site yt-dlp can list. If a page gives its videos no address of their
own, the check skips them and says so in its output. If a page lists albums or collections, a check opens each one and
adds its videos. Lists inside those are skipped.

### A channel's tabs and playlists

A YouTube channel has tabs: **Videos**, **Shorts** and **Live**, and often playlists too. When you paste one YouTube
channel into **+ Add**, **Also add from this channel** offers **Videos tab**, **Shorts tab**, **Live tab** and **Its
playlists**. For a channel you already have, choose **More → Add its playlists, Shorts and Streams…** in its **⋯** menu or
right-click menu. Jo3ba lists what the channel has, ticks nothing, and greys out the ones you already subscribe to.
Tick what you want (**Select All** and **Select None** help) and click **Add chosen**.

- Each tab or playlist becomes its own subscription on the **Playlists** tab. It belongs to the channel and starts
  with the channel's settings: auto-download, download folder, download profile, VPN route, library folder, and
  **Don't check** and **Don't download**. Change them on its row afterwards.
- A video in several of them, or in the channel too, is one item in the library. Checks find videos by their ID,
  and a video found in a tab belongs to the channel.
- What the channel doesn't have, such as no Shorts tab or no public playlists, is listed as **Not available**. The
  rest is still added, and so is the channel itself.
- Jo3ba lists tabs and playlists of YouTube channels only. For another site, add a tab or playlist by its URL with
  **+ Add**, or add it to the channel with **Edit URLs…**.

### Import from YouTube or another app

**Import…** reads Google Takeout's `subscriptions.csv`, OPML files from feed readers, and text files with one URL
per line.

To get the Takeout file: on [Google Takeout](https://takeout.google.com/), click **Deselect all**, tick **YouTube
and YouTube Music**, keep only **subscriptions** under **All YouTube data included**, then export and unzip.

The preview marks each channel **New**, **Will merge into ‹name›**, **Already subscribed** or **Not readable**.
Untick what you don't want and click **Import**. **Check imported channels now** checks each new channel right
away; for many channels this takes a long time, so it is off by default.

### Export your subscriptions

**Export…**, next to **Import…**, saves every channel and playlist you subscribe to:

- **Export as OPML…** writes an OPML file with each channel's YouTube feed, as YouTube itself used to. Feed readers
  and other apps read it. A channel from another site, or one known only by its @handle, is written by its address.
- **Export as a URL list…** writes a text file with one address per line.

**Import…** reads both files back, here or on another computer.

To export several channels and playlists with their videos, tick them and press **Export Selected**. The file is in
the usual export format, so **Import Data…** reads it, or choose CSV or a URL list.

### Check for new videos

- **Check** on a row checks that channel or playlist. **Check All** checks all of them. **Cancel** stops.
- Tick rows, then **Check Selected (N)**, or **Download Selected (N)** to check them and queue the new videos at once
  (rows set to **Don't download** are checked but nothing is queued). To reuse a selection, type a name and click **Save Check Profile**. Later,
  pick it from **Check profiles** and click **Check Profile**. Jo3ba chooses your last one again when it starts.
- The **Folders** tab lists the library folders. A ticked folder stands for the channels and playlists in it and its
  subfolders, for the same buttons and in a saved check profile.
- While the app runs, all subscriptions are checked every **Settings → Subscriptions → Check for new videos
  every** minutes (30 by default). The first check runs when the app starts. A new interval applies at once: the
  next check is counted from the moment you change it. The time of the next check shows under the setting, for
  example "Next check at 14:05".
- To stop these checks, turn off **Settings → Subscriptions → Check in the background**. The setting then shows
  "Background checks are off". **Check**, **Check All** and schedules still work. Turning it on again plans the next
  check one interval from then.
- New videos found by a check stay listed as pending until downloaded. **Download Pending (N)** downloads all of
  them. A channel with **Auto-download** on downloads new videos by itself.
- **Settings → Subscriptions → Mark videos removed from a channel or playlist** marks downloaded videos that a channel or playlist no longer
  lists, for example because the uploader deleted them. They show in the Library's **Missing** view; their files are
  kept. Only videos uploaded within the chosen number of days are looked at (0: any age). It is off at first, because
  every check then reads the whole list, which takes longer. The mark goes away when the video is listed again.
- **Scan** on a row, or **Scan All**, finds videos that are already on disk in the channel's folders and marks them
  downloaded. Files no video has are added, and videos whose file is gone are marked, as in [**Scan Files**](#tools).

### A channel's menu

The **⋯** menu of a row has, among others: **Details…**, **Download folder…** (folders can be shared by several
channels), **Edit URLs…** (extra addresses the channel's own checks read too), **Download profile…**, **VPN route…**,
**Library folder…**, **Auto-delete…**, **Schedule checks…**, **Mark all videos as**, **Unsubscribe**,
**Remove from library…** and **Remove and delete files…**. Under **More** are **Add its playlists, Shorts and Streams…** (see
[A channel's tabs and playlists](#a-channels-tabs-and-playlists)), **Playlist range…**, **Refresh metadata of all
videos…**, **Convert to playlist** or **Convert to channel**, **Download history…**, **Repair split downloads…** and
**Rename files to the file-name format…**. The right-click menu has the same entries, and also **Open in browser** and
**Open via mirror**; so does the right-click menu of a channel or playlist in the Library sidebar.

To change a playlist’s address, choose **Edit URL…** from the playlist’s **⋯** menu or right-click it in
**Subscriptions** or the **Library** sidebar. Enter one web address and choose **Save**. Future checks use
the new address. Existing videos, the download folder and your playlist settings stay in place. If you want
a separate playlist with its own history, use **+ Add**.

**Convert to playlist** and **Convert to channel** keep the videos, all settings, schedules, rules, saved searches and
check sets. A playlist has only one address, so a channel's extra addresses are no longer checked; the message lists
them. If the other list already has this address, the two are merged: it keeps its own settings and takes over those it
did not have. Pause the downloads and wait for checks to finish first.

A library folder's menu has **Check for new videos**, **Check and download** and **Download pending videos**, for every
channel and playlist in it and its subfolders. The two downloads include videos you moved into the folder by themselves.

**Remove from library…** keeps downloaded files on disk. To delete files too, right-click a channel or playlist
in **Subscriptions** or the **Library** sidebar and choose **Remove and delete files…**. Check the video count,
file count and total size before confirming. This choice always asks, even if you turned off ordinary removal prompts.

With either choice, videos that still belong to another channel or playlist stay in the library. Jo3ba keeps shared downloads and
unrelated files. It removes the source's own folder only if empty. Files go to the Recycle Bin or Trash where
possible. Other files are permanently deleted. If a file is in use, close it and repeat the action. The source
and affected entries stay available for another attempt.

**Rename…** gives a channel or playlist a name of its own in Jo3ba. It is in the **⋯** menu and the right-click
menu here, and in the right-click menu of the Library sidebar, where `F2` renames the selected one. The new name
shows everywhere in the app. Checks keep the name on the site, which shows in the tooltip of the name and in
**Details…**. Leave the name empty to go back to the name on the site.

Its folder on disk keeps its name unless you tick **Also rename its folder on disk** (for a playlist, only when it has
a download folder of its own). Then the folder is renamed to the new name, everything in it moves with it, and the
library follows: the videos' files, thumbnails, info files and subtitles, and the channel's download folder, so new
downloads go to the renamed folder. Nothing is renamed, and the dialog says why, if a folder of the new name is
already there, while a check runs, or while a download of the channel or playlist (or into its folder) runs, waits
or is paused. If a file in the folder is open in another program, the folder can't be renamed and nothing changes.

Mark a channel or playlist **★ Favourite**, or a library folder with **Mark as favourite** in its menu, to mark its new
videos as favourites (a folder's subfolders count too). **Mark all videos as** in
the menu of a channel, playlist or library folder gives every video in it the same mark (downloaded, watched, new,
favourite, watch later, bookmarked, archived, missing) or clears it; files are not touched. Only downloaded videos become
new or archived this way.

A playlist's menus have **Details…** and **Schedule checks…** too. **More** (the **⋯** button next to **Import**) has
**Reset names from metadata…**, which lists the channels and playlists whose downloaded videos' info files (or, for a
channel, the uploader of most of its videos) give another name; ticked ones get that name, or the one you type over
it, and nothing on disk is renamed. **Search and replace in URLs…** changes the addresses of many channels and
playlists at once: type what to find and what to put instead (plain text or a regular expression), press
**Preview**, untick what should stay, then **Save ticked**. **Undo** puts the addresses back.

**Details…** has a **Download history** tab: a bar chart of the channel's videos downloaded, or their size, per day,
week or month. Point at a bar to see its date and numbers. **Settings → Library & storage → Download history** shows
the same for the whole library. **Download history…** in the right-click menu of a channel or playlist in the
Library's sidebar, or of a library folder, opens the same graphs for it. **Graph of** switches between downloads,
upload dates, file sizes and lengths (sizes and lengths in Tartube's ranges), and **Draw as** between bars and a
line. Days start at midnight in your time zone. Its **Errors and warnings** tab shows
what happened during the last check. In the Library sidebar, ⚠ means **Source not found at this address**.
A missing channel tab can produce this message even if the rest of the channel still exists.
Temporary connection failures and retry warnings stay in the check details. If a Proton server fails,
Jo3ba tries other available connections and can retry a rotated Proton connection on a new server.
A check pinned to one Proton connection stays on that connection. It never switches to Direct.

### Don't check, don't download

A channel or playlist can stay subscribed while you pause it. Its **⋯** menu and right-click menu have four switches,
and a channel's **Details** has them as check boxes. A row with a switch on shows a **Don't check** or **Don't
download** label.

- **Don't check**: **Check All**, **Check Selected**, background checks and schedules skip it. Its own **Check**
  still works.
- **Don't download**: checks still add its new videos to the library, but nothing downloads them by itself.
  Auto-download, rules, schedules, livestream recording and **Download Pending** leave it out. Its own
  **Download (N)** button asks you to turn the switch off first.

- **Always simulate**: every download of its videos only fetches the details, also one you start yourself. No file is
  saved, and the queue shows **Checked only** with the reason. Library folders and single videos have it too, under
  **Download options…** in their menu. Clips and livestream recordings still download. Auto-download and schedules fetch
  the details of each video once.
- **Don't add videos to the library**: its videos are downloaded as files only. Checks that download nothing skip it.
  Choose **Download pending videos** in its menu to get the files. Turning it on turns off the three switches above, and
  turning one of those on turns it off. A library folder has it under **Download options…**, for everything inside.

To turn a switch off again, choose **Allow checks** or **Allow downloads** in the same menu. Each skip is written to
the log with the reason. A Tartube import keeps Tartube's "Just check, don't download", "Disable checking and
downloading" and "Don't add videos to the database".

### Schedules

**Schedules → + Add schedule** runs checks at set times, in your computer's local time.

- **What it checks**: chosen channels, playlists and library folders (a folder checks the channels and playlists in
  it and its subfolders), all of them, or a URL to download. **Check and download** on a folder also downloads the videos
  you moved into it by themselves. It leaves out videos you cancelled, videos that are gone from their site, and those
  whose download failed less than a day ago.
- **What it does**: **Check and download**, or **Check only** (new videos wait on the check's operation for
  **Download All**), or **Custom download** and which one. If you delete that custom download later, the schedule checks
  and downloads as usual until you choose another.
- **When**: **Once**, **Daily**, **Weekly**, **Monthly**, **At startup** or **Every…** N minutes, hours or days. You
  can use a cron expression instead: minute, hour, day, month and weekday, such as `0 2 * * 1-5` (weekdays at 2:00)
  or `*/30 8-18 * * MON,THU`. **At startup** can wait some minutes after the app starts.
- **Limits** stops a run after a number of videos, megabytes or minutes, counted over all its channels and playlists
  together (see [Stop limits](#stop-limits)). It also sets how its downloads run: a
  speed limit (instead of the one in Settings → Network), how many run at once, and a **Priority**. Schedules due
  together run highest priority first, and their downloads go ahead in the queue. **Wait while downloads are
  running** starts a run only once no downloads run or wait; the schedule's last result says that it waits. **Run alone**
  runs before the other schedules that are due at the same time, which start when its checks are done. **Read whole lists**
  makes its checks ignore **Stop checking a channel after known videos**, for example for one full check a week.
- **Advanced → Quit Jo3ba when this run finishes** closes Jo3ba once the run is over and nothing else is
  downloading. A notice gives you 30 seconds to click **Stay open**. Jo3ba never shuts down the computer.

**Schedule checks…** in the menu of a channel, playlist or library folder opens this form for it. There you can also add
it to a schedule you already have.

Each schedule has an on/off switch, **Run now**, edit and delete. A schedule missed while the app was closed runs
once when the app starts.

### Rules

**Rules → + Add rule** decides what happens to the new videos a check finds.

- **Skip** leaves a video out. **Download** queues it even when the channel does not auto-download.
- Conditions include title, uploader, duration, upload date, views, subtitles, file size, age limit and chosen
  channels. Before a download, the file size is yt-dlp's estimate. Regular
  expressions and resolution are under the advanced option. Match all or any condition.
- The highest rule that matches decides. Use the arrows to change the order.
- **Test** shows which library videos a rule matches without changing anything.

### Stop limits

In **Settings → Subscriptions**:

- **Stop checking a channel after known videos**: stop after this many videos that are already in the
  library, downloaded or not (0 checks all). A new video in between does not start the count again. Until a check has
  got through the whole list once, checks do not stop early. Switch on **Also for playlists** to stop playlist checks
  the same way, and **Count videos that rules leave out** to count those too. Channels and playlists download what
  their check found, so the limit also ends their downloads.
- **Stop each batch**: stop a run after N videos, a size or N minutes. A run is a Download All, a Download Selected or
  a schedule, with all its channels and playlists together. Running downloads finish, and the rest are taken off the
  queue; they stay on their check for **Download All**. The video and time limits also end the checks of the run, and
  what a check found until then is kept. The limits also apply after Jo3ba is closed and opened again. The minutes count
  from the start of the run, and for automatic downloads from when they are queued.

### Playlist ranges

A check reads the whole channel or playlist. Versions up to 1.0.0-beta.23 stopped after the first 200 videos, so the
first full check of a channel or playlist you already had also lists its older videos. Those are not downloaded
automatically; download them yourself, for example with **Download All**. Videos added later download as usual.

**More → Playlist range…** in the **⋯** menu of a channel or playlist limits what a check reads and takes:

- **From item** and **To item**: read only items N to M of the list (yt-dlp's `--playlist-start` and
  `--playlist-end`). Item 1 is the newest video of a channel. Leave **To item** empty for no end.
- **Or only these items**: an item list such as `1,3,5-7` (yt-dlp's `--playlist-items`): item numbers and ranges,
  separated by commas. It is read instead of **From item** and **To item**, so leave those empty. The dialog says
  what is wrong with a list it can't use, such as `7-5` or `1;3`. With a list, **Stop checking a channel after
  known videos** is not used, since the list names exactly what is read.
- **At most this many new videos per check**: stop a check after this many new videos. The next checks take the rest, so a large
  channel is added a few videos at a time.

A download profile has the same fields. A channel or playlist without a range of its own uses its profile's;
**Use the profile's** clears its own range. **To item** may not be before **From item**. A playlist you add by its address
follows the fields and the order of the profile chosen for it.

A download profile's **Order** reads the list as it is, reversed (oldest first) or in random order (yt-dlp's
`--playlist-reverse` and `--playlist-random`). With reversed or random order, **Stop checking a channel after known videos** (Settings → Subscriptions)
is not used, since the newest videos no longer come first.

### Livestreams

Checks tell upcoming, live and finished streams apart. Upcoming and live streams are not downloaded by
auto-download or **Download All**.

- **Settings → Subscriptions → Livestreams** watches upcoming and live streams (every 5 minutes by default) and
  tells you when one starts or ends. **Sound an alarm when a stream starts** also plays a sound: a chime, a bell,
  beeps or a sound file of your own. **Play** lets you hear it.
- For one upcoming or live stream, right-click it in the library list or gallery and choose **Livestream → Alerts and
  recording…**. Notification, alarm, opening in the browser, recording and downloading the finished video can each be
  **On**, **Off** or **As in Settings** for this stream. Keep Jo3ba running with livestream monitoring and checks for that
  video enabled.
- Library **Tools → Cancel all livestream alerts** turns all of these off for every upcoming and live stream in the
  library now. Streams found later follow Settings. Recordings already in the queue stay there.
- A click on the system notification that a stream is live opens the stream in the browser. When several notices arrive
  together as one, a click shows Jo3ba.
- The popup that says a stream is live closes when the stream ends, or when you close it.
- Around a stream's announced start (from one minute before to 30 minutes after), Jo3ba looks every minute.
- A stream that was removed, made private or limited to members is no longer watched once that has lasted three hours.
- When a site reports a stream wrongly, choose **Livestream → Not a livestream**: the video is no longer watched and can be
  downloaded. **It is a livestream after all** takes that back.
- After each check, Jo3ba reads the RSS feed of the channel or playlist for upcoming and live streams that the check did
  not list. **Look for new streams in feeds, days back** sets how old an entry may be (7 days by default, 0 turns it off).
  YouTube feeds are found by themselves. For another site, enter an RSS or Atom address under **Edit URLs** in the menu of
  the channel or playlist; **Reset feed** goes back to the default one.
- Turn on **Open streams in the browser when they start** to open an upcoming stream when a check first finds
  it live. This works with notifications off and uses your browser mirror if you selected one. Streams already
  live when added stay closed. The setting is off by default.
- **Record livestream** in a video's menu records a live stream, or waits for an upcoming one. **Record
  automatically when a stream starts** records streams of auto-download channels. **Recordings at once** limits
  parallel recordings (2 by default).
- **Stop recording** saves what was recorded as a video file. **Cancel** leaves it unfinished, or deletes it when
  **Keep unfinished files** is off. **Livestream → Finish recording** makes a video file of an unfinished
  recording, also after a crash. When a recording starts again, the earlier part stays beside it, with
  **(live recording)** in its name.
- **End a recording after** (**Settings → Subscriptions**) sets how many minutes a recording may receive nothing before it
  is ended and saved, like one whose stream ended. Waiting for a stream to start does not count.
- **When a stream ends** decides whether the finished video is downloaded afterwards. A stream that was recorded to its
  end is not downloaded as well, unless its own **Download the finished video when it ends** is **On**: the recording then
  stays beside the video, with `(live recording)` in its name.
- A premiere that has aired is an ordinary video. It downloads by itself like any new video when its channel or playlist
  has auto-download on, whatever **When a stream ends** says. Off for that video under **Alerts and recording…** still
  keeps it from downloading.
- **Record from the beginning** works on some sites only (for example YouTube) and can use a lot of disk space.

**Kick, Twitch and other live sites.** Recording goes through yt-dlp, which reads live streams from many sites,
Kick and Twitch among them. Add the address of a channel that is live now (for example `https://kick.com/name`):
Jo3ba sees that it is live and asks whether to **Record** it. A Kick channel that is not live has nothing to record
yet, and a channel page is not a list of videos, so it can't be watched as a subscription; add a past broadcast's
own address to download it. To record with Streamlink instead, choose **streamlink** under **Settings → Downloads →
External downloader**: Streamlink's own plugins then read the stream (current Streamlink releases have one for
Kick). On Windows, **Settings → Tools & updates → Install / Update Streamlink** downloads the official build, checks
it and uses it. On Linux and macOS, install it with pip, Homebrew or your system's package manager; a plugin Streamlink
doesn't have can be loaded with `--plugin-dirs <folder>` in the external downloader's arguments. Streamlink is not
used when the site has a login in Jo3ba or the download is a clip.

---

## Move from Tartube

Click **Import** in the top bar (or **Import Tartube library** on the welcome screen).

1. Choose your `tartube.db` with **Browse...**, or click **Auto-Detect**. Tartube usually keeps it in
   `~/tartube-data/tartube.db`.
2. Review what will be imported and the options: skip duplicates, mark channels as subscribed, keep auto-download
   settings, import playlists, videos, marks (favourite, bookmark, watch later, archive), folders (as library
   folders), schedules, download options and custom downloads. Set **Tartube Downloads Folder** so the app can find the downloaded files.
3. Click **Start Import**. You can hide the window; progress shows in the main window.

Files on disk are not moved. Jo3ba looks for them in the folder of the chosen `tartube.db`; change **Tartube Downloads
Folder** if they are somewhere else. A video goes in every playlist that holds it, in Tartube's order. Videos waiting in
Tartube are not queued for download.

Favourite channels, playlists and folders stay favourites, and hidden folders stay hidden. Tartube's FFmpeg options are
not imported.

Tartube's **download options** become download profiles (**Settings → Quality & formats**), and the channels, playlists,
folders and videos that had them get the profile: a channel that Tartube saved as MP3 is saved as MP3 by Jo3ba. Options
that download the same way become one profile. A channel that already has a profile keeps it. What you left at Tartube's
default follows your settings in Jo3ba, except that the picture quality is the best there is and that only what Tartube
embedded in the file (thumbnail, details) is embedded. Tartube's general options, if you changed them, become the profile **Tartube**, which nothing uses until you choose it. Sets of options that you changed but
applied to nothing become profiles too. Options that a
profile cannot have, such as filters by title or date, are named in the result; set them under Settings or
**Subscriptions → Rules**. Passwords, cookies and proxies stay in Tartube's file: enter them again under
**Settings → Network**.

Tartube's scheduled downloads become schedules that are **switched off**, so nothing starts by itself. Switch on the ones
you want under **Subscriptions → Schedules**. A timetable with several times gives one schedule for each time, and one
that ran a custom download still runs it. A schedule whose name you already have is left as it is.

Tartube's **custom downloads** are added under **Settings → Downloads → Custom downloads**, with their check first,
waits, subtitle and livestream filters and splitting into clips. One that does the same as a usual download is not
added, and one whose name you already have is left as it is. Downloading from another website, removing SponsorBlock
slices, and a wait after each whole channel are not brought over, and are named in the result: choose a mirror in the
custom download, or a profile with SponsorBlock, instead. A wait is an hour at most.

Tartube keeps lists of what it downloaded (`ytdl-archive.txt`). With **Don't download again what Tartube downloaded**, on
by default, the import puts them in Jo3ba's own list and turns on **Settings → Downloads → Use yt-dlp download archive**,
so videos you deleted since are not downloaded again. Videos that are in the library without a file are left out, so you
can still download them. Untick it to leave that setting as it is.

A Tartube import never turns on auto-delete. If you use auto-delete, the days of imported videos count from the import,
not from the day Tartube downloaded them. Videos imported with an older version of Jo3ba count this way after you import
once more.

You can import the same database again. It adds what is new, finds files that were missing and corrects wrong links.
Tartube's marks are taken over once per video, so marks you change in Jo3ba stay as they are. A video you removed from
the library comes back with another import.

If Jo3ba can't read an item of the database, it skips it and names it in the result. The rest is imported.

**Python 3 is needed for `tartube.db`.** Tartube stores its database in a Python format. The app converts it with
its script `tools/convert_tartube_db.py`, which it runs with `python3`, or `python` if `python3` is not found. One
of them must be on your PATH. Install Python from [python.org](https://www.python.org/) and restart the app if the
import says Python was not found. The wizard also accepts a `.json` file made by that script, which does not need
Python on this computer.

---

## Settings

Open Settings with the gear button or `Ctrl+,`. The search box above the page list searches every page. Changes
save by themselves. Each page has **Reset to defaults**.

| Page | What is on it |
|---|---|
| General | Interface language, theme, layout style; library scrolling and hover preview; nicknames, frames and marks in the Library; which player plays videos ([Use another player](#use-another-player)); start with the system, tray icon, minimise and close to tray, system notifications; clipboard watching; confirmations before removing videos, channels, clearing the queue, deleting a tag or collection, and deleting a rule or schedule |
| Downloads | Download folder; external downloader; downloads at the same time and per site; pause between downloads (fixed or random); fragments at the same time; restart stalled downloads; retries of failed downloads, the waits before them (longer when the site limits downloads) and a wait after a failed download; waits yt-dlp makes between requests, downloads and subtitle files; extra yt-dlp arguments used only to list formats and subtitles; resume unfinished downloads; quit Jo3ba when all downloads finish; never overwrite files; the upload date as the file's date; a shortcut to the video's page; drop zones; custom downloads; files saved with each video (thumbnail, description, video details, comments, dubbed audio tracks), the audio tracks of a video with several languages (one, every language, or chosen languages, all in the one file), embedding the thumbnail and video details, and where each file goes (next to the video, in a `.data`, `.thumbs` or `.subs` sub-folder, or deleted after the download); errors and warnings to ignore (videos not found, copyright and age-restriction errors, your own list of texts or regular expressions): a download with one of them is skipped instead of failing; keep unfinished files; yt-dlp download archive |
| Quality & formats | Video quality; highest resolution for all downloads; SponsorBlock; download profiles |
| Subtitles | Save subtitles, languages, auto-generated captions, live chat, format, convert, embed |
| Subscriptions | Check interval; stop limits; livestreams and their alarm sound |
| Network | Browser cookies (browser, profile, Linux keyring); site logins; other logins (video password, two-factor code, Adobe Pass, .netrc, yt-dlp's config file); speed limit and other limits at set hours; proxy; geo-restriction bypass, user agent, referer and certificate checks; Proton VPN; mirrors |
| Library & storage | Databases; export and import; data folder; search index; database maintenance; backups; storage, the Temporary folder and auto-delete; download history |
| Tools & updates | yt-dlp program and updates (youtube-dl works too, but yt-dlp is recommended: clips, comments, SponsorBlock and several audio tracks need it; you can enter the name of another youtube-dl fork) and **Leave out yt-dlp's own options** for youtube-dl and other forks; the JavaScript runtime yt-dlp uses and its program; FFmpeg program and installer; Streamlink installer (Windows); app version and updates |
| Advanced | Log detail; SponsorBlock server; Splunk logging; reset all settings |

**Interface language** offers English, Arabic, Chinese (Simplified and Traditional), Dutch, French, German,
Japanese, Korean, Russian, Spanish, Tamil, Turkish and Vietnamese. It
changes the whole app at once; running downloads and what you are typing are kept. **Computer's
language**, which a new installation starts with, uses the language of your computer when Jo3ba has it, and English
otherwise. Logs, the terminal and messages from yt-dlp stay in English. In number boxes, type decimals with a point or a
comma, without thousands separators. On Linux, Chinese, Japanese, Korean and Tamil need a font that has their letters, such
as the Noto fonts of your distribution.

### Subtitles

On **Settings → Subtitles**: turn on **Save subtitles**, choose **All languages** or **Chosen languages**, and
optionally **Include auto-generated** and **Include live chat**. **Subtitle format** asks the site for SRT, VTT or
ASS. In **Own format list**, write formats in order with a slash between, such as `srt/vtt/best`: the first one the site
has is used. **Convert to this format** converts when the site lacks it. **Embed in video file** also puts them in the
video. With **All languages** and **Include auto-generated**, Jo3ba saves every language the creator made and the
auto-generated subtitles of the spoken language, not YouTube's machine translations. For a translation, use **Chosen
languages** and choose its language. Converting and embedding need FFmpeg. Subtitles are saved next to the video as `Title.language.ext`. A
download profile can follow these settings, save no subtitles, or choose its own.

### SponsorBlock

**Settings → Quality & formats → Sponsor segments**: off, mark segments as chapters, or remove them from the video.
Choose the segment kinds under **Segments to mark or remove**. Removing cuts the segments out of the file and
re-encodes around the cuts. Both need FFmpeg. A download profile can set its own mode, and can also remove
chapters by title or split a video into chapter files (see [Download profiles](#download-profiles)).

### External downloaders

**Settings → Downloads → External downloader** chooses **Built-in (yt-dlp)**, **aria2c**, **streamlink**,
**ffmpeg** or **Custom**, with an optional program path and extra arguments. **aria2c (8 connections)** fills in a
common setup. A download profile can override it.

### Audio tracks in several languages

Some sites offer a video with several audio languages, and yt-dlp normally keeps only one of them. **Settings →
Downloads → Audio tracks** keeps more, as audio tracks of the one video file:

- **One track (the best)**: as before; the default.
- **Every language**: the best track of each language, the original language first.
- **Chosen languages**: the languages in **Audio languages**, in that order, as codes separated by commas
  (`en, de, ar`). `en` also takes `en-US` and `en-GB`. Languages the video doesn't have are skipped, so a single
  language here also picks which language you get.

The built-in player's **Audio** menu, and most other players, switch between the tracks. When the video has only one
language, nothing changes. Tracks merged into the video are not saved again as separate **dubbed audio tracks**
files. The setting is not used for an audio-only profile, a profile with its own format string, a format picked in
Add Download, livestream recordings or Streamlink. If the chosen tracks can't be downloaded, the download falls back
to the usual single track.

### Tray and notifications

On **Settings → General**:

- **Show tray icon** (on by default). Its menu has Show/Hide window, Add download…, Pause all, Resume all, Check all
  subscriptions, Download all, Stop checks and downloads, Open downloads folder and Quit. **Download all** resumes the
  queue, checks every subscription and downloads what is waiting. **Stop checks and downloads** ends every running check
  and pauses the queue. Schedules run again at their next time; a one-time schedule counts as run.
- **Close to tray** is on by default: closing the window keeps the app running. Quit from the tray menu or **More
  options → Exit**. **Minimise to tray** is off by default.
- On Linux desktops without a tray (GNOME needs the AppIndicator extension), the window is never hidden.
- **Show system notifications**, with a switch each for finished and failed downloads, new videos, failed backups,
  livestreams, low disk space or auto-delete, and every operation that ends (off at first). By default they appear only when the window is hidden or not
  focused.

Error messages have **Copy**, **Copy log** and **Open log folder** buttons. **Copy log** copies the end of the
shareable log, with addresses, titles, names and paths hidden. Right-click it and choose **Copy full log** for the
full log, which shows them.

---

## Network: cookies, logins, proxy, VPN and mirrors

All in **Settings → Network**.

- **Use cookies from a browser**: downloads as you, so age-restricted and members-only videos work. Sign in to the
  site in that browser first. Browsers found on this computer are listed first; **Look again** searches again.
  Chrome, Edge and other Chromium browsers on Windows encrypt their cookies, so yt-dlp often cannot read them.
  Choose the **Browser profile** you are signed in with. On Linux, **Keyring (Linux)** says where a Chromium
  browser (Chrome, Vivaldi, Brave…) keeps the key to its cookies, such as **KWallet 6** on KDE Plasma 6 or **GNOME
  Keyring**; **Automatic** lets yt-dlp find it. A site login with a cookies file replaces the browser's cookies for
  that site; the two are never passed together.
- **Site logins** (under **Accounts**): a username and password, or a cookies file, per site. Passwords are kept in
  the system's secret store and never shown again, and never appear on a command line or in the log.
- **Other logins** (an advanced section): a **Video password** for protected videos (such as on Vimeo), a
  **Two-factor code**, an **Adobe Pass TV provider** with its user name and password for TV sites, **Use a .netrc
  file**, and **Use yt-dlp's own config file** (its options then apply to every run, and can clash with Jo3ba's).
  Passwords and codes are kept like site logins.
- **Speed limit**: a maximum speed. **Speed limits are for** chooses each download, or all downloads together: the limit
  is then divided by the number of downloads that may run at once. This also holds for the limits below and a schedule's.
- **Other limits at set hours**: from and until a time (past midnight is fine), on every day, weekdays, weekends
  or one day of the week. During those hours a download gets **Maximum speed during these hours** instead of the
  usual limit, and **Downloads at once during these hours** replaces the usual number (leave it empty to keep
  it). A speed is set when a download starts; the number of downloads changes as the queue runs.
- **Advanced: timeouts, retries and IP** also has **Geo-restriction bypass** (yt-dlp's default, always, never, or
  pretend to be in a country with a two-letter code such as `US`, or pretend to have an address of a block such as
  `192.0.2.0/24`), **Proxy for country checks** (used only where a site checks your country, not for the video itself,
  and never through a VPN route), **User agent** (the browser name sent to
  sites; empty for yt-dlp's own), **Referer** (the web page yt-dlp says it came from, for sites that only play a
  video embedded in their own pages; a full `https://` address) and **Don't check security certificates** (for a
  site whose certificate has expired or a network that inspects secure connections; leave it off otherwise, since
  a fake site isn't noticed while it is on, and the setting shows a warning) and **Read video details without
  encryption** (for a network where secure connections fail; few sites still allow it). Downloads and checks use all of them,
  and a profile's extra arguments win over them.
- **Proxy**: **Use a proxy**, then a **Proxy mode**:
  - **One proxy**: **Kind** (HTTP, HTTPS, SOCKS4, SOCKS4A, SOCKS5 or SOCKS5H; SOCKS4A and SOCKS5H
    let the proxy look up site names), **Server** (without `http://`), **Port**, and
    **User name** and **Password** if the proxy needs them.
  - **Rotate through a list**: one proxy per line, like `socks5://user:password@host:1080` or `http://host:8080`.
    Lines starting with `#` are skipped. Each new download takes the next proxy. When a site blocks a proxy,
    rate-limits it ("429 Too Many Requests", "confirm you're not a bot", "403 Forbidden") or the proxy cannot
    connect, the download moves to the next proxy and resumes. This does not use up one of its attempts. The
    blocked proxy rests for 10 minutes, then 30, then 2 hours, until the app restarts. When every proxy rests, a
    download fails with "Try again later". If the list has no usable proxy, downloads stop instead of going out
    without one.

  Proxy passwords are saved in the settings file. They show as `***` in the download output, error messages and
  the log. FFmpeg can use only `http://` proxies. With a SOCKS or HTTPS proxy, as on a VPN route, Jo3ba downloads the whole
  video and cuts out a time range itself, which takes longer and needs more space for a while. Many livestreams cannot be
  recorded through such a proxy: choose Streamlink as the external downloader, use an HTTP proxy, or, on YouTube, record
  the stream from its start. A download on a VPN route goes through the route only, never through a proxy as well.

  Checks, channel feeds, pictures, comments and metadata use the proxy too. A check takes the next free proxy of the
  list and does not try another one when it fails. While the list has no usable proxy, nothing is requested. A single
  proxy that is not valid is ignored, and requests go out without it. **Play online** does not use the proxy.
- **Advanced: timeouts, retries and IP**: leave a field empty to keep yt-dlp's default.
  - **Connection timeout**: seconds a silent connection is kept (yt-dlp's default is 20).
  - **Retries**: how often a failed request for the video is tried again (default 10).
  - **Page retries**: the same for the video page (default 3).
  - **Source address**: the IP address of this computer to connect from, when it has several.
  - **IP version**: **Automatic**, **IPv4 only** or **IPv6 only**.

  A download profile's **extra arguments** win: if they set `--retries`, for example, the setting is not added.
  Through a VPN route, the route's own short timeout and retries are used, and the source address and IP version
  are left out, because they would stop yt-dlp from reaching the route.
- **Proton VPN**: route downloads through Proton VPN servers without changing your system VPN. See
  [VPN routes](features/vpn-routes.md). This is experimental.
  Thumbnails that checks find for a channel or playlist on a VPN route are fetched through that route too.
- **Mirrors (Invidious / Piped)**: use a YouTube mirror for **Open in browser** and, optionally, as a fallback when
  YouTube blocks a download. Other sites are never rewritten. Every mirror you add, also one of the kind **Custom**, is
  in the **Open on** menu of videos and queue rows.

---

## Storage, backups and databases

All in **Settings → Library & storage**.

### Export and import

- **Export Data** saves the library as a JSON backup (channels, playlists, videos, marks, tags, folders, rules and
  schedules, never site logins), a CSV spreadsheet or a plain list of URLs. **Settings → Library & storage** chooses
  whether the CSV uses commas or vertical bars. Imports recognise either one. The CSV also holds the channels, playlists
  and folders, and where each video came from.
- **Import Data…** reads a JSON export. Choose **Skip existing**, **Update existing** or **Replace** for what is
  already in the library. The library is backed up first.

### Your settings

- **Export settings…** saves every setting to a JSON file. Proxy and site passwords, API keys, tokens and VPN
  servers are left out. So are records of this computer, such as whether Jo3ba starts with the system. Paths to
  folders and programs are written, and marked as from this computer.
- **Import settings…** reads such a file and lists each setting it changes, with the old and the new value. Nothing
  changes until you click **Apply these settings**; **Keep current settings** leaves everything as it is.
- Before applying, Jo3ba saves your current settings in the `settings-backups` folder next to `settings.json`. It
  keeps the newest ten.
- A file from a newer Jo3ba is refused. Settings this version does not know are ignored. A path to a folder
  that is not on this computer is kept as it is here. Programs (yt-dlp, FFmpeg, players, downloaders), their arguments
  and yt-dlp's config file always stay as chosen on this computer, so a file from someone else cannot run anything.
  Restart Jo3ba after an import so every screen uses the new settings.

### Backups

**Back up the library**: **Off**, **Keep one**, **Daily** or **Every start**, and how many to keep. **Back up now**
makes a copy. **Restore from backup…** replaces the library with a backup and restarts the app.

### Databases

You can keep several libraries, each in its own database file. Under **Databases**: **Create new database**, **Add
existing .db file…**, **Switch**, **Rename**, **Open folder** and **Remove from list** (the file stays on disk).
Switching reloads the Library, Subscriptions and Queue. **Download folder…** sets where the open database's downloads go.
Files already downloaded stay where they are.

### Maintenance

- **Rebuild search index** when the Library search misses videos.
- **Check database** checks the database for errors. **Tidy & compact** cleans broken links and frees unused space.
- **Timestamps of all videos**: **Read timestamps again** saves each video's chapters, or the times in its description.
  Timestamps you typed are replaced where a video has its own. **Clear timestamps** forgets the saved ones.
- **Descriptions of all videos**: **Update from saved files** reads them again, and **Clear descriptions** clears them, also
  those you typed. The saved files are not changed.
- **Comments of all videos**: **Read comments again** and **Clear comments** are about the copy kept for searching and
  the comments kept in the database, when that is on. The `.info.json` files are never changed.

### Storage and auto-delete

- **Drives** shows the free space of every drive the library uses. **Library size → Analyze** shows the largest
  videos, the size per channel, and how many videos, channels, playlists and folders the library has.
- **Warn below** N GB free (4 by default, 0 is off): the status bar and a notification say so, and downloads go on.
- **Pause downloads below** N GB free (2 by default, 0 is off): the queue pauses when a drive gets too full. Free
  space, then **Resume All**. Running downloads may finish, but they pause too once only half of that space is left. A
  live recording stops then, and what was recorded is saved.
- **Auto-delete** deletes old downloaded files every day. It is off by default and needs two switches: the master
  switch here, and **Auto-delete…** on each channel, playlist or library folder it should apply to. Both ask before
  they turn on. Set **Older than** N days, **Only if watched** and **Keep favourites**; an item can have its own
  number of days. **Count from the upload date** counts the days from the upload instead of the download.
  **Remove from the library, keep the files** takes the videos out of the library and deletes nothing; a later check
  can list them again, and so can **Scan Files**. **Auto-delete also runs after downloads** runs it each time all
  downloads have ended, too.
  - Archived videos (**Archive (keep)**), files used by another video and files on a disconnected drive are never
    deleted.
  - Files are deleted permanently, not moved to the recycle bin. The video stays in the library as removed;
    **Download again** brings it back.
  - **Preview auto-delete** lists what would go. **Delete now** asks first.

---

## Updates

**Settings → Tools & updates**:

- **yt-dlp**: **Update yt-dlp** installs the latest release. **Check for a new yt-dlp when the app starts** and
  **Install it without asking** do this by themselves. **Update yt-dlp before
  downloads** updates it when the queue starts a download and nothing else is running, at most once an hour. If the
  update fails, downloads start with the installed version. Sites change often; updating yt-dlp fixes many failed
  downloads.
- **FFmpeg**: **Check** shows the installed version. **Install / Update FFmpeg** downloads a build into the app's
  own folder (Windows and Linux).
- **Jo3ba**: **Check for App Updates**, then **Download Update**, then **Restart & Update**. The download
  is checked against the release's checksums, and the replaced files are backed up so a failed update can be rolled
  back. **Check for
  a new version when the app starts** and **Include beta versions** control automatic checks. If the app's folder
  cannot be written to, it offers to open the release page instead. The **About** window (**⋯** → **About**) has the
  same buttons under the version, and shows the same update: one started there also shows here.

---

## Keyboard shortcuts

Press `F1` (or `?` outside a text box), or choose **More options → Keyboard Shortcuts**, to see this list in the
app. **More options → Help** shows this guide in the app. On macOS, use `Cmd` instead of `Ctrl`.

| Keys | Action |
|---|---|
| `Ctrl+1` / `Ctrl+2` / `Ctrl+3` | Library / Queue / Subscriptions |
| `Ctrl+,` | Open or close Settings |
| `Ctrl+N` or `Ctrl+D` | Add Download |
| `Ctrl+K` or `Ctrl+F` | Focus the search box |
| `F5` or `Ctrl+R` | Refresh the current view |
| `Escape` | Close the open dialog or overlay |
| `Delete` | In the video list: remove the selected or ticked videos (asks first) |
| `F1` or `?` | Show or hide the shortcuts |
| `F2` | In the Library, rename the selected video, channel or playlist |

In the player window:

| Keys | Action |
|---|---|
| `Space` | Play or pause |
| `←` / `→` | Back or forward 10 seconds |
| `↑` / `↓` | Volume up or down |
| `0` to `9` | Jump to 0% to 90% of the video |
| `M` | Mute |
| `F` | Fullscreen (`Escape` leaves it) |
| `C` | Subtitles on or off |
| `N` / `P` | Next or previous video |
| `S` | Shuffle |
| `R` | Repeat: off, all, one |

---

## Known limits

- **Some text stays in English in every language:** the output of yt-dlp and FFmpeg in the Terminal tab, the logs, and
  error details that come from the download tools.
- **Log detail** and the Splunk settings take effect when the app starts again.
- There is no subtitle translation in the app, and the proxy has no connection test or bypass list.

---

## Troubleshooting

Open **More options → View Logs** to read up to 2,000 recent lines in the newest file. Filter the lines by
text, choose **Refresh** to see new events or **Copy** to copy the displayed lines. **Open log folder** gives
you the older files. The viewer starts with the shareable log. The full log contains private details.
Set **Settings → Advanced → Log detail** to **Debug** and restart the app to log more.

For yt-dlp downloads and subscription checks, **Settings → Advanced → Downloader log** lets you choose
which summaries to save. Turn on just the categories you need, then run the operation again and select
**Downloader log** in the viewer. The number after # groups lines from the same yt-dlp run in this session.
Command summaries show selected switches with values omitted. Output shows stages, errors show the
failure category and warning count, and metadata shows duration and format and entry counts as JSON.
Progress records changes in whole percentages. These controls leave the app logs and Queue terminal unchanged.

**Downloader log: full text** also writes what yt-dlp runs and prints, word for word. Passwords, cookies and tokens are
hidden, but titles, addresses and folders stay readable, so check the file before you share it.

**Settings → Advanced → Terminal** chooses what **Queue → Terminal** shows: commands, output, progress lines, JSON, and
the errors and warnings of checks and of downloads. Lines left out are not kept with the download either.

**More options → About → System information** lists Jo3ba's version, the versions and paths of yt-dlp, FFmpeg,
LibVLC, Node.js and Deno, the OS and the folders Jo3ba uses. **Copy system information** copies them for a bug report
(the folder paths can contain your user name). **Test a yt-dlp command** runs the yt-dlp Jo3ba uses with your
arguments, such as `--version` or `-F` and a video URL, and shows what it printed.

### yt-dlp is not found

- Install yt-dlp from its [releases page](https://github.com/yt-dlp/yt-dlp/releases), or with
  `pip install -U yt-dlp`.
- Or choose the program in **Settings → Tools & updates → yt-dlp program → Browse…**.

### Downloads fail

- Press **Update yt-dlp** in **Settings → Tools & updates**. A "no such option" error also means yt-dlp is too old.
- "Sign in to confirm", age-restricted or members-only videos: use **Use cookies from a browser** or add a site
  login.
- "403 Forbidden" or a region lock: try a proxy or a VPN route. "429 Too Many Requests": a proxy list or VPN
  routes move downloads to another address by themselves. Without them, set **Wait when the site limits downloads**
  (see [Failed downloads: retries and waits](#failed-downloads-retries-and-waits)).
- Slow or unreliable connection: raise **Connection timeout** or **Retries** in **Settings → Network → Advanced:
  timeouts, retries and IP**. If a site fails only over IPv6, choose **IPv4 only**.
- The video may be private or removed. Check it in a browser.
- Look at the **Errors** and **Terminal** tabs in the Queue for the full message.

### A download seems stuck

With **Settings → Downloads → Restart stalled downloads** on (the default), a download that makes no progress for
5 minutes (**Stalled after**) is stopped and started again from its part file, up to 3 times (**Restarts before
failing**). Then it is Failed with "Download stalled" and its part file is kept, so **Retry** continues it. Waits you
set under **Advanced: waits yt-dlp makes** are added to the time. A download on a VPN route moves to another route
instead. Live recordings and external downloaders are not restarted.

Otherwise right-click it and choose **Cancel**, then **Retry**. The queue is kept if you restart the app.

### Downloads paused by themselves

A drive is below the **Pause downloads below** limit. Free space or lower the limit, then **Resume All**.

### "The drive of the folder … is not connected"

Connect the drive, then **Retry** the download. Jo3ba does not save the video on another disk instead. On Linux this is
known for drives your desktop mounts (`/media`, `/run/media`) and for those in `/etc/fstab`; on macOS for `/Volumes`.

### Videos and audio are separate files, or SponsorBlock, chapters and subtitles are missing

FFmpeg is missing. Install it (see [Updates](#updates)). Use **Library → Tools → Repair Split** for downloads that
are already split.

### A download is Failed, but the video is on disk

yt-dlp sometimes ends with an error after the file is finished. Jo3ba checks such a file with ffprobe and saves it
as downloaded when it is complete; the error stays in the download's warnings. The check needs ffprobe (installed with
FFmpeg) and the video's length, and it only accepts a file whose embedded tags name the video. Keep **Embed metadata**
on in your profile (it is on in the built-in profiles), so new downloads carry them.

The file is always checked against the video you asked for. If a mirror or the fallback client describes another
video (another ID or another length), a file it left is not accepted.

When the file cannot be checked either way, the download stays Failed and nothing of it is deleted, even with **Keep
partial downloads** off: not when it fails, is paused or cancelled, or when a later retry finishes. It is not retried
on its own or moved to another VPN route once a transfer has started, so the file is not replaced while you look at it.
A route that fails before anything is downloaded still hands the download to the next route. Its error says how much
is kept; files on a drive that stopped answering are not counted. Play the file to see whether it is whole, then
**Retry** the download or remove it.

### Videos do not play

- On Linux, install VLC.
- Check that the file is complete. **Library → Tools → Scan Files** and the **Missing** view help find moved or
  deleted files.
- Try **Open with default app** or **Open in built-in player** from the video's menu.
- If you chose another player, check its path in **Settings → General → Playback**.

### Library search misses videos

**Settings → Library & storage → Rebuild search index**.

### Database errors

Close every copy of the app and start it again. Then run **Settings → Library & storage → Check database**, and
**Tidy & compact** if it reports problems. If that does not help, use **Restore from backup…**.

### The window disappeared

**Close to tray** is on. Click the tray icon, or quit from its menu.

### Tartube import says Python was not found

Install Python 3 and make sure `python3` or `python` runs in a terminal, then restart the app.

### System warnings when starting the app

- **Windows**: `Jo3ba.exe` is signed, with the publisher "Open Source Developer Mahmoud Darwish". SmartScreen may still warn while
  the certificate is new. Click **More info → Run anyway**, or before extracting,
  open the zip's **Properties** and tick **Unblock**.
- **macOS**: if macOS refuses to open the app, run `xattr -dr com.apple.quarantine` on the extracted folder.
- **Linux**: if it does not start, make the program file executable with `chmod +x`.

### Reporting a problem

Report problems on [GitHub Issues](https://github.com/Hamza-Labs-Core/Jo3ba/issues). Include the app
version (**More options → About**), your system, the steps, the error message and the log. Prefer the
`app-YYYYMMDD.log` file, which hides personal details.

---

## Where files are kept

| What | Where |
|---|---|
| Settings (`settings.json`) | The `Jo3ba` folder in your user settings folder: `%APPDATA%\Jo3ba` on Windows, `~/.config/Jo3ba` on Linux and macOS |
| Library database | The data folder: `%LOCALAPPDATA%\Jo3ba` on Windows, usually `~/.local/share/Jo3ba` on Linux. A new library is `jo3ba.db`; one made before 0.3.51 keeps the name `makeitoffline.db`. |
| Logs | The `logs` folder in the data folder |
| Backups | The `backups` folder in the data folder. **Settings → Library & storage → Backups → Open backups folder** opens it. |
| Downloads | `Jo3ba` in your Videos folder (Movies on macOS) unless you change it. **Settings → Downloads → Download folder → Open** opens it. |

**Settings → Library & storage → Data folder → Open Folder** opens the data folder.

### Your data moves to the Jo3ba folder

Versions up to 0.3.50-beta kept their data in folders named `Make-It-Offline`. A newer version moves them on its
first ordinary start: not on the start that finishes an update in the app, so the update can still be undone, but on
the next one:

- `%LOCALAPPDATA%\Make-It-Offline` to `%LOCALAPPDATA%\Jo3ba` (library, logs, thumbnails, backups, VPN files)
- `%APPDATA%\Make-It-Offline` to `%APPDATA%\Jo3ba` (settings and the list of databases)
- On Linux and macOS, the same folders under `~/.local/share` and `~/.config`

The folders are only renamed, before anything opens a file in them. Nothing is copied or deleted, and no file inside
is changed. Your settings, library and backups may still name the old folders; the app reads those paths as the same
place in the `Jo3ba` folder, and saves new paths there.

Both folders are renamed, or neither, so the app never uses one old and one new folder:

- If one folder cannot be renamed (a file in it is open in another program), the app renames the other one back,
  uses the `Make-It-Offline` folders this time and tries again at the next start.
- If a `Jo3ba` folder with files in it is there already, nothing is renamed: the app keeps using the
  `Make-It-Offline` folders and says so in the log. Move or rename the `Jo3ba` folder to let it rename yours at the
  next start. An empty `Jo3ba` folder is removed first. When only the `Jo3ba` folder holds a library or settings
  (the `Make-It-Offline` one holds just something left over, such as settings backups), the app keeps using the
  `Jo3ba` folder and leaves the other one alone.
- If the old app is still open, Jo3ba does not start and says so in a window: close the old app (also from the tray)
  and start Jo3ba again.
- While another Jo3ba window is open, a second one uses the folders as they are and renames nothing. The folders are
  renamed only when no other Jo3ba is running.
- While an update is being finished, nothing is renamed: if the update is undone, the previous version finds its
  folders as it left them.

Each step is in the full log (`jo3ba-*.log`), in lines that start with `Data folders:`. The `Jo3ba` folder keeps a
small file `.moved-to-jo3ba`: it tells the app that the move is done, so a `Make-It-Offline` folder made again later
(by an old copy of the app) is never taken for your library.

Your download folder does not move. If your settings named no download folder, downloads keep going to
`Videos\Make-It-Offline`, where your files are. The FFmpeg the app installed and the download archive stay in
`%LOCALAPPDATA%\MakeItOffline` (`~/.local/share/MakeItOffline`) if they are there, and the app keeps using them.

The program is now `Jo3ba.exe` (`Jo3ba` on Linux and macOS). The update counts as done once Jo3ba has started; if
it closes before its window is up, the previous version is put back and started. If not every file of the previous
version can be put back, nothing is started and the app says to install Jo3ba again. As soon as the update is done,
in that same session, Jo3ba writes and checks its own login entry (if **Start with the system** is on), removes the
old entry, and removes `MakeItOffline.Avalonia.exe` (`MakeItOffline.Avalonia` on Linux and macOS), so the next login
starts Jo3ba, and that start moves your data. If the old program is still in use, Jo3ba tries again a few times, and
again at the next start. Pin `Jo3ba.exe` to the taskbar or Start menu again.

The logs folder contains two app logs and an optional downloader log. Each rolls daily or at 10 MiB and retains up to 30 files.

- `app-YYYYMMDD.log`: steps, timings and errors, with addresses, titles, names and paths hidden. Share this one.
- `jo3ba-YYYYMMDD.log`: the full log, including download details. Logs from before 0.3.51 are named `makeitoffline-YYYYMMDD.log`.
- `downloader-YYYYMMDD.log` contains the downloader summaries you enabled.

Extra databases made under **Databases** can be anywhere you chose; the list of them is `databases.json` in the
settings folder.
