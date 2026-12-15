# Roadmap

Where Make-It-Offline is and what comes next. Updated for **0.3.49-beta**. The release history is in [CHANGELOG.md](CHANGELOG.md).

## Where things stand

The desktop app for Windows, Linux and macOS (Apple Silicon) is in beta. The original plan's phases 1–3 have shipped: download queue and profiles, subscriptions with checks, schedules and rules, the library with search, folders, tags and collections, Tartube import, the built-in player, backups, tray and notifications, and in-app updates.

[docs/TARTUBE-PARITY.md](docs/TARTUBE-PARITY.md) is the detailed status. Of 143 Tartube features checked, 98 are done, 26 partial and 19 missing.

## Next: close the gaps Tartube users notice

Taken from the parity report, in order:

1. Confirm and fix importing `tartube.db` directly (the converter writes a folder; the import expects a file).
2. Delete a video's file when removing it from the library, with a confirmation.
3. Per-channel "don't check" and "don't download" switches.
4. Apply a new check interval without a restart, and allow background checks to be turned off.
5. Rename channels, playlists and videos.
6. Choose an external player.
7. Network options (timeout, retries, source address, IPv4/IPv6) and a proxy list.
8. Split videos by chapter, and remove chapters.
9. Shut down or quit when downloads or a scheduled run finish.
10. Open the Archived and Livestreams views. Add a Temporary folder.
11. Export subscriptions (OPML, URL list) and settings.
12. Translate the rest of the interface.

## Goals

- **Responsive:** never block the window on disk, network or database work. Freezes longer than 3 seconds are logged.
- **Large libraries:** stay usable with 100,000 videos. `tests/MakeItOffline.Tests/Performance` holds the checks.
- **Fast start:** start in under 2 seconds. `tests/MakeItOffline.UI.Tests/Performance/StartupPerformanceTests.cs` checks this.
- **Safe with your files:** never delete or overwrite media without asking, and keep backups of the library database.

## Later

These ideas were in the original plan and haven't been started: a web interface, mobile apps, syncing a library between devices, and plugins. None of them is being worked on now.
