# Roadmap

Where Jo3ba is and what comes next. Updated for **1.0.0-beta.2**. The release history is in [CHANGELOG.md](CHANGELOG.md).

## Where things stand

The desktop app for Windows, Linux and macOS (Apple Silicon) is in beta. The original plan's phases 1–3 have shipped: download queue and profiles, subscriptions with checks, schedules and rules, the library with search, folders, tags and collections, Tartube import, the built-in player, backups, tray and notifications, and in-app updates.

[docs/TARTUBE-PARITY.md](docs/TARTUBE-PARITY.md) is the detailed status, checked against Tartube's source code. Of 154 Tartube features, all 154 are done; none is partial or missing.

## Next: keep up with Tartube

Every Tartube feature in the parity report is done. What comes next:

1. Check new Tartube releases for features Jo3ba lacks, and add them to the parity report.

## Goals

- **Responsive:** never block the window on disk, network or database work. Freezes longer than 3 seconds are logged.
- **Large libraries:** stay usable with 100,000 videos. `tests/MakeItOffline.Tests/Performance` holds the checks.
- **Fast start:** start in under 2 seconds. `tests/MakeItOffline.UI.Tests/Performance/StartupPerformanceTests.cs` checks this.
- **Safe with your files:** never delete or overwrite media without asking, and keep backups of the library database.

## Later

These ideas were in the original plan and haven't been started: a web interface, mobile apps, syncing a library between devices, and plugins. None of them is being worked on now.
