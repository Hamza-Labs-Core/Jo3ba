# Sending the log to Splunk

Jo3ba can send its log to a Splunk HTTP Event Collector (HEC) as well as to its log files. It is off by
default. It uses the `Serilog.Sinks.Splunk` package; the setup is in `ConfigureSerilog` in
`src/MakeItOffline/Program.cs`.

See [LOGGING-GUIDE.md](LOGGING-GUIDE.md) for the log files themselves.

## What is sent

Splunk receives the same events as the full log (`jo3ba-*.log`), at or above the level you choose. They
are **not** masked: titles, channel names, addresses, file paths and yt-dlp output are sent as they are. Only the
app log (`app-*.log`) hides those. Send the log only to a Splunk server you control.

Each event carries its message, level, structured properties and these extra properties added by the app:
`Application` (`Jo3ba`), `Version`, `MachineName`, `EnvironmentName` and `ThreadId`.

Events are sent in batches (100 events or every 2 seconds, `BatchSizeLimit` and `BatchIntervalSeconds` in the
settings file). If the Splunk sink cannot be set up, the app logs a warning and keeps writing its log files.

## Set up Splunk

1. In Splunk Web, open **Settings → Data inputs → HTTP Event Collector**, open **Global Settings** and make sure
   all tokens are enabled.
2. Click **New Token**, give it a name, and choose the index the events go to (for example `main`).
3. Copy the token value.
4. Check that the collector answers (the default HEC port is 8088):

   ```bash
   curl -k https://your-splunk:8088/services/collector/event \
     -H "Authorization: Splunk YOUR-TOKEN" \
     -d '{"event": "test"}'
   ```

## Turn it on in the app

Open **Settings → Advanced → Splunk logging** and set:

| Setting | What it is | Default |
|---|---|---|
| Send the log to Splunk | On or off | Off |
| HTTP Event Collector address | Base address of the collector, without a path, e.g. `https://splunk.example.com:8088`. The sink adds `/services/collector/event`. | `https://127.0.0.1:8088` |
| Token | The HEC token | empty |
| Index | The Splunk index | `main` |
| Source | The `source` field of each event | `jo3ba` (before 0.3.51: `makeitoffline`) |
| Least important entries to send | Debug, Information, Warning or Error | Information |
| Skip certificate checks | Accept any server certificate. Only for testing with a self-signed certificate. | Off |

The address, token and index are required; Settings shows a problem under the switch while one is missing or the
address is not a valid URL. The `sourcetype` is `_json` unless you change `SourceType` in the settings file.

The Splunk setup is read once when the app starts, so restart the app after changing it.

## Other places the setup is read from

When the switch in Settings is off, the app still looks in two older places, in this order:

1. The `Splunk` section of `appsettings.json` in the app's local data folder (`Jo3ba` under
   `%LOCALAPPDATA%` on Windows). The keys are the properties of `Models/SplunkSettings.cs`.
2. Environment variables, used only when there is no such file:

   | Variable | Meaning |
   |---|---|
   | `MAKEITOFFLINE_SPLUNK_ENABLED` | `true` to turn it on |
   | `MAKEITOFFLINE_SPLUNK_HOST` | Collector address |
   | `MAKEITOFFLINE_SPLUNK_TOKEN` | Token |
   | `MAKEITOFFLINE_SPLUNK_INDEX` | Index (default `main`) |
   | `MAKEITOFFLINE_SPLUNK_SOURCE` | Source (default `jo3ba`) |
   | `MAKEITOFFLINE_SPLUNK_SOURCETYPE` | Source type (default `_json`) |
   | `MAKEITOFFLINE_SPLUNK_SKIP_CERT_VALIDATION` | `true` to skip certificate checks |

   Without `MAKEITOFFLINE_SPLUNK_HOST` the address is `https://127.0.0.1:8088`, the collector on this computer.
   Port 8089 is Splunk's management port and does not accept events.

## Searching

```spl
index=main source=jo3ba
index=main source=jo3ba Level=Error OR Level=Fatal
index=main source=jo3ba "Download completed"
index=main source=jo3ba | stats count by Level
```

Download messages carry fields such as `Title`, `QueueId`, `Duration` (seconds) and `FileSize` (MB), so they can be
used in `stats` and `timechart`.

## Dashboard

`docs/splunk/makeitoffline_dashboard.json` is a Splunk Dashboard Studio definition. To add it, open
**Dashboards → Create New Dashboard**, choose **Dashboard Studio**, then open the source editor and paste the file's
contents.

The panels search `index=main (source="jo3ba" OR source="makeitoffline")`, so events from before 0.3.51 still show; change the queries if you use another index or source. The
duration panels read a field named `duration`, while the download messages use `Duration`; Splunk field names are
case-sensitive, so change the field name in those queries if the panels stay empty.

`docs/splunk/deploy_dashboard.ps1` posts the dashboard through the Splunk REST API, which is on the management port
(8089 by default). Give it the server's address; it asks for the user name and password:

```powershell
.\docs\splunk\deploy_dashboard.ps1 -SplunkUrl https://splunk.example.com:8089
```

Add `-SkipCertificateCheck` only for a test server with a self-signed certificate.

## Troubleshooting

- **No events.** Check that the switch is on, the token is enabled in Splunk and the address has no path. Look in
  `jo3ba-*.log` near the start for "Serilog configured with Splunk sink" or a warning that the Splunk setup
  failed or is invalid.
- **Certificate errors.** Use a certificate the computer trusts. For a test server only, turn on
  **Skip certificate checks**.
- **Too many events.** Raise **Least important entries to send** to Warning or Error.
