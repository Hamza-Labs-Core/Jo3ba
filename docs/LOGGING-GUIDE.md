# Logging

Jo3ba logs with Serilog. The setup is in `ConfigureSerilog` in `src/MakeItOffline/Program.cs` and runs
before anything else when the app starts. Services log through `ILoggerService` or `ILogger<T>`; both end up in the
same Serilog logger.

## Where the logs are

The log folder is `Jo3ba/logs` under the local application data folder: `%LOCALAPPDATA%` on Windows,
usually `~/.local/share` on Linux. Versions up to 0.3.50-beta used `Make-It-Offline/logs`; a newer version renames that
folder at start-up (see "Your data moves to the Jo3ba folder" in the user guide) and logs each step with the
prefix `Data folders:`. When the `MAKEITOFFLINE_DATA_ROOT` environment variable is set (the test projects
set it), all app data, logs included, goes under that folder instead.

**More options (⋮) → View Logs** opens a reader for the latest 2,000 lines. Use **Open log folder** for older files.

## Optional downloader log

Under **Settings → Advanced → Downloader log**, each category starts off. The yt-dlp runner writes
enabled summaries to `downloader-YYYYMMDD.log` with its own local Serilog file sink. This file rolls
each day or at 10 MiB and keeps up to 30 files. It does not go to Splunk. Each invocation has a number
within the current session. The summaries use selected switch names, stage names, error categories,
warning counts, numeric metadata and progress. Argument values and raw output are excluded.

**Downloader log: full text** adds what yt-dlp runs and prints, word for word: `[command]`, `[stdout]` (progress
lines and JSON are left out unless you ask for them) and `[stderr]`. All of it starts off. Passwords, cookies, tokens
and proxy logins are replaced by `***`; addresses, titles and folders are not, so read the file before sharing it.
A check's JSON is written as the details Jo3ba read from it, not as yt-dlp's exact text.
Progress lines and JSON can fill the file quickly; the limits above still apply and the oldest files are removed.

**Settings → Advanced → Terminal** chooses, apart from the log, what Queue → Terminal shows of yt-dlp. A download or
check keeps the lines the terminal showed, so what is left out is not in its kept output either.

These settings affect the shared yt-dlp runner for downloads and checks. They do not cover standalone
tools such as Streamlink or change what the two app logs record.

## The two log files

| File | What it holds |
|---|---|
| `jo3ba-YYYYMMDD.log` | The full log (named `makeitoffline-YYYYMMDD.log` before 0.3.51): every event with every detail, including downloads, yt-dlp output, titles, addresses and paths. |
| `app-YYYYMMDD.log` | The app log (`Services/AppHealthLog.cs`): the same events with personal details hidden. Text values such as addresses, titles, channel names, file and folder names and yt-dlp output become `‹hidden›`; numbers, durations, counts and the wording of each message stay. Errors keep their type and stack trace, with addresses and paths in their messages hidden. This is the file to share when asking why the app is slow, freezes or fails. |

Both roll over daily and when a file reaches 10 MB, and keep at most 30 files. Every line has the format
`yyyy-MM-dd HH:mm:ss.fff [LVL] [ThreadId] message`.

Warnings and errors are also written to the console when the app is started from a terminal.

An error nothing caught, on any thread, is written with its stack trace before the app ends, and an error in a
background task nobody waited for is written too (`Services/GlobalExceptionHandler.cs`, both as `Unexpected error`).

## Copy log

Error and warning notices, and several Settings actions, show **Copy log** and **Open log folder** buttons
(`Views/Controls/LogActions`). **Copy log** (`Services/AppLog.cs`) copies the last 2000 lines of the newest
`app-*.log` file, the shareable log with personal details hidden, to the clipboard. Its first line names the file,
without the folder's path, which holds the user's name.

Right-clicking **Copy log** offers **Copy full log**: the last 2000 lines of the newest `jo3ba-*.log`, with
the file's path on the first line. It shows addresses, titles, channel names and folders, so check it before you
paste it anywhere public.

## How much is logged

**Settings → Advanced → Log detail** sets the lowest level written: Debug, Information (the default), Warning or
Error. It is read when the app starts, so restart the app after changing it. Use Debug when reporting a problem.

For a single run, the `MAKEITOFFLINE_LOG_LEVEL` environment variable overrides the setting. It also accepts
`Verbose` and `Fatal`.

Messages from `Microsoft.*`, `Microsoft.EntityFrameworkCore.*` and `System.*` are always limited to Warning and
above.

Every event also carries the properties `Application`, `Version`, `MachineName`, `EnvironmentName` and `ThreadId`.

## Splunk

The log can also be sent to a Splunk HTTP Event Collector. It is off by default and set up under
**Settings → Advanced → Splunk logging**. See [splunk.md](splunk.md).

## Writing log messages

- Use message templates with named properties, not string concatenation:
  `_logger.LogInformation("Download completed: Title={Title}, QueueId={QueueId}", title, id)`.
  Named properties become fields in Splunk and are masked one by one in the app log.
- Text properties are hidden in the app log unless their name is one of the safe names in
  `AppHealthLog.SafeTextProperties` (for example `Step`, `Status`, `Operation`, `Kind`). Only add a name there if
  its values are always set by the code and never hold a person's data.
- Log what an operation was doing when it fails, and pass the exception as the first argument so its stack trace
  is kept.
- Settings saves are logged with the names of the changed settings, never their values. Do the same for passwords,
  tokens and cookies.

## Troubleshooting

- **No log files.** Check that the log folder can be written to. If the app fails before Serilog starts, the
  console shows the error.
- **Log too large.** Set **Log detail** back to Information or Warning.
- **Need more detail for one run.** Start the app with `MAKEITOFFLINE_LOG_LEVEL=Debug`.
