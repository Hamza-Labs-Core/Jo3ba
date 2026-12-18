# Application self-update

Jo3ba checks GitHub Releases for a newer version, downloads and verifies the archive for the current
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

Releases are built by `.github/workflows/release.yml` for three targets. The updater picks the archive for the
running OS and processor:

| Platform | Archive |
|---|---|
| Windows x64 | `Jo3ba-Windows-x64.zip` |
| Linux x64 | `Jo3ba-Linux-x64.tar.gz` |
| macOS Apple Silicon (arm64) | `Jo3ba-macOS-arm64.tar.gz` |

### Archives with the old name

Versions up to 0.3.50-beta look for `MakeItOffline-<OS>-<arch>` archives with a program named
`MakeItOffline.Avalonia(.exe)` in them. Releases 0.3.51-beta to 0.3.53-beta also had an archive with the old name,
holding the same files plus a copy of the program named `MakeItOffline.Avalonia(.exe)`, so those versions could still
update. Later releases do not, so a version up to 0.3.50-beta must be updated by hand; what follows is how the update
through those archives worked, and the fallbacks below still handle one.

The old updater starts that copy with `--apply-update`. The copy is the new version, so the new `AppUpdateApplier`
does the install (`ProgramRename` in `Services/AppUpdateApplier.cs`): when the staged files hold `Jo3ba(.exe)`, it
installs everything except the old-named copy and starts `Jo3ba(.exe)`. It leaves the old
`MakeItOffline.Avalonia(.exe)` in the install folder: Jo3ba removes it itself once it has written and checked its own
login entry, or Start with the system is off (`StartupRegistrationService.CompleteRename`), so a login entry never
points at a missing program. On the start by the updater it does that in the same session, as soon as the updater
has ended (`UpdateHealth.WaitUntilCommittedAsync`, then `StartupRegistrationService.CompleteRenameAsync`, which tries
again a few times while the old program is in use), so the next login already starts Jo3ba. A restart from the app
leaves `--updated-by` out (`AppRestart.BuildArguments`). The new version renames the data folders at start-up (see "Your data moves to the Jo3ba
folder" in the user guide). While the updater (named `MakeItOffline.Avalonia`) still runs, Jo3ba does not take it for
the old app: the updater passes its process id with `--updated-by`. On Windows the updater runs from the staging
folder inside the old data folder, so that first start keeps the old folders and the next start renames them. If the
update is rolled back to a version from before the rename, the updater renames the data folders back.

The new updater looks for the `Jo3ba-` archive first and takes the `MakeItOffline-` one only when a release has no
other. When the staged files hold only `MakeItOffline.Avalonia(.exe)`, it installs and starts that.

[VERSIONING.md](../../VERSIONING.md#release-archives) has the history of the old names.

On any other platform (for example an Intel Mac) the app can still find a newer version but cannot install it;
it offers the release page instead.

The release job also uploads `SHA256SUMS.txt` with the SHA-256 of every archive.

## Settings

**Settings → Tools & updates → Jo3ba**:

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
- The app reads `https://api.github.com/repos/Hamza-Labs-Core/Jo3ba/releases?per_page=20`. The
  `MAKEITOFFLINE_APP_UPDATE_URL` environment variable replaces this address; the CLI tests use it to serve a fake
  release.
- Drafts are skipped, prereleases are skipped unless **Include beta versions** is on, and tags that are not
  SemVer are skipped. The highest version above the installed one wins.
- If that release has no archive for this platform, or the address is not a trusted GitHub address, the result
  offers the release page instead of an in-app download.

At startup (when the setting is on) the check runs in the background. A newer version shows a
"Jo3ba Update Available" notice with **Download Update**, or **Open Release Page** when it cannot be
installed in the app.

### 2. Download and verify

Progress and messages also go to a terminal session named "Jo3ba update" (Queue → Terminal).

1. A staging folder `updates/staging-<version>-<id>/` is created under the app's local data folder.
2. The expected SHA-256 comes from `SHA256SUMS.txt` in the release, or else from the asset's `digest` field.
3. The archive is streamed to disk with progress and can be cancelled.
4. The file's SHA-256 is compared with the expected one. A mismatch stops the update and deletes the staging
   folder.
5. `UpdateArchiveExtractor` extracts it into `extracted/`. Entries that would land outside the folder, and links,
   are refused. On Linux and macOS, file modes are kept and the main program is made executable.
6. The program (`Jo3ba.exe` on Windows, `Jo3ba` elsewhere) must exist in the extracted files. An archive from
   before the rename holds `MakeItOffline.Avalonia(.exe)` instead, which is then used.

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
5. On any error it deletes the new files, restores the backups, writes a failure result and starts the previous
   version.
6. Starts the new program with `--updated-by <its process id>` (unless `--no-relaunch`) and waits until the program
   says that its window is up (`Services/UpdateHealth.cs`: the app creates a named lock the updater looks for). If
   the program ends first (a crash, or exit code 3 when it may not start), that is an error as in step 5. A program
   still starting after 3 minutes counts as started, and the log says so.
7. Writes `update-result.json` (success) only then.

### 4. After the restart

At startup the app reads and deletes `update-result.json` and removes old staging folders. Success shows
"Jo3ba Updated"; failure shows "App Update Failed" with **View update logs**.

## Files

Everything lives under the local data folder (`%LOCALAPPDATA%\Jo3ba` on Windows, or under
`MAKEITOFFLINE_DATA_ROOT` when that variable is set):

```text
Jo3ba/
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
