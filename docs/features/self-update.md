# Application self-update

Make-It-Offline checks GitHub Releases for a newer version, downloads and verifies the archive for the current
platform, and replaces its own files with a separate updater process that can roll back.

The code:

| Part | File |
|---|---|
| Check, download, verify, extract, start the updater | `src/MakeItOffline/Services/AppUpdateService.cs` (`IAppUpdateService`) |
| Version parsing and comparison (SemVer 2.0) | `src/MakeItOffline/Models/SemanticVersion.cs` |
| Safe `.zip` / `.tar.gz` extraction | `src/MakeItOffline/Services/UpdateArchiveExtractor.cs` |
| File replacement, rollback, relaunch | `src/MakeItOffline/Services/AppUpdateApplier.cs` |
| Startup check and result notice | `src/MakeItOffline/Services/InitializationService.cs` |
| Settings buttons and status | `ViewModels/MainWindowViewModel.cs`, `Views/Settings/Sections/ToolsSection.axaml` |
| Settings | `src/MakeItOffline/Models/UpdateSettings.cs` |

## Platforms

Releases are built by `.github/workflows/release.yml` for three targets. Each has one archive, and the updater
picks the one for the running OS and processor:

| Platform | Archive |
|---|---|
| Windows x64 | `MakeItOffline-Windows-x64.zip` |
| Linux x64 | `MakeItOffline-Linux-x64.tar.gz` |
| macOS Apple Silicon (arm64) | `MakeItOffline-macOS-arm64.tar.gz` |

On any other platform (for example an Intel Mac) the app can still find a newer version but cannot install it;
it offers the release page instead.

The release job also uploads `SHA256SUMS.txt` with the SHA-256 of every archive.

## Settings

**Settings → Tools & updates → Make-It-Offline**:

- **Version** shows the running version and the update status, with **Check for App Updates**, **Download Update**
  (when a newer version can be installed) and **Restart & Update** (when one is downloaded and verified). A progress
  bar shows the download.
- **Check for a new version when the app starts** (`UpdateSettings.CheckForAppUpdatesOnStartup`, default on).
- **Include beta versions** (`UpdateSettings.IncludePrereleases`, default on).

`UpdateSettings` also stores `LastAppUpdateCheck`, `LatestAppVersion` and `SkippedAppVersion`; the startup check
does not show a notice for the skipped version.

## Flow

### 1. Check

- The installed version comes from the assembly's informational version without the `+build` part.
- The app reads `https://api.github.com/repos/Hamza-Labs-Core/Make-It-Offline/releases?per_page=20`. The
  `MAKEITOFFLINE_APP_UPDATE_URL` environment variable replaces this address; the CLI tests use it to serve a fake
  release.
- Drafts are skipped, prereleases are skipped unless **Include beta versions** is on, and tags that are not
  SemVer are skipped. The highest version above the installed one wins.
- If that release has no archive for this platform, or the address is not a trusted GitHub address, the result
  offers the release page instead of an in-app download.

At startup (when the setting is on) the check runs in the background. A newer version shows a
"Make-It-Offline Update Available" notice with **Download Update**, or **Open Release Page** when it cannot be
installed in the app.

### 2. Download and verify

Progress and messages also go to a terminal session named "Make-It-Offline update" (Queue → Terminal).

1. A staging folder `updates/staging-<version>-<id>/` is created under the app's local data folder.
2. The expected SHA-256 comes from `SHA256SUMS.txt` in the release, or else from the asset's `digest` field.
3. The archive is streamed to disk with progress and can be cancelled.
4. The file's SHA-256 is compared with the expected one. A mismatch stops the update and deletes the staging
   folder.
5. `UpdateArchiveExtractor` extracts it into `extracted/`. Entries that would land outside the folder, and links,
   are refused. On Linux and macOS, file modes are kept and the main program is made executable.
6. The program (`MakeItOffline.Avalonia.exe` on Windows, `MakeItOffline.Avalonia` elsewhere) must exist in the
   extracted files.

When this succeeds, an "Update Ready" notice and the Settings page offer **Restart & Update**. On failure an
"App update failed" notice offers **View update output**, which opens the terminal session.

### 3. Install

**Restart & Update** first checks that the install folder can be written to, by creating and deleting a
`.mio-update-probe-<id>` file. If it cannot (for example a read-only system folder), it shows the reason and asks
you to download the release yourself.

It then starts the staged program with `--apply-update` and closes the app. `Program.cs` handles this mode before
it sets up logging or the UI:

```text
<staged program> --apply-update --pid <app pid> --source <extracted folder> --target <install folder>
  --exe <program name> --version <new version> --from-version <old version>
  --result-file <updates/update-result.json> --log <logs/updater.log> [--no-relaunch]
```

`AppUpdateApplier`:

1. Writes every step to `logs/updater.log`.
2. Waits up to 30 seconds for the app to exit. If it does not, it writes a failure result and changes nothing.
3. For each file in the new version, copies the existing file to `backup/` in the staging folder (or notes that
   the file is new), then replaces it. Each file is written to a temporary file next to it and moved over the
   old one, so the old program file is never changed in place. Busy files are retried.
4. On Windows, if Windows still refuses to overwrite the main program, it replaces it with `File.Replace`, which
   renames the old file on the same drive first.
5. On any error it deletes the new files, restores the backups and writes a failure result.
6. Writes `update-result.json` and starts the program again (unless `--no-relaunch`).

### 4. After the restart

At startup the app reads and deletes `update-result.json` and removes old staging folders. Success shows
"Make-It-Offline Updated"; failure shows "App Update Failed" with **View update logs**.

## Files

Everything lives under the local data folder (`%LOCALAPPDATA%\Make-It-Offline` on Windows, or under
`MAKEITOFFLINE_DATA_ROOT` when that variable is set):

```text
Make-It-Offline/
├── logs/
│   └── updater.log                 # what the updater did after the app closed
└── updates/
    ├── update-result.json          # result for the next start; deleted when read
    └── staging-<version>-<id>/
        ├── <archive>.zip|.tar.gz
        ├── extracted/
        └── backup/
```

## Logging

The update steps log structured events named in `Logging/LogEvents.cs`: `AppUpdateCheckStarted`,
`AppUpdateCheckCompleted`, `AppUpdateCheckFailed`, `AppUpdateDownloadStarted`, `AppUpdateDownloadCompleted`,
`AppUpdateDownloadFailed`, `AppUpdateVerified`, `AppUpdateVerificationFailed`, `AppUpdateStaged`,
`AppUpdateApplyStarted`, `AppUpdateApplySucceeded`, `AppUpdateApplyFailed` and `AppUpdateRolledBack`. They go to the
normal log files (see [LOGGING-GUIDE.md](../LOGGING-GUIDE.md)); the updater's own steps are in `updater.log`.

## Tests

- `tests/MakeItOffline.Tests/Models/SemanticVersionTests.cs`
- `tests/MakeItOffline.Tests/Services/UpdateArchiveExtractorTests.cs`
- `tests/MakeItOffline.Tests/Services/AppUpdateServiceTests.cs`
- `tests/MakeItOffline.Tests/Services/AppUpdateApplierTests.cs`
- `tests/MakeItOffline.Cli.Tests/AppUpdateTests.cs` runs the app against a local server set through
  `MAKEITOFFLINE_APP_UPDATE_URL`.

Not covered: delta updates (the full archive is always downloaded), updating installs managed by a package
manager, and forced updates.
