# Contributing to Jo3ba

Thanks for helping. This page covers reporting problems, setting up the code, the rules the code follows, testing, and how a release is made.

## Reporting a bug or asking for a feature

- Search the [existing issues](https://github.com/Hamza-Labs-Core/Jo3ba/issues) first.
- For a bug, give the app version (Settings → Tools & updates, or About), your OS, the steps that cause it, and what you expected. Attach the matching `app-YYYYMMDD.log` from the `logs` folder (**View Logs** in the app menu). That log hides URLs, titles, names and paths. Don't attach `makeitoffline-*.log` unless asked: it contains them.
- For a feature, say whether Tartube has it and how you use it there. [docs/TARTUBE-PARITY.md](docs/TARTUBE-PARITY.md) lists the known gaps.

## Setting up

You need the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0), plus yt-dlp and FFmpeg on your PATH to try real downloads. On Linux, the player needs VLC's libraries (`libvlc-dev` and `vlc-plugin-base` on Debian/Ubuntu).

```bash
dotnet restore
dotnet build
dotnet run --project src/MakeItOffline/MakeItOffline.Avalonia.csproj
```

To keep a development copy away from your real library, set `MAKEITOFFLINE_DATA_ROOT` to an empty folder before starting the app. Settings, database and logs then go under that folder.

## Project layout

```
src/MakeItOffline/            The app (Avalonia 11, .NET 9, MVVM with CommunityToolkit.Mvvm)
  Models/                     Settings and data classes (Models/Data = EF Core entities)
  Data/                       DbContext, repositories, schema and library repairs
  Migrations/                 EF Core migrations (SQLite)
  Services/                   Downloads, queue, subscriptions, import, player, updates, VPN, logging
  ViewModels/  Views/         Screens and dialogs (Views/Settings for the nine settings pages)
  Localization/               Interface text catalogs, one JSON file for each language; a new one is also listed in LocalizationService
  Themes/                     The seven colour themes
src/MakeItOffline.Cli/        `mio`, which drives the app's windows (see CLI.md)
tests/MakeItOffline.Tests/    Unit tests (xUnit, FluentAssertions, Moq)
tests/MakeItOffline.UI.Tests/ Headless Avalonia view and view-model tests
tests/MakeItOffline.Cli.Tests/ Tests that run the real app through `mio`
tests/FakeYtDlp/              A stand-in yt-dlp for tests
tests/playback/               Release-build playback check
tools/convert_tartube_db.py   Reads tartube.db for the Tartube import (shipped with the app)
site/                         The website (GitHub Pages): index.html and its Arabic copy ar/index.html; change both
docs/                         User and developer docs; docs/releases holds release notes
.github/                      CI workflows, issue forms, and copilot-instructions.md
```

## Rules for code

These come from [CLAUDE.md](CLAUDE.md), which has the full list.

- **Tests first.** Write a failing test, make it pass, then tidy up. New code needs tests.
- **Log what happens.** Use structured logging at the right level, and log calls to yt-dlp, FFmpeg and the database. Personal details (URLs, titles, paths) go only in the full log, never in `app-*.log`. See [docs/LOGGING-GUIDE.md](docs/LOGGING-GUIDE.md).
- **No TODO comments** in merged code. Finish the work, or open an issue.
- **Keep the UI thread free.** Disk, network and database work runs off the UI thread.
- **Format the code** with `dotnet format`. CI fails on unformatted code.
- **New settings:** [docs/settings.md](docs/settings.md) says which settings page they belong on.

## Tests

```bash
# Unit tests, as CI runs them
dotnet test tests/MakeItOffline.Tests --filter "Category!=E2E&Category!=RequiresNetwork&FullyQualifiedName!~MakeItOffline.Tests.Performance"

# Headless UI view-model tests, as CI runs them
dotnet test tests/MakeItOffline.UI.Tests --filter "FullyQualifiedName~MakeItOffline.UI.Tests.ViewModels|FullyQualifiedName~MakeItOffline.UI.Tests.Helpers"

# Formatting check
dotnet format --verify-no-changes --no-restore
```

