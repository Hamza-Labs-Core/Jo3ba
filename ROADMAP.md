# Roadmap

Where Jo3ba is and what comes next. Updated for **0.3.50-beta**. The release history is in [CHANGELOG.md](CHANGELOG.md).

## Where things stand

The desktop app for Windows, Linux and macOS (Apple Silicon) is in beta. The original plan's phases 1–3 have shipped: download queue and profiles, subscriptions with checks, schedules and rules, the library with search, folders, tags and collections, Tartube import, the built-in player, backups, tray and notifications, and in-app updates.

[docs/TARTUBE-PARITY.md](docs/TARTUBE-PARITY.md) is the detailed status, checked against Tartube's source code. Of 154 Tartube features, 85 are done, 32 partial and 37 missing.

## Next: close the gaps Tartube users notice

Taken from the parity report, in order:

1. Delete a video's file when removing it from the library, with a confirmation (PR #178).
2. Per-channel "don't check" and "don't download" switches (PR #180).
3. Rename channels, playlists and folders, and give them nicknames.
4. Network options (timeout, retries, source address, IPv4/IPv6) and a proxy list.
5. Split videos by chapter, cut clips and remove slices, while downloading and afterwards.
6. Quit the app when downloads or a scheduled download finish.
7. Add the Livestreams (PR #177), Video Clips and Temporary folders.
8. Export channels, playlists and folders on their own (PR #181).
9. Settings for more yt-dlp options: playlist range and order, waits between downloads, geo-restriction bypass, user agent, file-name rules.
10. Show downloaded comments and video timestamps.
11. Translate the rest of the interface.

## Goals

- **Responsive:** never block the window on disk, network or database work. Freezes longer than 3 seconds are logged.
- **Large libraries:** stay usable with 100,000 videos. `tests/MakeItOffline.Tests/Performance` holds the checks.
- **Fast start:** start in under 2 seconds. `tests/MakeItOffline.UI.Tests/Performance/StartupPerformanceTests.cs` checks this.
- **Safe with your files:** never delete or overwrite media without asking, and keep backups of the library database.

## Later

These ideas were in the original plan and haven't been started: a web interface, mobile apps, syncing a library between devices, and plugins. None of them is being worked on now.
