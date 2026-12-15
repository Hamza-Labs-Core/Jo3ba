# .github

GitHub configuration for Make-It-Offline.

| Path | What it is |
|---|---|
| `workflows/pr.yml` | Pull request checks: format, build, unit and UI view-model tests |
| `workflows/build.yml` | Build and unit tests on every push to `main` |
| `workflows/release.yml` | Release builds for Windows x64, Linux x64 and macOS arm64 on `v*` tags; reads `docs/releases/<tag>.md` |
| `ISSUE_TEMPLATE/` | Bug report, feature request and implementation task forms |
| `copilot-instructions.md` | Instructions GitHub Copilot reads for this repository |
| `agents/` | Role definitions for AI assistants (architect, C#, XAML, threading, performance, tests, UI design) |

`CONTRIBUTING.md` at the repository root describes the CI checks and the release steps in more detail.
