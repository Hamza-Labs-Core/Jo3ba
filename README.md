<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="src/MakeItOffline/Assets/Brand/jo3ba-icon-256.png">
    <img src="src/MakeItOffline/Assets/Brand/jo3ba-icon-light-256.png" alt="" width="128">
  </picture>
  <br>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="src/MakeItOffline/Assets/Brand/jo3ba-wordmark.svg">
    <img src="src/MakeItOffline/Assets/Brand/jo3ba-wordmark-on-light.svg" alt="Jo3ba" width="260">
  </picture>
</p>

[![Build](https://github.com/Hamza-Labs-Core/Jo3ba/actions/workflows/build.yml/badge.svg)](https://github.com/Hamza-Labs-Core/Jo3ba/actions/workflows/build.yml)
[![PR Checks](https://github.com/Hamza-Labs-Core/Jo3ba/actions/workflows/pr.yml/badge.svg)](https://github.com/Hamza-Labs-Core/Jo3ba/actions/workflows/pr.yml)
[![Release](https://github.com/Hamza-Labs-Core/Jo3ba/actions/workflows/release.yml/badge.svg)](https://github.com/Hamza-Labs-Core/Jo3ba/actions/workflows/release.yml)
[![Version](https://img.shields.io/badge/version-1.0.0--beta.40-blue)](docs/releases/v1.0.0-beta.40.md)

Jo3ba (جعبة, a quiver or pouch) is a desktop app for downloading videos and keeping a library of them to watch offline. It uses [yt-dlp](https://github.com/yt-dlp/yt-dlp), so it works with YouTube and the other sites yt-dlp supports. It runs on Windows, Linux and macOS (Apple Silicon).

**Coming from Tartube?** Jo3ba can import your Tartube database. Check the [feature comparison](docs/TARTUBE-PARITY.md) for differences in playback, livestreams, file handling and settings.

**New to this kind of app?** Paste a link to download a video. Or subscribe to a channel, and the app checks it for new videos and downloads them for you. Everything you download lands in a library you can search, sort and play.

The app is in beta. Expect rough edges, and back up your library (Settings → Library & storage → Backups).

## Main features

**Downloading**
- A queue that survives restarts, with priorities, pause, resume and retry, and partial downloads that pick up where they stopped.
- Download profiles for quality, container, audio-only, subtitles, SponsorBlock, file-name template and extra yt-dlp arguments, for one download or a whole channel.
- Speed limits, concurrent and per-site limits, and a proxy. Optional VPN routes run WireGuard tunnels inside the app, per download or per channel.
- Subtitles, thumbnails, descriptions, `.info.json`, comments and dubbed audio tracks.
- Clips (time ranges), format listing, classic mode (save to a folder without adding to the library), and external downloaders (aria2c, streamlink).
- Logins kept in the system's password store, or cookies from your browser.
- Livestreams: alerts when a stream starts, recording, and downloading the finished video.
- **Show terminal** on any download or operation opens its own output (yt-dlp, FFmpeg), so you can see why something failed.

**Subscriptions**
- Follow channels and playlists. Check one, the ticked ones or all, and download what's new by hand or automatically.
- Per-channel download folder, profile, VPN route and auto-delete.
- Schedules (at startup, every N minutes/hours/days, chosen weekdays) and rules that skip or auto-download what a check finds.
- Import from a YouTube Takeout CSV, OPML or a list of URLs.

**Library**
- Gallery and list views with a details panel, plus views for New, Continue watching, Watch later, Bookmarks, Favorites, Unwatched, Recent, Unsorted, Missing, Not downloaded, Livestreams and Archived.
- Ranked full-text search with `"phrases"`, `-word`, `OR`, `title:`, `uploader:`, `tag:` and `re:/regex/`; filters and saved searches.
- Library folders, tags and collections.
- Tools: scan disk for files you already have, find duplicates, repair downloads left as separate video and audio files, check for missing files, convert formats.
- Database backups and restore, several databases, and export to JSON, CSV or a URL list.

**Playback and the desktop**
- A built-in player (VLC) in its own window: resume position, audio and subtitle tracks, speed, play all and shuffle. Click the video to play or pause, double-click for full screen. Videos can also play in your default app or in another player such as mpv, VLC, MPC-HC or IINA.
- Tray icon, system notifications, start with the system, keyboard shortcuts (press **F1** to see them) and drag-and-drop of links.
- On Windows, the app draws its own title bar to match the theme.
- Seven themes, three layouts, and the interface in 14 languages, with British and American English:
  English, Arabic, Chinese (Simplified and Traditional), Dutch, French, German, Japanese, Korean,
  Russian, Spanish, Tamil, Turkish and Vietnamese.
- In-app updates.

## Download and install

Get the latest release from the [Jo3ba website](https://hamza-labs-core.github.io/Jo3ba/) or [GitHub Releases](https://github.com/Hamza-Labs-Core/Jo3ba/releases):

| System | File |
|---|---|
| Windows x64 | the Windows x64 `.zip` |
| Linux x64 | the Linux x64 `.tar.gz` |
| macOS, Apple Silicon | the macOS arm64 `.tar.gz` |

`SHA256SUMS.txt` holds the checksum of each file. There's no installer: each archive contains one self-contained program (no .NET install needed). Unpack it into a folder you can write to and run the program in it (the `.exe` file on Windows).

- **Windows:** `Jo3ba.exe` is signed (publisher "Open Source Developer Mahmoud Darwish"). SmartScreen may still warn while the certificate is new; choose *More info → Run anyway*.
- **macOS:** the build isn't signed. If macOS blocks it, run `xattr -dr com.apple.quarantine <folder>` once.
- **Linux:** make the program file executable with `chmod +x`. The player uses the system's VLC libraries, so install VLC (for example `libvlc` and `vlc-plugin-base` on Debian/Ubuntu).

You also need:

- **yt-dlp.** Install it so `yt-dlp` is on your PATH, or set its path in Settings → Tools & updates. The app can update it from the same page.
- **FFmpeg.** Needed to merge video and audio, embed subtitles and convert formats. On Windows and Linux, Settings → Tools & updates can install it. On macOS, install it yourself (for example `brew install ffmpeg`).
- **Node.js** (recommended). Newer yt-dlp versions use it to read YouTube pages.

**Updates.** The app checks GitHub Releases at startup. Choose whether to include beta releases in Settings → Tools & updates. An update is downloaded, checked against `SHA256SUMS.txt`, and installed when you click *Restart & Update*. If installing fails, the previous version is put back.

## First run

1. A welcome screen offers two things: open the download settings to pick your download folder and quality, or import a Tartube library.
2. **Importing from Tartube:** pick your `tartube.db` (the wizard looks in Tartube's usual data folders). The import brings over channels, playlists, videos, folders, marks (favourite, bookmark, watch later, archive, new) and each channel's download folder, and it sets your download folder to Tartube's. Reading `tartube.db` needs Python 3 on your PATH. You can import again later with the **Import from Tartube** button at the top of the window.
3. Add a download with **Add Download** (Ctrl+N), drop a link on the window, or subscribe to a channel in Subscriptions.

The [user guide](docs/user-guide.md) covers the rest.

## Where your data lives

| What | Where |
|---|---|
| Library database, thumbnails, logs and backups | The app's data folder, `Jo3ba` in your local app data folder: `%LOCALAPPDATA%\Jo3ba` on Windows, usually `~/.local/share/Jo3ba` on Linux. Settings → Library & storage → **Data folder** → *Open Folder* shows it. |
| Settings (`settings.json`) | The `Jo3ba` folder in your user settings folder: `%APPDATA%\Jo3ba` on Windows, `~/.config/Jo3ba` on Linux and macOS. |
| Downloads | `Jo3ba` in your Videos folder (Movies on macOS) unless you change it. Settings → Downloads → **Download folder** → *Open* shows it. |

Versions up to 0.3.50-beta used folders named `Make-It-Offline`. At start-up, a newer version renames them to `Jo3ba`
(both or neither, nothing copied or rewritten). Your download folder stays where it is. See
[Your data moves to the Jo3ba folder](docs/user-guide.md#your-data-moves-to-the-jo3ba-folder).

The `logs` folder in the data folder holds two daily logs:

- `app-YYYYMMDD.log`: steps, timings and errors, with URLs, titles, names and paths hidden. Share this one when you report a problem.
- `jo3ba-YYYYMMDD.log`: the full log, including downloads and yt-dlp output. It contains your URLs, titles and paths.

**View Logs** in the app menu opens the folder. Error messages have *Copy log*, which copies the end of the shareable `app-*.log`; right-click it to copy the full log instead. See [docs/LOGGING-GUIDE.md](docs/LOGGING-GUIDE.md).

## Documentation

- [User guide](docs/user-guide.md): using the app, settings, troubleshooting
- [Tartube parity](docs/TARTUBE-PARITY.md): feature-by-feature comparison with Tartube
- [Settings pages](docs/settings.md), [VPN routes](docs/features/vpn-routes.md), [Self-update](docs/features/self-update.md), [Logging](docs/LOGGING-GUIDE.md), [Splunk](docs/splunk.md)
- [`mio` command line](CLI.md): drives the app's windows, used for automated tests
- [Changelog](CHANGELOG.md) and [release notes](docs/releases/)
- [Roadmap](ROADMAP.md)

## Build from source

You need the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0). On Linux, also VLC's libraries for the player.

```bash
git clone https://github.com/Hamza-Labs-Core/Jo3ba.git
cd Jo3ba
dotnet build
dotnet run --project src/MakeItOffline/MakeItOffline.Avalonia.csproj
```

Run the unit tests the way CI does:

```bash
dotnet test tests/MakeItOffline.Tests --filter "Category!=E2E&Category!=RequiresNetwork&FullyQualifiedName!~MakeItOffline.Tests.Performance"
```

The code is an Avalonia 11 app on .NET 9 with MVVM (CommunityToolkit.Mvvm), EF Core with SQLite, yt-dlp through YoutubeDLSharp, and LibVLCSharp for playback. See [CONTRIBUTING.md](CONTRIBUTING.md) for the project layout, tests and release steps.

## Contributing

Bug reports and pull requests are welcome. Please read [CONTRIBUTING.md](CONTRIBUTING.md) first. When reporting a bug, attach the matching `app-*.log`.

## Licence

[MIT](LICENSE). Third-party licences are in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt). Jo3ba isn't affiliated with Tartube, yt-dlp or YouTube. Download only what you have the right to download.
