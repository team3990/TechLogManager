# TechLogManager

Tool for FRC team 3990 to list, download and delete robot logs from a **2027 Systemcore** robot (no roboRIO support) and
the logs of the 2027 Driver Station, and to crop and merge local .wpilog files.
Desktop app (Avalonia) + CLI (`tlm`) + MCP server (`tlm mcp`), all thin layers over a shared core library. .NET 11.

The previous version (roboRIO + Driver Station logs, SCP, GUI only, releases up to v2.1.0) is in the `old` tag. Do
not reuse its `DownloadAll` helpers: the hoot one deletes the logs, the Driver Station one never worked.

**Every feature that reads the content of logs must work with both 2026 and 2027 logs** (the robot connection is 2027
only). The entry names and types changed, see "Content of .wpilog files". Test with both.

## Layout

```
TechLogManager.slnx
src/TechLogManager.Core/      all the logic, no UI dependency
  LogManager.cs               facade used by the GUI, the CLI and the MCP server: Connect, List, Download, Delete
  LogSelection.cs             names / filter / latest selection, shared by the CLI and the MCP server
  LogFilter.cs                matches only / event / match / match type filter (e.g. Q15 or BCVI_Q15), used by LogSelection
  RobotConnection.cs          SFTP (SSH.NET) to the Systemcore, user/password systemcore/systemcore
  RobotCommands.cs            commands on the robot: deletes many files at once, compresses downloads
  TerminalCommand.cs          makes the installed tlm available in the terminals (PATH or link)
  ShellProfiles.cs            adds ~/.local/bin to the PATH of the shells (Linux, macOS)
  RobotLogs.cs                .wpilog and .hoot files in /home/systemcore/logs and /U/logs
  Limelight.cs                Limelight recordings over HTTP (port 5807)
  DownloadedLogs.cs           finds the logs already downloaded in a folder, and writes zip files to share them
  DriverStationLogs.cs        logs of the 2027 Driver Station, on this computer
  LogFileNames.cs             dates / match info parsed from file names
  WpilogFile.cs               reads and writes .wpilog records
  EnabledPeriod.cs            finds when the robot was enabled for the match, in 2026 and 2027 logs
  WpilogEditor.cs             crop and merge (replaces the team's logUtils Python scripts)
  LocalLogs.cs                finds local logs from patterns / match types, for crop and merge
  Display.cs                  format of the dates and numbers shown to people
  LocalFile.cs                writes downloads to *.part, then renames them
  LogEntry.cs                 LogEntry record, LogSource / MatchType enums, default sources, MatchInfo
  SettingsManager.cs          %AppData%/TechLogManager/settings.json (RobotHost, RepositoryLocation), shared by GUI, CLI and MCP
src/TechLogManager/           Avalonia GUI (MainWindow, SettingsWindow, ZipWindow); Utils.cs has GUI-only helpers
  Updater.cs, UpdatePopup     proposes, downloads and installs the new versions (Velopack)
src/TechLogManager.Cli/       System.CommandLine CLI, assembly name "tlm"
  McpLogServer.cs             MCP server over stdio ('tlm mcp', ModelContextProtocol.Core package)
tests/TechLogManager.Core.Tests/  xunit.v3 tests (file name parsing, unique names, selection and filter, crop and merge, Limelight with a fake HTTP handler)
tests/TechLogManager.Cli.Tests/   MCP server tests, with a real MCP client over in-memory pipes
Directory.Build.props         version of every project, replaced by the release workflow
packaging/                    icons for the Linux and macOS packages
.github/workflows/release.yml installers for every OS, published as a GitHub release when a v* tag is pushed
global.json                   makes `dotnet test` use Microsoft.Testing.Platform (required by xunit.v3)
logsSample/                   real sample logs, NOT committed (gitignored); used by a test if present
```

## Commands

```shell
dotnet build TechLogManager.slnx
dotnet test --solution TechLogManager.slnx
dotnet run --project src/TechLogManager.Cli -- list --json
```

## Log sources and conventions

