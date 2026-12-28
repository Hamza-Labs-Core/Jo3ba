# MakeItOffline.UI.Tests

Headless UI tests for the Avalonia app. They use `Avalonia.Headless.XUnit`, so no window appears. Tests are marked
`[AvaloniaFact]` instead of `[Fact]` and run on the Avalonia UI thread.

These tests create views and view models in the test process. To drive the real running app, use the `mio` CLI
tests in `tests/MakeItOffline.Cli.Tests` instead (see [CLI.md](../../CLI.md)).

## Running

```bash
# Everything in this project
dotnet test tests/MakeItOffline.UI.Tests

# One class
dotnet test tests/MakeItOffline.UI.Tests --filter "FullyQualifiedName~MainWindowTests"

# The part most likely to break; CI runs a longer list (.github/workflows/build.yml and pr.yml)
dotnet test tests/MakeItOffline.UI.Tests \
  --filter "FullyQualifiedName~MakeItOffline.UI.Tests.ViewModels|FullyQualifiedName~MakeItOffline.UI.Tests.Helpers"
```

CI runs part of the folders. The whole project takes about two minutes. Run it locally before changing views. Never start
an endless loop as `async void`: xUnit waits for such calls, so the test and all after it never end.

## Layout

| Folder | What is in it |
|---|---|
| `Views/` | Views and windows: main window, library, queue, settings rows, player controls, localization |
| `ViewModels/` | View models that need the UI thread |
| `Interactions/` | Clicks and text input |
| `E2E/` | Longer flows inside one process: navigation, queue, subscriptions, theme, clipboard, status bar |
| `Integration/` | UI together with a real SQLite database (`Fixtures/DatabaseFixture.cs`) |
| `Accessibility/` | Focus, keyboard navigation, screen reader names, contrast |
| `Performance/` | Render, startup, memory and stress checks |
| `Snapshots/` | Visual regression tests; baselines are in `__snapshots__/` |
| `Helpers/` | `AvaloniaTestBase`, `VisualRegressionTestBase`, `SnapshotExtensions`, interaction helpers |
| `Fixtures/` | Test database and test data |

## Test setup

- `TestAppBuilder.cs` starts the headless app with Skia rendering, so frames can be captured.
- `ModuleInitializer.cs` runs before any test. It points `MAKEITOFFLINE_DATA_ROOT` at a new temporary folder, so
  tests never read or change your real settings or library, and deletes it when the test run ends. It also sets up
  Verify with ImageSharp, turns off external diff tools, and stores snapshots in `__snapshots__/`.
- `AvaloniaTestBase` has `RunOnUIThread`, `RunOnUIThreadAsync`, `ShowWindowAsync` and `WaitForIdle` (lets bindings
  and layout finish before you assert).

## Snapshot tests

`Snapshots/MainWindowSnapshotTests.cs` renders the main window in several states and compares each picture with a
`.verified.png` file in `__snapshots__/` using Verify. Derive new snapshot tests from `VisualRegressionTestBase`,
which has `CreateWindowWithViewModelAsync`, `CaptureWindowSnapshotAsync`, `CaptureControlSnapshotAsync` and standard
window sizes. Call `WaitForIdle()` before capturing, and use fixed data (no current dates or random values) so the
picture is the same on every run.

When a snapshot differs, or a new test has no baseline yet, the test fails and Verify writes a `.received.png`
(and `.received.txt`) next to the baseline. To accept it:

1. Look at the `.received.png` and compare it with the `.verified.png`.
2. If the change is intended, rename or copy each `.received.*` file over the matching `.verified.*` file.
3. Commit the `.verified.*` files. `.received.*` and `.diff.*` files are in `.gitignore`.

If the change is not intended, fix the UI instead.

Rendering can differ slightly between operating systems and GPU setups. Update baselines on the platform where the
existing ones were made, or check the differences closely.
