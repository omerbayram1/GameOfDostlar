# GameOfDOSTLAR

Windows companion for monitoring system resources and choosing manual,
hardware-aware GameLoop 7.1 / PUBG Mobile settings. When GameLoop is running,
the app checks its connected Android emulator via the bundled GameLoop ADB
client discovered from the running processes and registered install paths.
It reads the Android package list on connected virtual devices and reports
recognized PUBG Mobile installations, with a manual rescan button and ADB
diagnostics when no device or package is found. When GameLoop is
closed, it checks Windows uninstall records and GameLoop's cached game icons;
cached-icon detections are labeled as potentially stale.
At startup, it also searches known GameLoop registry and install locations for
configuration candidates, reporting setting names without displaying stored
values. Its PUBG profile page offers selectable emulator resolutions (including
4:3 tablet sizes), DPI, graphics quality, and FPS targets. Applying a profile
requires GameLoop to be closed; the app backs up six DWORD registry values,
writes the selections, and reads them back. Users can also create and select
multiple timestamped backups. Restoring a backup first saves the current
values and attempts rollback if restoration fails. Backups cover these six
settings only, not the entire emulator or game.

The registry mappings and game launch arguments may behave differently in
different GameLoop builds, including beta releases. A successful registry
readback verifies only stored values, not that GameLoop or PUBG applied them.
Check the settings and game launch manually. FPS targets can be clamped or
ignored and do not guarantee the in-game frame rate.

The 30-second system benchmark records CPU and RAM samples in CSV files under
`%LOCALAPPDATA%\PUBGPerformanceToolkit\Benchmarks`. It does not measure game
FPS, GPU utilization, temperatures, or frame times. GameLoop backups are kept
under `%LOCALAPPDATA%\PUBGPerformanceToolkit\GameLoopBackups`.

The optional Windows High Performance power plan can increase power consumption
and heat without improving FPS. It is only activated if already available and
after confirmation. The previous active plan is saved in
`%LOCALAPPDATA%\PUBGPerformanceToolkit\power-plan-backup.txt` and can be
restored from the app. No plan is created or deleted.

The launcher is detected from GameLoop's registered installation paths.
Current installations using `GameLoop.exe` are supported alongside older
`AppMarket.exe` builds; if automatic detection fails, select the GameLoop
executable manually.

## Download and run

Download the Windows x64 ZIP from the repository's Releases page, extract both
executables into the same folder, then run `GameOfDOSTLAR.exe`.
Keep `GameOfDOSTLAR.Updater.exe` beside the app so future updates can be installed.
The self-contained build includes the .NET runtime; no separate runtime
installation is needed.

## Updates

The app checks the latest GitHub release at startup and every four hours.
To publish a release, push a semantic-version tag such as `v1.0.1`. The
Windows workflow builds the app and updater, creates a ZIP, generates a
SHA-256 manifest, and publishes both files as release assets.
Rerunning the workflow leaves an immutable release's existing assets unchanged.
If an immutable release is incomplete or needs changes, publish a new tag.

The updater downloads only from this repository's GitHub release, verifies the
package digest, keeps a backup of replaced executables, and asks before
installing. The repository must be public for unauthenticated update checks.
Do not put access tokens or signing keys in the app or source repository.

## Build locally

```powershell
dotnet publish PUBG-Performance-Toolkit.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
dotnet publish Updater/PUBG-Performance-Toolkit.Updater.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
dotnet run --project tests/Checks/Checks.csproj -c Release
```

The app does not modify PUBG files. GameLoop settings and the Windows power
plan change only when the user confirms an action or restores a backup.
