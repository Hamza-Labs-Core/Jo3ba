# Roadmap

Where Jo3ba is and what comes next. Updated for **0.3.51-beta**. The release history is in [CHANGELOG.md](CHANGELOG.md).

## Where things stand

The desktop app for Windows, Linux and macOS (Apple Silicon) is in beta. The original plan's phases 1–3 have shipped: download queue and profiles, subscriptions with checks, schedules and rules, the library with search, folders, tags and collections, Tartube import, the built-in player, backups, tray and notifications, and in-app updates.

[docs/TARTUBE-PARITY.md](docs/TARTUBE-PARITY.md) is the detailed status, checked against Tartube's source code. Of 154 Tartube features, 93 are done, 31 partial and 30 missing.

## Next: close the gaps Tartube users notice

Taken from the parity report, in order:

1. Settings for more yt-dlp options: playlist range and order, waits between downloads, geo-restriction bypass, user agent, file-name rules.
2. Quit the app when downloads or a scheduled download finish.
3. Cut clips and remove slices from a video already downloaded, with a Video Clips folder.
4. Add a Temporary folder emptied at shutdown.
5. Show downloaded comments and video timestamps.
6. Add a channel's playlists from the channel.
7. Pick a format, and list subtitles, before downloading.
8. Download the ticked channels ("Download Selected").
9. Other limits at set hours: a second speed, another number of downloads, chosen days.
10. Restart stalled downloads on any connection, not only on a VPN route.

## Goals

- **Responsive:** never block the window on disk, network or database work. Freezes longer than 3 seconds are logged.
- **Large libraries:** stay usable with 100,000 videos. `tests/MakeItOffline.Tests/Performance` holds the checks.
- **Fast start:** start in under 2 seconds. `tests/MakeItOffline.UI.Tests/Performance/StartupPerformanceTests.cs` checks this.
- **Safe with your files:** never delete or overwrite media without asking, and keep backups of the library database.

## Later

These ideas were in the original plan and haven't been started: a web interface, mobile apps, syncing a library between devices, and plugins. None of them is being worked on now.