`tests/MakeItOffline.UI.Tests/README.md` explains the UI tests and snapshot baselines. The CLI tests start the real app and need a desktop session.

### Waiting and timing in tests

Tests run in parallel on busy machines, so none of them may depend on how fast the machine is:

- Don't sleep a fixed time before an assertion. Await the real signal: the task, a `TaskCompletionSource`, `QueueLoaded`, or `TestWait.ForIdleAsync(libraryViewModel)` for the library's loads and typed searches. Otherwise poll with `TestWait.UntilAsync`, which allows 30 s and returns as soon as the condition holds.
- Time the code measures comes from an injected clock: `ManualClock` stands in for `TimeProvider` (for example `DownloadService.Time`). `InlineSynchronizationContext` makes `Progress<T>` handle reports in order, before `Report` returns.
- Disks come from a fake `IDriveInfoProvider`, or from `SystemDriveInfoProvider`'s test constructor, never from the machine's real free space.
- A view model loads in the background. Wait for it to finish before seeding an in-memory SQLite connection it shares (`IAsyncLifetime.InitializeAsync`): one connection is not safe across two threads.
- `SqliteConnection.ClearAllPools()` closes the pooled connections of every test running at the time. A class that calls it, directly or through `DatabaseProfileService`, carries `[Collection(SqlitePoolCollection.Name)]` and runs alone after the parallel tests.
- Time limits are performance tests. They go in the `MakeItOffline.Tests.Performance` namespace, which CI does not run. A fixed wait is fine only to check that something does *not* happen.

## Continuous integration

| Workflow | Runs on | What it does |
|---|---|---|
| `pr.yml` | Pull requests to `main` | Format check, Release build, unit tests and UI view-model tests with coverage (`check`); the `mio` CLI suite on Linux (`mio`); title bar and tray tests with real input on Windows (`windows-title-bar`) |
| `build.yml` | Pushes to `main` | Release build and unit tests |
| `release.yml` | `v*` tags | Self-contained single-file builds for Windows x64, Linux x64 and macOS arm64, a start-up check of each build with `mio`, a playback check on Windows and macOS, signing of `Jo3ba.exe` (see Signing), `SHA256SUMS.txt`, and a GitHub Release |

## Pull requests

1. Branch from `main`.
2. Keep each pull request to one complete change. Don't leave stub methods or half-wired features.
3. Make sure the build, unit tests and `dotnet format` pass locally. CI runs the rest.
4. Update the docs the change affects: the user guide, the settings page list, and the parity report when a Tartube feature changes status.
5. Describe what changed and how you tested it.

## Making a release

1. Set the version: `./scripts/bump-version.sh 0.3.50-beta` (or `scripts/bump-version.ps1`). See [scripts/README.md](scripts/README.md) for what it changes. Also set the version in `src/MakeItOffline.Cli/MakeItOffline.Cli.csproj` by hand.
2. Write the `CHANGELOG.md` section for the version.
3. Add the release notes as `docs/releases/v<version>.md`. The release workflow uses this file as the release text, and the release fails without it.
4. Merge to `main`, then tag `v<version>` and push the tag.
5. Check that the release has the three `Jo3ba-*` archives and that `SHA256SUMS.txt` lists them (`sha256sum -c SHA256SUMS.txt`).

### Signing

The Windows build signs `Jo3ba.exe` with Certum's open-source code signing certificate (cloud, SimplySign), before the archive and the checksums are made. It uses two secrets of the Hamza-Labs-Core organisation: `CERTUM_USERNAME` (the SimplySign login) and `CERTUM_TOTP_SECRET` (the base32 seed of the SimplySign phone code, the `secret=` part of the QR from **Regain access** in the Certum portal). Without them the signing steps are skipped and the build is unsigned. The certificate is for open-source software only and expires on 2027-12-19; signatures are timestamped, so signed releases stay valid after that. To check a build on Windows: `Get-AuthenticodeSignature Jo3ba.exe` shows `Valid` and the signer "Open Source Developer Mahmoud Darwish". The macOS build is not signed.

[VERSIONING.md](VERSIONING.md) describes the version numbers.

## Licence

By contributing you agree that your contribution is released under the [MIT licence](LICENSE).
