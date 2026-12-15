# Versioning

Make-It-Offline uses [Semantic Versioning 2.0.0](https://semver.org/): `MAJOR.MINOR.PATCH[-PRERELEASE]`.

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

---

**Last Updated**: 2026-12-14
**Current Version**: 0.3.49-beta
**Next Release**: 0.3.50-beta