- **wpilog**: WPILib `DataLogManager`, names are `WPILIB_yyyyMMdd_HHmmss.wpilog`, or
  `WPILIB_yyyyMMdd_HHmmss_{event}_{P|Q|E}{match}.wpilog` when the FMS is connected. The date is **UTC**.
  `WPILIB_TBD_*.wpilog` files (DS not connected yet / still recording) are skipped. Before 2027 the prefix was `FRC_`,
  it is accepted too.
- **hoot**: CTRE, `{session start}/yyyy-MM-dd_HH-mm-ss.hoot` (one subfolder per session). The date is the robot's
  **local time**; it is parsed with this computer's time zone. The file header also has the UTC Unix time at
  offset 0x48 (undocumented, used only by a test to check the parsing).
  Sometimes CTRE writes the UTC time instead (3 of 144 real logs): the log would then be modified before it starts, which
  is how `TryParseHoot` detects it. This only works west of Greenwich. Some hoot logs are empty on the robot (0 bytes).
  During a match, CTRE puts the event and match at the start of the file name and names the session folder after the
  match (on Systemcore since Phoenix 26.70.0-alpha-2, see https://api.ctr-electronics.com/changelog). The exact
  separators are not documented and we have no real sample yet, so the date is accepted anywhere in the name.
- **limelight**: the robot code writes the Limelight names to `/home/systemcore/limelights.json`
  (JSON array of host names without `.local`). Endpoints on `http://{name}.local:5807`: `GET /videolist`,
  `GET /recording/{name}.avi` (+ `_manifest.jsonl`, `_bootlog.txt.gz`), `DELETE /delete-video?name={name}`.
  These are undocumented, but the Systemcore runs the same server (`visionserver`), where they were checked:
  - **The answer is always `200 OK`**: a missing file is the text `File not found` without a content type, and a delete
    says it worked even if nothing was deleted. So `DeleteAsync` lists the recordings again to check.
  - The web page of the Limelight deletes with the name without `.avi`. `DeleteAsync` tries it first, then with `.avi`.
  - Cameras plugged into the Systemcore are named `limelightsc0` to `limelightsc3` in LimelightLib. These names do not
    exist on the network: their servers are on the robot, on ports 5807, 5817, 5827 and 5837.
  - Not tested: listing and deleting a real recording, which needs a real Limelight. The Systemcore does not record
    (alpha17: "Video recorder not available"), even with a USB camera and the rewind enabled.
- **driverStation**: `FIRST_DS_yyyyMMdd_HHmmss.wpilog` (UTC), written by the 2027 Driver Station on the computer it runs
  on, one per connection to a robot. Documented in the `docs` folder of
  https://github.com/wpilibsuite/FirstDriverStation-Public.
  - Folder, checked on the 3 systems (macOS with alpha-8): `~/.local/share/FIRSTDriverStation/Logs` on Linux,
    `C:\Users\Public\Documents\FIRSTDriverStation\Logs` on Windows, and
    `~/Library/Application Support/org.wpilib.firstdriverstation/Logs` on macOS. The documentation says `~/.firstds` for
    Linux and macOS, which is wrong: we look there too.
  - To have a log without a robot: `robotpy sim --nogui --ds-socket` (2027), with the Driver Station on the same computer.
  - During a match, `{FMS|TIMED}_{event}_{type}_{num}({replay})` is before the date, or after it in newer versions (their
    issue 122). We have no real sample and the format of `{type}` is not documented, so letters, words and numbers are
    accepted. `TIMED` is a practice match without FMS: it has no match info, like in the WPILib logs.
  - **Only listed when asked**: the filter of the GUI is off by default, and the CLI and the MCP server need the source
    (`LogSources.Default`), even to select a log by name. So `delete --all` cannot delete them by surprise. The zip
    window includes them by default.
  - The robot is not needed: `LogManager.ConnectAndListAsync` only connects if another source is asked, and still lists
    them if the connection fails. No log on this computer is not an error.
  - The one being recorded (modified less than 30 s ago, or open on Windows) can be downloaded but not deleted.
- **Match info**: `LogFileNames.FindMatch` looks for `{EVENT}_{P|Q|E}{number}` in the file name, then in its folders (up to
  the log folder), for every log type. Only upper case events with a letter, to avoid false positives (`test_P1`, dates).
- Dates in `LogEntry` are UTC `DateTimeOffset`s (file modification time if the name has no date); displayed in local time.
- If a log type (or a single Limelight) fails to list, the others are still listed (`ListResult.Errors`).
- `LogEntry.Name` is unique (it selects logs in the CLI and is the local file name): `LogManager.MakeNamesUnique` adds
  `_2` to a log that is both in the internal storage and on the USB stick. `RemotePath` keeps the real path.
- Downloads go to `{dest}/wpilog/`, `{dest}/hoot/`, `{dest}/driverstation/`, `{dest}/limelight/{limelight}/{recording}/`.
  Files are written to `*.part` then renamed, so an interrupted download never looks complete.
- **Downloads**: 3 at the same time from the robot, 1 per Limelight, all in parallel. Files over 1 MB are compressed by
  the robot (`nice gzip -1`). Measured on a real Systemcore, 3 logs at the same time:

  | | SFTP | Compressed |
  |---|---|---|
  | Ethernet through the radio (100 Mb/s), `.wpilog` | 12 MB/s | 87 MB/s |
  | Ethernet through the radio (100 Mb/s), `.hoot` | 12 MB/s | 15 to 19 MB/s |
  | Wi-Fi of the Systemcore (next to it), `.wpilog` | 9 MB/s | 84 MB/s |
  | Wi-Fi of the Systemcore (next to it), `.hoot` | 9 MB/s | 13 MB/s |
  | USB cable (USB 2.0), `.wpilog` | 11 MB/s | 72 to 84 MB/s |
  | USB cable (USB 2.0), `.hoot` | 19 MB/s | 15 to 16 MB/s |

  Hoot logs only become 1.7 times smaller, and one core compresses 8 to 11 MB/s of them. So a single one is slower than
  with SFTP (3 times over USB: 23 MB/s). They are compressed anyway, because it helps the long downloads: many logs over
  the radio or the Wi-Fi.
- **Deletes**: one `rm` for up to 100 files, then the script checks which ones are still there, and `rmdir`s the session
  folders (it refuses the ones that are not empty). Paths go through `RobotCommands.Quote`, never directly in a command.
  On a real Systemcore, 281 logs (4.4 GB) were deleted in 1.5 s.
- If the robot refuses commands, or has no `gzip` or `nice`, everything falls back to SFTP, one delete at a time. The
  Systemcore accepts them (Limelight OS 2027.0.0-alpha17: bash, with the BusyBox tools, so no `stat` for example).
- The `finished` callbacks of `DownloadManyAsync` and `DeleteManyAsync` must stay on the calling thread for the GUI: no
  `Parallel.ForEachAsync` or `ConfigureAwait(false)` there.
- The robot is often turned off during a transfer. SFTP answers time out after 15 s, then the connection is closed so
  the next logs fail right away; Limelight requests time out after 10 s.
- `HttpClient` timeouts are `OperationCanceledException`s: to tell them from a real cancellation, catch with
  `when (!ct.IsCancellationRequested)`, not `when (ex is not OperationCanceledException)`.
- Deleting the last hoot file of a session also deletes its (empty) session folder.

## Content of .wpilog files

- **When the robot is enabled** (`EnabledPeriod`), by priority when a log has several:
  - 2027: `NT:/DriverStation/ControlWord`, type `struct:ControlWord`. It is a bit-field, the position of `enabled` is
    read from the schema in the log because it could change.
  - 2026: `DS:enabled` (`DriverStation.startDataLog`, or DogLog `withCaptureDs`) or `/DriverStation/Enabled`
    (AdvantageKit), then bit 0 of `NT:/FMSInfo/FMSControlData`.
  - 2026, last choice: DogLog's `/Robot/SystemStats/RSLState`. It blinks when enabled, so it is up to half a second off.
    The BCVI logs only have this one. It can also be off from the start (a real log of a robot that was never enabled),
    so it counts only after it was on once.
  - Driver Station logs: bit 0 of `ControlWord`, in the protobuf `DS:/Dscomm/Control/Robot/ControlData`.
- Driver Station logs begin with the current values, which are **older than their start records**: `WpilogEditor.Crop`
  keeps them.
- **What the 2027 logging libraries write by default**, from robot programs run in simulation (December 2026, WPILib
  alpha-8, DogLog 2027.5.0, AdvantageKit alpha-7):

  | Robot code | Enabled state in the log |
  |---|---|
  | `Telemetry` only | no log file at all |
  | `DataLogManager.start()`, with `Telemetry` or Epilogue | `NT:/DriverStation/ControlWord` |
  | DogLog, default options (starts `DataLogManager`) | `NT:/DriverStation/ControlWord` |
  | The same + `DriverStation.startDataLog` or DogLog `withCaptureDs(true)` (off by default) | also `DS:controlWord` |
  | `logNetworkTables(false)` | nothing, or one useless record if it is called after `start()` |
  | `logNetworkTables(false)` + `startDataLog` | `DS:controlWord` |
  | AdvantageKit `WPILOGWriter` | `/DriverStation/Enabled`, and the mode in `/DriverStation/RobotMode` |

  So unlike 2026, no option is needed, unless NetworkTables logging is turned off. The battery voltage is only there by
  default with AdvantageKit.
- In the real 2027 logs, the robot is disabled 7 to 9 s into auto and stays so until teleop (about 15 s later).
- The robot is disabled between auto and teleop: only 20 s without being enabled is the end of the match.
- Records are **not** in timestamp order (up to 1.5 s late, 35 s in 2027 logs): never stop at the first late one.
- Other 2027 changes seen in the logs: `SwerveModuleState` is now `SwerveModuleVelocity`, `ChassisSpeeds` is now
  `ChassisVelocities`, and the telemetry is in `NT:/Telemetry/...` instead of `/Robot/...`.
- Cropped logs were compared with logUtils' output: identical when the log only has `RSLState`.
- The MCP merge tool does not replace existing files (an agent could pick any path), the CLI does.

## GUI behaviour

- One operation at a time (`MainWindow.SetBusy`): a discovery replaces the connection used by downloads and deletes.
- `RunOnLogs` runs every download / delete, single or bulk, updates the progress after each log, and returns the failures, shown in one dialog at the end.
- **Zip Logs** only exists in the GUI. The logs of the robot are downloaded to the usual folder (kept there, not in a
  temporary folder: `/tmp` can be in memory) and then zipped. If some downloads fail, the zip has the others and the dialog
  says so. The zip is organized like the downloads. In its entries, `LogEntry.RemotePath` is a local path.
- In a radio button group, `IsCheckedChanged` of the new button comes before the old one is unchecked.
- **Folder name**: a date chosen by the app is replaced at each discovery, a name typed by the user never is. It is
  applied when the user is done (Enter, Apply button, focus lost), never while typing. The icon in the text box tells if
  it is applied, and a refused name blocks the downloads instead of using another folder.
- Deleting always asks for confirmation.
- Opening the settings must not close the connection (the discovered logs still need it).
- The app is a `WinExe`, or Windows would open a terminal with it. So on Windows its console output is not visible.

## Updates

- Asked behaviour: check the internet, then GitHub; propose the update in a popup that does not get in the way, with
  **Discard and Update buttons of the same size**; download only after a click on Update, install when the app closes.
- **Only the GUI talks about updates.** `tlm` and the MCP server must not: AI agents would keep telling the user.
- An update problem must never prevent the app from starting: `Updater.CheckAsync` creates the `UpdateManager` and
  catches everything. `VelopackApp.Build().Run()` has to stay first in `Main`.
- Being on a network does not mean internet (robot network): `Updater` tries to connect to the update server, for 5 s.
- If the app is killed between the download and the installation, Velopack installs the update at the next start.
- On macOS the update is not silent: the `.pkg` installs the app for all users, owned by root, and Velopack then asks
  for the administrator permission (its own dialog, then the password). In silent mode it is not allowed to, and the
  update failed without a message (beta 2 to beta 3). After that update, the app belongs to the user who updated it.
- `UpdateManager.IsInstalled` is false when run from an IDE or `dotnet run`: there is no popup.
- macOS is Apple silicon only (`osx-arm64`): Intel Macs are not supported, do not add `osx-x64` back.
- On macOS the GUI and `tlm` are published as single files (`matrix.publish` in the release workflow). Otherwise the
  signatures of the `.dll` files are extended attributes, which the update packages lose: the updated app was "not
  signed at all" (beta 2). Only the `.dylib` files stay apart, they are signed inside.
- macOS signing uses a Developer ID Application and a Developer ID Installer certificate, in the secrets listed in the
  release workflow. They expire on 2028-01-16. Notarization can take more than 20 minutes.
- Windows shortcuts (Start menu and desktop) are made by Velopack: `--shortcuts` in the release workflow.
- `tlm` is in every package (same folder as the GUI, so both must use the same versions of shared packages).
- `VPK_VERSION` in the workflow must be the version of the Velopack package. Never change the `--packId`, the channels
  or the macOS `--bundleId`: the installed apps would not find their updates any more.

To test an update without publishing, build two versions that look for updates on this computer (bash, Git Bash on
Windows; on macOS use `osx-arm64` for both the runtime and the channel, `packaging/icon.icns` and the single-file options; on Windows `win-x64`,
channel `win`, `TechLogManager.exe` and `src/TechLogManager/Assets/icon.ico`; on Linux `mksquashfs` is needed):

```shell
export DOTNET_ROLL_FORWARD=Major
dotnet tool install vpk --version 1.2.161 --tool-path /tmp/tlmtest/vpk
for v in 3.0.0 3.1.0; do
  dotnet publish src/TechLogManager -c Release -r linux-x64 --self-contained -p:Version=$v \
    -p:UpdateSource=http://localhost:8391/ -o /tmp/tlmtest/app-$v
  /tmp/tlmtest/vpk/vpk pack --packId TechLogManager --packTitle "TechLogManager" --packVersion $v \
    --packDir /tmp/tlmtest/app-$v --mainExe TechLogManager --icon packaging/icon.png \
    --runtime linux-x64 --channel linux --delta None --outputDir /tmp/tlmtest/$v
done
python3 -m http.server 8391 --bind 127.0.0.1 --directory /tmp/tlmtest/3.1.0   # then install and start 3.0.0
```

The downloaded updates are cached (`/var/tmp/velopack` on Linux, `~/Library/Caches/velopack` on macOS, `packages` in the
installation folder on Windows): delete them to start a test again, or the old version updates itself when it starts.

## The tlm command in the terminals

`TerminalCommand`, used by the GUI because Velopack only has installation hooks on Windows:

- **Windows**: the install and uninstall hooks change the PATH of the user, in the registry (never the one of the
  computer). `Environment.SetEnvironmentVariable` would break the PATHs that contain variables like `%USERPROFILE%`.
- **Linux**: the GUI links `~/.local/bin/tlm` to the AppImage at each start. The AppImage always runs the GUI program,
  which replaces itself by tlm (`execv`) if it was started with that name (`ARGV0`). This must stay first in `Main`.
- **macOS**: the GUI links `~/.local/bin/tlm` to the tlm of the `.app`.
- **Linux and macOS** (`ShellProfiles`): never assume a shell. When the link is created, `~/.local/bin` is added to the
  configuration of every shell of `/etc/shells` that has a configuration file, and of the user's shell (`$SHELL`) even if
  it has none. Nothing changes if the folder is in the PATH, or if a file of that shell already adds it. Only mentioning
  it is not enough: programs installed there and the comments of Oh My Zsh do. Only done once, so that the user can
  remove it. The lines were tested with the real bash, zsh, fish, tcsh, dash and mksh.
- A `tlm` that does not come from this app is never replaced. Inside an AppImage, `Environment.ProcessPath` is temporary:
  use `TerminalCommand.CurrentPath`.
- Tested with a real AppImage and on macOS. The Windows part was never run.

## MCP server

- **No delete tool**: the user asked for every feature except deleting logs. A test checks the list of tools.
- It is in the CLI project so there is only one executable, and `get_cli_help` can return the real help.
- stdout is the protocol: never write to it from anything `tlm mcp` runs (logs go to stderr).
- Each tool call opens its own connection (calls can run in parallel and the robot can be turned off between two).
- Only the message of `McpException`s reaches the client, other exceptions become "An error occurred invoking ...".
- Downloads send progress notifications, because some clients give up on a silent tool call.
- A relative destination is refused: the client chooses the working directory of the server.
- **Analysis is left to [wpilog-mcp](https://github.com/TripleHelixProgramming/wpilog-mcp)** (decided in #15): it is
  recommended in the README and in the server's instructions, not bundled (Java, its own installer and updates) and not
  forked. Agents should only mention it when the user wants a log analyzed.

## Using the CLI to get logs (for AI agents)

If the `techlogmanager` MCP server is configured, use its tools instead.


stdout only has the result (use `--json`), progress and errors go to stderr.
Exit codes: 0 ok, 1 failure, 2 invalid usage (nothing selected, unknown name, `delete` without `--yes`).

```shell
tlm list --json                                # what is on the robot, newest first
tlm list --matches --source wpilog --json      # FMS match logs only
tlm list --match BCVI_Q15 --json               # every log of a match (--event BCVI for an event)
tlm list --source driverstation --json         # Driver Station logs of this computer, without the robot
tlm download --latest 2 --source wpilog --dest <dir> --json   # prints the local paths
tlm download <name> <name> --dest <dir>
```

- Default host is `robot.local` (or the GUI setting); `--host` accepts `host` or `host:port`.
  Over USB the Systemcore is `172.26.0.1` (Windows) / `172.27.0.1` (Linux/macOS).
- The computer must be on the robot's network; if `tlm` cannot connect, say so instead of retrying.
- **Never run `tlm delete ... --yes` unless the user explicitly asked to delete those logs.**
- `tlm crop` and `tlm merge` work on local files, without the robot. For analysis (statistics, battery, ...), use
  wpilog-mcp. Version 0.9.1 reads 2026 and 2027 logs, but in 2027 logs the entries often have to be named explicitly, and
  it does not find the match phases.

## Testing with a real robot

- Over an Ethernet cable, nothing may give an address to the computer. The robot is `10.TE.AM.2`: use a manual address like
  `10.TE.AM.200/24`. `robot.local` then works.
- To get logs without moving the robot, deploy a program that has no motors. The `.wpilog` stays `WPILIB_TBD_` until a
  Driver Station connects.
- The clock of the robot can be wrong when it has no internet.
- A USB stick (FAT32) is mounted on `/U` when it is plugged in, but the robot code only logs on it after a restart.
- The event and match set by hand in the Driver Station are saved in the logs (`NT:/DriverStation/EventName`), but not in
  the file names: that still needs a real FMS.
- The Systemcore has its own Wi-Fi network, where it is `172.30.0.1`.
- Not tested yet: a real Limelight, and the names of the hoot logs of a match.

## Testing without a robot

The server below refuses commands, so it only tests the SFTP fallback. To test `RobotCommands`, use a server that runs
them (e.g. `asyncssh` with a `process_factory`) **in a sandbox** like `bwrap`: they contain real `rm`s.

Any SFTP server works if it exposes `/home/systemcore/logs` and accepts systemcore/systemcore. For example the
`sftpserver` Python package (`pip install sftpserver`), run from a folder containing `home/systemcore/logs/...`:
`sftpserver --host 127.0.0.1 --port 3373 --keyfile <rsa key>`, then `tlm --host 127.0.0.1:3373 list`.

Limelights can be faked with an HTTP proxy that answers the requests to `http://{name}.local:5807`: `HttpClient` uses
the `http_proxy` environment variable. The GUI can be driven without a display with the `Avalonia.Headless` package.
Set `XDG_CONFIG_HOME` (Linux) to use other settings than the real ones, and `XDG_DATA_HOME` to use another folder of
Driver Station logs (`$XDG_DATA_HOME/FIRSTDriverStation/Logs`): always do it to test deleting them. On macOS, set both
`HOME` (shell files, `tlm` link) and `CFFIXED_USER_HOME` (settings, Driver Station logs): `HOME` alone is not enough.

## Code style

- The app is in English. Dates and numbers shown to people (GUI and `tlm` tables) always go through `Display`:
  `2026-12-31` and `12 345,6`, whatever the OS settings. JSON, file names and folder names keep the standard formats, and
  are written and read with `InvariantCulture`.
- File-scoped namespace `TechLogManager` everywhere (CLI: `TechLogManager.Cli`), nullable enabled, implicit usings.
- Core reports progress through the `Action<string> log` given to `LogManager` (GUI: console, CLI and MCP: stderr), never
  writes to stdout.
- Keep UI code out of Core; the GUI, CLI and MCP server must stay thin.
