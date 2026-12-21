# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project Overview

**Jo3ba** is a modern replacement for [Tartube](https://github.com/axcore/tartube) - a video downloading and management application built on yt-dlp. It is a working desktop app in public beta.

Use "Jo3ba" in all user-facing text, docs and links, and do not mention any earlier product name. The GitHub repository is `Hamza-Labs-Core/Jo3ba`. On-disk names are Jo3ba: the data folders (`<LocalAppData>/Jo3ba`, `<AppData>/Jo3ba`, see `AppPaths`), the default download folder (`Videos/Jo3ba`), the program (`Jo3ba(.exe)`, the `AssemblyName`; `avares://Jo3ba/...`), release archives (`Jo3ba-<OS>-<arch>`), the full log (`jo3ba-*.log`), a new database (`jo3ba.db`), backups (`jo3ba-*.db`) and the startup entries. At start-up, before logging, `Services/DataFolderRename.cs` renames the old `Make-It-Offline` data folders to `Jo3ba`, all or nothing (rename only, never a copy; renamed back when one fails), only on an ordinary start (never while an update can be rolled back, `UpdateHealth.UpdatePending`; never while another Jo3ba runs), and `AppPaths.Layout` holds one decision for the whole install. Files are never rewritten for the rename: stored paths that name an old data folder are mapped when read with `AppPaths.MapLegacy` (EF value converters in `MakeItOfflineDbContext`, `AppSettings.MapLegacyPaths`, `DatabaseProfileService`). Converters do not map query parameters, and SQL compares stored text as it is (other casing or slashes on Windows): never compare a path column with a path in SQL; narrow the rows with a cheap filter (ID, or `AppPaths.FileNameLikePattern`) and compare the loaded, mapped paths in memory with `AppPaths.SameStoredPath`. Every path-valued setting and column must be mapped. An import or backup must write into `AppPaths.RoamingDataFolder`/`LocalDataFolder`, never a folder named `Make-It-Offline`. The older `MakeItOffline` folder (FFmpeg, download archive) is not moved, and an existing `makeitoffline.db` keeps its name. Jo3ba moves the login entry and removes `MakeItOffline.Avalonia(.exe)` itself once the entry is checked: on a start by the updater, in that same session as soon as the updater has finished (`UpdateHealth.WaitUntilCommittedAsync`, `StartupRegistrationService.CompleteRenameAsync`, retried in the session while the file is in use); the data folders still wait for the next start (`StartupRegistrationService.CompleteRename`; compare program names with `AppUpdateService.IsLegacyExecutable`, never `GetFileNameWithoutExtension`), and the updater counts an update as done only when the new app reports that it started (`UpdateHealth`). Releases up to 0.3.53-beta also published `MakeItOffline-<OS>-<arch>` archives for the 0.3.50-beta updater; later releases do not (see VERSIONING.md, "Release archives"). These keep the old spelling on purpose: namespaces and project names (code only, `RootNamespace` stays `MakeItOffline.Avalonia` because it names the embedded interface text), the `MAKEITOFFLINE_*` variables, the automation pipe, secret-store service names and the DPAPI/AES associated-data strings (they unlock stored passwords), and the Proton WireGuard device name (`Make-It-Offline`). Brand sources and render scripts are in `src/MakeItOffline/Assets/Brand`, `design/brand` and `scripts/brand`.

### Current Status
- **Version**: 1.0.0-beta.11 (see `CHANGELOG.md`; releases are tagged `v<version>` and published by `.github/workflows/release.yml`)
- **Platforms**: Windows x64, Linux x64, macOS Apple Silicon (self-contained single-file builds on GitHub Releases, with in-app updates)
- **Technology Stack**: Avalonia + C# .NET 9
- **Shipped**: download queue and profiles, subscriptions (checks, auto-download, schedules, rules, livestreams), library (FTS5 search, filters, folders, tags, collections, system views, timestamps, clips and slices of downloaded videos), Tartube import, built-in LibVLC player, VPN routes, backups and several databases, tray and notifications, localization, self-update
- **Tartube parity**: 149 of 155 features done, 6 partial, 0 missing, checked against Tartube's source and menus; a feature counts as done only when it works everywhere Tartube has it; see `docs/TARTUBE-PARITY.md` for the list and the top gaps
- **Tests**: about 3,200 unit tests in `tests/MakeItOffline.Tests`, plus headless UI tests and CLI tests that drive the real app

## Project Goals

1. **Performance**: fast startup and low memory use (targets: <2s startup, <200MB idle)
2. **Modern UI**: Clean, intuitive interface with dark mode
3. **Cross-Platform**: Desktop (Windows/macOS/Linux). Mobile apps and a web interface are later ideas, not started
4. **Feature Parity**: Implement all essential Tartube features (tracked in `docs/TARTUBE-PARITY.md`)
5. **Cloud Sync**: Multi-device library synchronization (later idea, not started)

## Architecture

### Technology Stack (Chosen)

**Avalonia + C# .NET 9** - Cross-platform XAML UI framework

**Rationale:**
- Native performance with cross-platform support (Windows, macOS, Linux)
- Modern MVVM architecture with strong typing
- Excellent tooling and IDE support
- Rich ecosystem (.NET libraries, NuGet packages)
- Easy yt-dlp and FFmpeg integration via wrappers

**Core Libraries:**
- **UI**: Avalonia 11.3.7 (XAML-based)
- **MVVM**: CommunityToolkit.Mvvm 8.2.1
- **Download Engine**: YoutubeDLSharp 1.1.2 (yt-dlp wrapper)
- **Media Processing**: FFMpegCore 5.2.0
- **Database**: Entity Framework Core 9.0.9 + SQLite (with an FTS5 search index)
- **Playback**: LibVLCSharp 3.10.2
- **Logging**: Serilog (file sinks and optional Splunk)
- **JSON**: System.Text.Json (for settings)

### Core Components (Implemented)

- **Download Engine**: Wrapper around yt-dlp for video downloading
- **Database**: SQLite for metadata and library management
- **Media Processing**: FFmpeg integration for format conversion
- **Queue System**: Manage download priorities and concurrent operations
- **Library Manager**: Organize channels, playlists, and individual videos

## Development Status

The original Phases 1-3 (foundation, essential features, advanced features) have shipped. `ROADMAP.md` lists what comes next, taken from the gaps in `docs/TARTUBE-PARITY.md`. Phase 4 ideas (mobile apps, cloud sync, web interface) are not started.

## Key Design Principles

1. **Performance First**: Every feature should be optimized for speed and low resource usage
2. **Modular Architecture**: Keep components loosely coupled for extensibility
3. **User-Centered Design**: Prioritize ease of use over feature complexity
4. **Test Coverage**: Maintain 80%+ test coverage for all new code
5. **Progressive Disclosure**: Hide advanced features to avoid overwhelming new users

## Important Files and Documentation

- **README.md**: What the app is, install, first run, data and log locations, build from source
- **docs/TARTUBE-PARITY.md**: Feature-by-feature comparison with Tartube (Done / Partial / Missing) and the top gaps
- **ROADMAP.md**: Current status and what comes next
- **CHANGELOG.md**: What shipped in each version; `docs/releases/<tag>.md` holds release notes (read by the release workflow)
- **CONTRIBUTING.md**: Setup, project layout, tests, CI and the release steps
- **VERSIONING.md**: Version numbers and where they live
- **docs/user-guide.md**: End-user guide, including troubleshooting
- **docs/settings.md**: Which settings page each setting belongs on
- **docs/LOGGING-GUIDE.md**: The two logs (`app-*.log` with personal details hidden, `jo3ba-*.log` full)
- **CLI.md**: The `mio` command line that drives the app's windows
- **.github/copilot-instructions.md**: Instructions for GitHub Copilot

## Development Workflow

When implementing features:

1. **Research first**: Before writing any code, research and understand the problem thoroughly
   - Review existing documentation (ROADMAP.md, docs/TARTUBE-PARITY.md, docs/user-guide.md)
   - Study how Tartube or similar tools implement the feature
   - Understand edge cases and potential pitfalls
   - Check for existing libraries or solutions

2. **Reference the roadmap**: Check ROADMAP.md for what comes next

3. **Review feature analysis**: Consult docs/TARTUBE-PARITY.md for how the feature compares with Tartube, and update its row when the status changes

4. **Check priorities**: Verify against the top gaps in docs/TARTUBE-PARITY.md to ensure alignment with user needs

5. **Follow architecture guidelines**: Maintain modularity and testability

6. **Write tests first (TDD)**: Test-Driven Development approach
   - Write failing tests that define the expected behavior
   - Implement code to make tests pass
   - Refactor while keeping tests green
   - Maintain 80%+ code coverage

7. **Document decisions**: Update relevant .md files when making architectural choices

## Development Best Practices

### Test-Driven Development (TDD)
- **Always write tests first** before implementing functionality
- Red → Green → Refactor cycle:
  1. Write a failing test (Red)
  2. Write minimal code to pass the test (Green)
  3. Refactor and optimize (while keeping tests green)
- Tests serve as documentation and prevent regressions
- Aim for 80%+ test coverage on all new code

### Comprehensive Logging
- **Log everything** to enable effective debugging and create a feedback loop
- Use structured logging with appropriate levels:
  - `DEBUG`: Detailed diagnostic information
  - `INFO`: General informational messages (downloads, operations)
  - `WARN`: Warning messages (non-critical issues)
  - `ERROR`: Error messages with stack traces
- Include context in logs (user actions, system state, input parameters)
- Log entry and exit points of critical functions
- Log all external API calls (yt-dlp, FFmpeg, database operations)

### Debugging Workflow
When encountering issues:

1. **Check logs first** - Review application logs for error messages and stack traces
2. **Run tests** - Execute test suite to identify broken functionality
3. **Reproduce the issue** - Create a minimal reproduction case
4. **Add logging** - Insert additional debug logs if needed
5. **Fix and verify** - Implement fix and ensure tests pass
6. **Add regression test** - Write test to prevent future occurrences

### No TODO Comments Policy

**❌ TODO comments are FORBIDDEN in this codebase.**

- **Never commit code with TODO comments** - They create technical debt and incomplete features
- **Complete all functionality before committing** - If a feature is too large, break it into smaller, complete pieces
- **Use issue tracking instead** - Create GitHub issues for future work, not inline TODOs
- **Exception**: TODOs are allowed ONLY during active development on a feature branch, but must be resolved before PR merge

**If you encounter a TODO in existing code:**
1. Implement the functionality immediately
2. If too complex, remove the TODO and create a GitHub issue with context
3. Never leave TODOs in merged code

### Definition of Done

Before marking any task as complete:

1. ✅ **All tests pass** - Run the full test suite
2. ✅ **Build succeeds** - Ensure the project builds without errors
3. ✅ **Code is tested** - New code has adequate test coverage (80%+)
4. ✅ **Logging is in place** - Appropriate log statements added
5. ✅ **Documentation updated** - README, comments, and relevant .md files updated
6. ✅ **No warnings** - Code compiles/runs without warnings
7. ✅ **Manually verified** - Feature works as expected in the running application
8. ✅ **No TODO comments** - All TODOs implemented or converted to GitHub issues

**Never say "done" without:**
- Running tests: `dotnet test` (see Testing below for the CI filter)
- Building the project: `dotnet build`
- Verifying the feature works in the actual application
- Removing all TODO comments from the code

## Core Dependencies

- **yt-dlp**: Video downloading backend (found on PATH or at the path in Settings; not bundled)
- **FFmpeg**: Merging, embedding and format conversion (Settings can install it on Windows and Linux)
- **SQLite**: Database for video metadata and library
- **LibVLC**: Built-in player (bundled on Windows and macOS; the system's VLC on Linux)
- **Python 3**: Only for reading `tartube.db` during the Tartube import (`tools/convert_tartube_db.py`)

## Feature Priorities

The MVP and v1.0 feature sets (downloads, queue, subscriptions, schedules, player, search, import/export) have shipped. Priorities now come from the top gaps in `docs/TARTUBE-PARITY.md`, listed in `ROADMAP.md`.

## Common Tasks

### Building
```bash
# Restore dependencies
dotnet restore

# Build the solution
dotnet build

# Build in Release mode
dotnet build -c Release
```

### Testing
```bash
# Unit tests, as CI runs them
dotnet test tests/MakeItOffline.Tests --filter "Category!=E2E&Category!=RequiresNetwork&FullyQualifiedName!~MakeItOffline.Tests.Performance"

# Formatting check (CI fails on unformatted code)
dotnet format --verify-no-changes --no-restore

# Tests with coverage
dotnet test tests/MakeItOffline.Tests --collect:"XPlat Code Coverage"
```

### Running
```bash
# Run from root
dotnet run --project src/MakeItOffline/MakeItOffline.Avalonia.csproj

# Run with hot reload (development)
dotnet watch --project src/MakeItOffline/MakeItOffline.Avalonia.csproj
```

### Project Structure
```
Jo3ba/
├── src/
│   ├── MakeItOffline/              # Main Avalonia application
│   │   ├── Models/                 # Settings and data models (Models/Data = EF Core entities)
│   │   ├── Data/                   # DbContext, repositories, library repairs
│   │   ├── Migrations/             # EF Core migrations
│   │   ├── ViewModels/             # MVVM ViewModels
│   │   ├── Views/                  # XAML views (Views/Settings = settings pages)
│   │   ├── Services/               # Business logic (downloads, queue, subscriptions, import, player, updates, VPN)
│   │   ├── Localization/           # Interface text catalogs
│   │   ├── Themes/                 # Colour themes
│   │   └── Assets/                 # Images, icons
│   └── MakeItOffline.Cli/          # `mio`, drives the app's windows (CLI.md)
├── tests/                          # Unit, headless UI, CLI and playback tests
├── tools/                          # convert_tartube_db.py (shipped with the app)
├── scripts/                        # Version bump and helper scripts
├── docs/                           # User and developer docs; docs/releases = release notes
├── site/                           # The website on GitHub Pages (.github/workflows/pages.yml)
├── MakeItOffline.sln              # Visual Studio solution
└── *.md                            # Documentation
```

## Success Metrics

- **Startup time**: < 2 seconds (vs. Tartube's 10-30 seconds)
- **Memory usage**: < 200MB idle (vs. Tartube's 500MB-1GB+)
- **Search performance**: < 100ms for queries
- **Concurrent downloads**: Support 100+ simultaneous downloads
- **Code coverage**: Maintain 80%+ test coverage

## Migration from Tartube

The project aims to provide a smooth migration path for Tartube users:

- Database import (shipped): channels, playlists, videos, folders, marks and download folders from `tartube.db` (Services/Import, `tools/convert_tartube_db.py`)
- Feature parity with Tartube's essential functions: tracked in `docs/TARTUBE-PARITY.md`
- Not built: migrating Tartube's settings, a "Tartube-like" UI theme

## Notes for AI Assistants

When working on this codebase:

- **Current state**: Public beta (1.0.0-beta.11), released for Windows, Linux and macOS
- **Working code**: The full app in `src/MakeItOffline/`
- **Technology**: Avalonia + C# .NET 9 with MVVM pattern
- **Current priorities**: The top gaps in `docs/TARTUBE-PARITY.md` (see `ROADMAP.md`)
- **Reference materials**: README.md, ROADMAP.md, docs/TARTUBE-PARITY.md, docs/user-guide.md
- **Design philosophy**: Modern, performant, user-friendly (learn from Tartube's strengths, improve on weaknesses)
- **Permissions**: Full access granted for architecture, development, and testing
- **Testing mindset**: Write tests for all new functionality
- **Documentation**: Keep .md files updated when making architectural decisions
- **Build before committing**: Always run `dotnet build` and ensure tests pass

## Anti-Patterns to Avoid

Based on Tartube analysis and project requirements:

- ❌ Slow startup due to loading everything at once → Use lazy loading
- ❌ High memory usage from keeping all data in memory → Implement efficient database queries
- ❌ Cluttered UI with all options visible → Progressive disclosure of advanced features
- ❌ Poor error messages → Provide clear, actionable error descriptions
- ❌ Monolithic architecture → Keep components modular and testable
- ❌ **TODO comments in committed code** → Complete functionality or create GitHub issues instead
- ❌ Incomplete features in PRs → Break large features into smaller, complete pieces
- ❌ Stub methods that don't work → Implement full functionality before merging
