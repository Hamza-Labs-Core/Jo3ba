# Versioning

Jo3ba uses [Semantic Versioning 2.0.0](https://semver.org/): `MAJOR.MINOR.PATCH[-PRERELEASE]`.

## While in beta (0.x)

- Every release is a `0.3.N-beta`. N goes up by one for each release, whether it fixes bugs or adds features.
- `-beta` marks a pre-release. The release workflow publishes tags containing `alpha`, `beta` or `-rc` as GitHub pre-releases. The in-app updater offers them only when **Include beta versions** is on (Settings → Tools & updates).
- `1.0.0` will be the first stable release.

## Where the version lives

| Place | Set by |
|---|---|
| `<Version>`, `<AssemblyVersion>` and `<FileVersion>` in `src/MakeItOffline/MakeItOffline.Avalonia.csproj` | `scripts/bump-version.*` changes `<Version>`; update the other two by hand |
| `<Version>` in `src/MakeItOffline.Cli/MakeItOffline.Cli.csproj` | By hand |
| The version badge in `README.md` | By hand |
| `CHANGELOG.md` section `## [version] - date` | The bump script adds an empty one; fill it in |
| `docs/releases/v<version>.md` | By hand; the release workflow uses it as the release text |
| The footer of this file | The bump script |

See [CONTRIBUTING.md](CONTRIBUTING.md#making-a-release) for the release steps and [scripts/README.md](scripts/README.md) for the bump script.

## Changelog

`CHANGELOG.md` follows [Keep a Changelog](https://keepachangelog.com/en/1.0.0/): one section per version, newest first, with `Added`, `Changed` and `Fixed` subsections. Write entries for users: what changed for them, not how the code changed.

## Tags and branches

- Work happens on short-lived branches merged into `main` through pull requests.
- A release is the tag `v<version>` (for example `v0.3.49-beta`) on `main`. Pushing the tag runs `.github/workflows/release.yml`.

## Release archives

From 0.3.51-beta the archives are `Jo3ba-<OS>-<arch>` (`Jo3ba-Windows-x64.zip`, `Jo3ba-Linux-x64.tar.gz`,
`Jo3ba-macOS-arm64.tar.gz`) and the program is `Jo3ba(.exe)`.

For now, each release also has `MakeItOffline-<OS>-<arch>` archives: the same files plus a copy of the program named
`MakeItOffline.Avalonia(.exe)`. They let the updater of 0.3.50-beta and older update to the new name; see
[Self-update](docs/features/self-update.md#archives-with-the-old-name).

Keep publishing the old names until no install of 0.3.50-beta or older is left, and at least until 0.3.55-beta. Then
remove the `legacy-name` and `legacy-exe` lines and the "Lay out the archive with the old name" step from
`release.yml`, and say in the release notes that versions up to 0.3.50-beta must be updated by hand. The fallbacks in
`AppUpdateService` (`LegacyAssetPrefix`) and `AppUpdateApplier` (`ProgramRename`) can stay: they cost nothing.

---

**Last Updated**: 2026-12-15
**Current Version**: 0.3.50-beta
**Next Release**: 0.3.51-beta
