# scripts

Helper scripts for developers. The app does not use any of them at run time.

## bump-version.ps1 / bump-version.sh

Change the version number before a release.

```bash
./scripts/bump-version.sh 0.3.50-beta  # set an exact version
./scripts/bump-version.sh patch        # 0.3.49-beta -> 0.3.50 (drops the -beta part)
./scripts/bump-version.sh minor
./scripts/bump-version.sh major
```

```powershell
.\scripts\bump-version.ps1 0.3.50-beta
```

While the app is in beta, give the exact version, because `patch`, `minor` and `major` drop the `-beta` suffix.
The scripts ask for confirmation, then:

- change `<Version>` in the first `.csproj` under `src/MakeItOffline`
  (`src/MakeItOffline/MakeItOffline.Avalonia.csproj`);
- update the current version and date in `VERSIONING.md`;
- add an empty `## [version] - date` section at the top of `CHANGELOG.md` if there is none.

They do not change `src/MakeItOffline.Cli/MakeItOffline.Cli.csproj`, which has its own `<Version>`; change that by
hand. Fill in the CHANGELOG section yourself.

## tartube_to_json.py

A standalone script that reads a Tartube `tartube.db` (a Python pickle) and writes one JSON file with top-level
`channels`, `playlists` and `videos` lists.

```bash
python3 scripts/tartube_to_json.py <path/to/tartube.db> [output.json]   # default: tartube_export.json
```

The app's Tartube import does **not** use this script or read its output. The import uses
`tools/convert_tartube_db.py`, which writes Tartube's own nested `db_dict` format; see
[TARTUBE-DATABASE-ANALYSIS.md](../docs/migration/TARTUBE-DATABASE-ANALYSIS.md). Use `tartube_to_json.py` only to look
at a Tartube database's contents.

Only open a `tartube.db` you trust: loading a pickle can run code.
