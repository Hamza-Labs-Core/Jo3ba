# mio: control Jo3ba by commands

`mio` does what a person does with the mouse and keyboard: it opens windows, fills in forms, clicks buttons and reads the
screen. It acts on the real windows of the running application.

```bash
dotnet build src/MakeItOffline.Cli
src/MakeItOffline.Cli/bin/Debug/net9.0/mio start
```

| Command | What it does |
|---|---|
| `mio start` | Start the application |
| `mio start --headless` | Start it without visible windows, for scripts and tests |
| `mio stop` | Close it |
| `mio --data <folder> ...` | Use the application with this data folder instead of your own |
| `mio run <file>` | Run commands from a file, one per line. Stops at the first that fails |
| `mio shell` | Type commands one after another |

Exit codes: `0` done, `1` could not be done (with the reason), `2` the application is not running.

## Commands

| Command | Example |
|---|---|
| `screens`, `open <screen>` | `mio open subscriptions` |
| `home` | Close everything that is open and show the library |
| `windows`, `close [window]`, `resize <w> <h> [--window <title>]` | `mio close "About"` |
| `tree [selector] [--all] [--window <title>]` | List what can be used, with references `e1`, `e2`, ... |
| `text [selector] [--window <title>]`, `rows [selector]` | Read the screen, or its lists |
| `get <selector> [enabled\|label\|kind\|tooltip\|tooltip-open\|bounds\|selectable\|hover]` | `mio get Save enabled` |
| `options <selector>` | The choices of a drop-down |
| `click`, `doubleclick <selector>` | `mio click "row:2 >> Retry"` |
| `hover <selector>`, `leave` | Show what only appears under the mouse. `click` does it by itself when needed |
| `drag <selector> <right> <down>`, `drag <selector> <target>` | `mio drag "Resize channels panel" 60 0` |
| `contextmenu <selector>` | Open a right-click menu and leave it open |
| `menu <selector> [entry ...]` | `mio menu "row:1" "Set Priority" High`. Waits (5 seconds unless `--timeout` is given) until the menu's entries show their text, and finds a row again if its list was rebuilt meanwhile. Without an entry, lists the entries' text |
| `type <selector> <text>`, `clear <selector>` | `mio type "textbox:URL" https://...` |
| `set <selector> <value>` | Any field: text, number, choice, date, `on` or `off` |
| `fill <label>=<value> ...` | Several fields at once |
| `select <selector> [choice]`, `check`, `uncheck <selector>` | `mio check "Auto-download new videos"` |
| `press <key> [selector]`, `focus <selector>`, `scroll <lines> [selector]` | `mio press Ctrl+A` |
| `wait <selector> [--gone] [--enabled] [--value <text>] [--timeout <s>]` | Wait until something is on the screen (15 seconds unless `--timeout` is given) |
| `pick <path>` | Answer the next file dialog. Give it before the click that opens the dialog |
| `screenshot <file.png> [selector] [--window <title>]` | Save a picture |
| `clipboard [text]`, `opened` | The clipboard, and what was last opened in another program |
| `vm list\|show\|get\|set\|run` | Features that have no control on any screen |
| `coverage` | List every control found so far |
| `help [command]`, `status`, `sleep <s>`, `exit` | `exit` closes the application |

## Selectors

| Selector | Meaning |
|---|---|
| `Save` | The control called Save: its text, label, tooltip or placeholder |
| `e5` | A reference from `tree` |
| `#SearchBox` | The control with that name |
| `textbox:URL` | A kind of control and its label. Kinds: window, button, toggle, checkbox, radio, switch, textbox, number, combobox, slider, tab, item, treeitem, expander, menuitem, handle, text, row |
| `row:2`, `row:Some title` | A row of a list |
| `row:2 >> Play video` | Something inside that row |
| `Save[2]` | The second match |

A command is refused, with the reason, when a person could not do it either: the control is disabled, covered by a
dialog, or not there. `--force` ignores what covers it. Commands wait up to 5 seconds for what they
started; `--timeout <seconds>` changes that, and `--no-wait` does not wait.

## Example: subscribe to a channel and check it

```text
open subscriptions
click "+ Add"
type "textbox:URL" https://www.youtube.com/@example
check "Auto-download new videos"
click "Add Subscription"
wait "row:example" --timeout 60
click "row:example >> Check for new videos"
screenshot subscribed.png
```

## How it works

The application listens on a local channel that only processes of the same user can open. Each data folder has its own
channel. `src/MakeItOffline/Automation` finds and operates the controls, and `src/MakeItOffline.Cli` is the program that
sends the commands. `tests/MakeItOffline.Cli.Tests` uses the features this way. One test reads every control that is
written in every screen, visits the screens, and fails for each control that `mio` did not find. Set `MIO_TEST_VISIBLE=1` to
watch the tests in a visible window.

Not covered: the subtitle translation dialog and the usage refresh button of its account, because their service has not
been written (see the exceptions in `tests/MakeItOffline.Cli.Tests/CoverageTests.cs`).
