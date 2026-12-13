# Versioning Strategy

Make-It-Offline follows [Semantic Versioning 2.0.0](https://semver.org/) with phase-aligned milestones.

## Version Format

```
MAJOR.MINOR.PATCH[-PRERELEASE]
```

### Components

- **MAJOR**: Breaking changes or major feature milestones (phases)
- **MINOR**: New features, backward-compatible enhancements
- **PATCH**: Bug fixes, minor improvements
- **PRERELEASE**: `-alpha`, `-beta`, `-rc1`, etc.

## Version-to-Phase Mapping

| Version | Phase | Description | Status |
|---------|-------|-------------|--------|
| `0.1.0-alpha` | Phase 1 | Foundation - Core architecture and basic download | In Progress |
| `0.2.0-beta` | Phase 2 | Essential Features - Library, search, subscriptions | Planned |
| `0.3.0` | Phase 3 | Advanced Features - Power-user tools | Planned |
| `1.0.0` | Phase 4 | Modern Enhancements - First stable release | Planned |
| `2.0.0` | Phase 5-6 | Ecosystem & Innovations - Plugins, cloud sync | Future |

## Release Types

### Alpha Releases (`0.x.0-alpha`)
- **Audience**: Developers and early testers
- **Stability**: Unstable, breaking changes expected
- **Features**: Core functionality being built
- **Testing**: Unit tests required, manual testing encouraged
- **Example**: `0.1.0-alpha`, `0.1.1-alpha`

### Beta Releases (`0.x.0-beta`)
- **Audience**: Early adopters and power users
- **Stability**: Mostly stable, minor breaking changes possible
- **Features**: Feature-complete for the phase
- **Testing**: Comprehensive test coverage required
- **Example**: `0.2.0-beta`, `0.2.1-beta`

### Release Candidates (`0.x.0-rc1`)
- **Audience**: General users for final testing
- **Stability**: Stable, no breaking changes
- **Features**: No new features, bug fixes only
- **Testing**: Full test suite + extensive manual testing
- **Example**: `1.0.0-rc1`, `1.0.0-rc2`

### Stable Releases (`x.x.x`)
- **Audience**: All users
- **Stability**: Production-ready
- **Features**: Fully tested and documented
- **Testing**: Complete test coverage + real-world usage validation
- **Example**: `1.0.0`, `1.1.0`, `1.1.1`

## Versioning Rules

### MAJOR Version (`X.0.0`)
Increment when:
- Starting a new phase with significant architectural changes
- Removing or changing existing public APIs
- Making breaking changes to file formats or database schema
- Reaching major milestones (Phase 4 = v1.0.0)

**Examples:**
- `0.x.x` → `1.0.0` (Phase 4 - First stable release)
- `1.x.x` → `2.0.0` (Phase 5-6 - Plugin system, breaking API changes)

### MINOR Version (`x.Y.0`)
Increment when:
- Adding new features in a backward-compatible manner
- Moving to a new sub-phase or milestone
- Adding significant enhancements
- Deprecating (but not removing) functionality

**Examples:**
- `0.1.0-alpha` → `0.2.0-beta` (Phase 1 → Phase 2)
- `1.0.0` → `1.1.0` (Adding playlist management after v1.0 release)

### PATCH Version (`x.x.Z`)
Increment when:
- Fixing bugs
- Making minor improvements
- Updating dependencies
- Performance optimizations without new features

**Examples:**
- `0.1.0-alpha` → `0.1.1-alpha` (Bug fixes during Phase 1)
- `1.0.0` → `1.0.1` (Critical bug fix)

## Branching Strategy

### Main Branches
- **`main`**: Stable, production-ready code (v1.0.0+)
- **`develop`**: Integration branch for next release (pre-1.0)

### Supporting Branches
- **`feature/*`**: New features (e.g., `feature/issue-12-video-library`)
- **`bugfix/*`**: Bug fixes (e.g., `bugfix/issue-45-download-crash`)
- **`release/*`**: Release preparation (e.g., `release/v0.2.0-beta`)
- **`hotfix/*`**: Emergency fixes for production (e.g., `hotfix/v1.0.1`)

### Workflow

```
develop (0.2.0-beta.dev)
  ├── feature/issue-12 → PR → merge to develop
  ├── feature/issue-13 → PR → merge to develop
  └── release/v0.2.0-beta
        └── tag v0.2.0-beta → merge to main
```

## Release Process

### 1. Prepare Release Branch
```bash
# Create release branch from develop
git checkout develop
git pull origin develop
git checkout -b release/v0.2.0-beta

# Update version numbers in project files
# Update CHANGELOG.md
# Run full test suite
dotnet test

# Commit version bump
git add .
git commit -m "chore: bump version to 0.2.0-beta"
git push origin release/v0.2.0-beta
```

### 2. Create Pull Request
- Create PR from `release/v0.2.0-beta` to `main`
- Get code review approval
- Ensure all CI checks pass
- Verify no merge conflicts

### 3. Tag and Release
```bash
# Merge PR to main
# Tag the release
git checkout main
git pull origin main
git tag -a v0.2.0-beta -m "Release v0.2.0-beta: Phase 2 - Essential Features"
git push origin v0.2.0-beta

# GitHub Actions will automatically:
# - Build binaries for all platforms
# - Create GitHub release
# - Upload artifacts
# - Generate release notes
```

### 4. Post-Release
```bash
# Merge back to develop
git checkout develop
git merge main
git push origin develop

# Delete release branch
git branch -d release/v0.2.0-beta
git push origin --delete release/v0.2.0-beta
```

## Changelog Management

### Format
Follow [Keep a Changelog](https://keepachangelog.com/) format:

```markdown
# Changelog

## [0.2.0-beta] - 2025-04-15

### Added
- Video library browser with virtualization (#12)
- Channel subscription support (#15)
- Playlist management (#18)

### Changed
- Improved download queue performance (#20)
- Updated UI with modern dark theme (#22)

### Fixed
- Download progress not updating (#14)
- Database connection leak (#16)

### Security
- Updated yt-dlp to latest version (#21)
```

### Categories
- **Added**: New features
- **Changed**: Changes to existing functionality
- **Deprecated**: Soon-to-be removed features
- **Removed**: Removed features
- **Fixed**: Bug fixes
- **Security**: Security vulnerability fixes

## GitHub Labels and Milestones

### Labels
Issues and PRs should be labeled with:

**Type:**
- `bug` - Something isn't working
- `enhancement` - New feature or request
- `documentation` - Documentation improvements
- `performance` - Performance improvements
- `dependencies` - Dependency updates
- `breaking-change` - Breaking API or behavioral change

**Priority:**
- `P0-critical` - Blocking release
- `P1-high` - Needed soon
- `P2-medium` - Nice to have
- `P3-low` - Future consideration

**Phase:**
- `phase-1-foundation`
- `phase-2-essential`
- `phase-3-advanced`
- `phase-4-modern`

**Area:**
- `area-ui` - UI and frontend
- `area-backend` - Backend services
- `area-database` - Database layer
- `area-download-engine` - yt-dlp integration
- `area-testing` - Tests
- `area-ci-cd` - CI/CD automation

**Status:**
- `status-blocked` - Blocked by another issue
- `status-in-progress` - Currently being worked on
- `status-needs-review` - Needs code review

### Milestones
Map issues to version milestones:
- `v0.1.0-alpha` - Phase 1: Foundation
- `v0.2.0-beta` - Phase 2: Essential Features
- `v0.3.0` - Phase 3: Advanced Features
- `v1.0.0` - Phase 4: First stable release
- `v2.0.0` - Phase 5-6: Ecosystem & Innovations

## Deprecation Policy

### Timeline
- **Announce**: Deprecate feature in CHANGELOG with migration path
- **Warn**: Add runtime warnings in code (1 minor version)
- **Remove**: Remove deprecated feature (next major version)

### Example
```
v1.2.0: Deprecate OldDownloadService, add warnings
v1.3.0: Continue warnings, document migration
v2.0.0: Remove OldDownloadService completely
```

## Version Checking

Users can check their version:

```bash
# Command line
makeitoffline --version
# Output: Make-It-Offline v0.2.0-beta

# In app
Help → About Make-It-Offline
```

## Automated Version Bumping

Use the `bump-version.sh` script:

```bash
# Bump patch version (0.1.0 → 0.1.1)
./scripts/bump-version.sh patch

# Bump minor version (0.1.0 → 0.2.0)
./scripts/bump-version.sh minor

# Bump major version (0.9.0 → 1.0.0)
./scripts/bump-version.sh major

# Set specific version
./scripts/bump-version.sh 0.2.0-beta
```

## Related Documentation

- **ROADMAP.md**: Development phases and milestones
- **CHANGELOG.md**: Detailed version history
- **CONTRIBUTING.md**: Contribution guidelines
- **Release Workflow**: `.github/workflows/release.yml`

## Questions?

For questions about versioning:
- Check existing releases: https://github.com/meywd/Make-It-Offline/releases
- Review milestones: https://github.com/meywd/Make-It-Offline/milestones
- Open a discussion: https://github.com/meywd/Make-It-Offline/discussions

---

**Last Updated**: 2026-12-13
**Current Version**: 0.3.44-beta
**Next Release**: 0.3.45-beta
