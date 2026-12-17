# TechLogManager

Lists, downloads and deletes the logs of a 2027 FRC robot (Systemcore) and of the Driver Station, and crops and merges
`.wpilog` files:

| Type          | What                                                  | Where                                                          |
|---------------|-------------------------------------------------------|----------------------------------------------------------------|
| wpilog        | WPILib data logs (`*.wpilog`)                         | `/home/systemcore/logs` and `/U/logs` (USB stick) on the robot |
| hoot          | CTRE logs (`*.hoot`)                                  | same folders, one subfolder per session                        |
| limelight     | Limelight recordings (video, manifest)                | each Limelight listed in `/home/systemcore/limelights.json`    |
| driverstation | Logs of the 2027 Driver Station (`FIRST_DS_*.wpilog`) | the computer that runs the Driver Station                      |

There is a desktop app (`TechLogManager`) and a command line version (`tlm`), which is also an
[MCP server](#mcp-server-ai-agents) for AI agents.

## Download

From the [latest release](https://github.com/team3990/TechLogManager/releases/latest) (after v2.1.0, .NET is included):

| OS                    | File                                           |
|-----------------------|------------------------------------------------|
| Windows               | `TechLogManager-win-Setup.exe`                 |
| macOS (Apple silicon) | `TechLogManager-osx-arm64-Setup.pkg`           |
| Linux                 | `TechLogManager.AppImage` (make it executable) |

On Windows, the installer also creates shortcuts in the Start menu and on the desktop.

The `tlm` command is included:

- **Windows**: the installer adds it to your PATH (only for your user), and uninstalling removes it.
- **macOS and Linux**: start the app once, it creates the link `~/.local/bin/tlm`. If this folder is not in your PATH, it
  is added to the configuration of your shells (bash, zsh, fish, ksh, tcsh... the ones listed in `/etc/shells`). If you
  uninstall the app, delete the link.

Open a new terminal to use it. On some Linux distributions, you have to log in again.
For a Linux computer without the app, there is also `tlm-linux-x64.tar.gz`.

When there is internet, the desktop app looks for a new version when it starts and proposes it in a corner of the
window. **Update** downloads it, then it is installed when you close the app. **Discard** hides it until the next start.

## Desktop app

1. Open the settings and set the logs repo location (where downloads go) and, if needed, the robot address
   (default `robot.local`, `172.26.0.1` over USB on Windows).
2. Pick the log types and click **Discover Logs**.
3. Download or delete logs, one by one, the selected ones, or all the visible ones. Downloads go to
   `{repo location}/{folder name}`. The folder name is the date and time of the last discovery, unless you type your own:
   press Enter or click **Apply**, and the icon beside it becomes a green check mark. **Update** (or an empty name) goes
   back to the current date and time. Deleting asks for confirmation, it cannot be undone.

The Driver Station logs are hidden by default because there are many small ones: check **Driver Station logs** in the
**Filter** menu to see them. They are found only if the Driver Station runs on this computer, even without the robot.

### Share logs in a zip file

**Zip Logs** asks which logs you want (types, all logs or only some matches, event), then where to save the zip file:

- **The discovered logs**: they are downloaded to the usual folder first, then zipped. The filter of the list does not
  matter here: the Driver Station logs are included by default, even if the list hides them.
- **A folder of logs already downloaded**: no robot needed, for example at the hotel after a **Download All** in the pit.
  The last folder is proposed. Pick the logs repo location itself to search all the downloads, a log that is there several
  times is only added once.

## Command line

```shell
tlm list                                  # every log, newest first
tlm list --source wpilog,hoot --json      # only some types, as JSON
tlm list --matches                        # only logs recorded during FMS matches
tlm list --event BCVI                     # only logs of an event
tlm list --source driverstation           # Driver Station logs of this computer (never included by default)
tlm download --match BCVI_Q15 --all       # every log of a match (or just Q15, for any event)
tlm download --latest 3 --source wpilog   # the 3 newest wpilogs
tlm download WPILIB_20261005_184314.wpilog --dest ./logs
tlm delete --all --source hoot            # prints what would be deleted
tlm delete --all --source hoot --yes      # actually deletes
```

The match is found in the name of the log or of the folder that contains it (`{event}_{P|Q|E}{number}`, for practice,
qualification and elimination matches).

Common options: `--host` (robot address), `--json`. Run `tlm --help` or `tlm <command> --help` for everything.

`tlm` uses the same settings as the desktop app: without `--dest`, downloads go to
`{repo location}/{yyyy-MM-dd-HH'h'mm}`.

Exit codes: `0` success, `1` something failed (connection, a log type could not be listed, a download/delete failed),
`2` invalid usage (nothing selected, unknown log name, `delete` without `--yes`).

### Crop and merge

These commands work on `.wpilog` files already on the computer, from 2026 and 2027 robots. They replace
[logUtils](https://github.com/team3990/logUtils).

```shell
tlm crop log1.wpilog log2.wpilog          # keeps only the match, in log1-cropped.wpilog and log2-cropped.wpilog
tlm crop quals --start-pad 3000           # every qualification match of the current folder, 3 s before the match
tlm merge quals -o all-quals.wpilog       # one log with every qualification match, cropped
tlm merge a.wpilog b.wpilog -o ab.wpilog --no-crop
```

- The log must say when the robot was enabled. In 2027, this is the case by default with `DataLogManager.start()`, DogLog
  and AdvantageKit, but WPILib's `Telemetry` alone does not write any log file. If the robot code calls
  `DataLogManager.logNetworkTables(false)`, it also needs `DriverStation.startDataLog(DataLogManager.getLog())`, or
  `withCaptureDs(true)` with DogLog.
- The match goes from the first time the robot is enabled until it stays disabled for 20 s. By default, 5 s are kept
  before and after (`--start-pad`, `--end-pad`, in milliseconds).
- Files can be names, patterns (`*_Q*.wpilog`), or `practice`, `quals`, `elims` (`!quals` for everything else; in bash,
  write `'!quals'`).
- The original logs are never modified. In a merged log, the `logname` entry has the name of the current log.

## MCP server (AI agents)

`tlm mcp` is a local (stdio) [MCP](https://modelcontextprotocol.io) server: an AI agent on this computer can list and
download the robot's logs, and crop and merge local ones. It cannot delete them.

For Claude Code:

```shell
claude mcp add --scope user techlogmanager -- tlm mcp
```

For the clients configured with a JSON file (they may need the full path of `tlm`, see `which tlm` or `where tlm`):

```json
{
  "mcpServers": {
    "techlogmanager": { "command": "tlm", "args": ["mcp"] }
  }
}
```

| Tool            | What it does                                                                              |
|-----------------|-------------------------------------------------------------------------------------------|
| `list_logs`     | Lists the logs (size, date, match, location), filtered by type, event, match, N newest     |
| `download_logs` | Downloads logs by name, the N newest, or all, with the same filters; returns the paths     |
| `crop_logs`     | Keeps only the match of local `.wpilog` files                                             |
| `merge_logs`    | Puts local `.wpilog` files one after the other in a new one                               |
| `get_info`      | Settings, log types, where they are on the robot and how downloaded files are organized    |
| `get_cli_help`  | Help of the `tlm` command line tool                                                       |

It uses the same settings as the desktop app. The robot address and the destination can also be given in each call, and
`tlm mcp --host <host>` changes the default address.

An agent that can also run shell commands could still run `tlm delete` itself: the MCP server only limits its own tools.

### Review the logs with an AI agent

TechLogManager gets the logs, but does not analyze them. For that, we recommend
[wpilog-mcp](https://github.com/TripleHelixProgramming/wpilog-mcp), a free MCP server made by FRC team 2363 (Triple
Helix): battery, motor currents, swerve, CAN bus, vision... With both servers, you can ask for example:

> Download the logs of BCVI Q15 from the robot and tell me if we had battery problems.

1. Install it: as a [VS Code extension](https://marketplace.visualstudio.com/items?itemName=TripleHelixProgramming.wpilog-analyzer),
   or [without VS Code](https://github.com/TripleHelixProgramming/wpilog-mcp/blob/main/doc/STANDALONE.md). It needs
   Java 17 or newer, which WPILib includes.
2. Set its log directory to the logs repo location of TechLogManager (`logdir` in `~/.wpilog-mcp/servers.yaml`, or
   **Log Directory** in the settings of the extension). It also searches the subfolders.
3. Add it to your agent next to `tlm mcp`, as explained in its documentation.

It reads `.wpilog` files, not `.hoot` ones. We tested version 0.9.1: with 2027 logs, it does not find when auto and
teleop start, and you often have to tell the agent the names of the entries to look at. Check the important conclusions
in AdvantageScope.

## Downloaded files

```
{dest}/wpilog/WPILIB_20261005_184314.wpilog
{dest}/hoot/2026-10-06_19-08-23.hoot
{dest}/driverstation/FIRST_DS_20261216_183034.wpilog
{dest}/limelight/{limelight}/{recording}/video.avi, manifest.jsonl, bootlog.txt.gz
```

If the robot and its USB stick both have a log with the same name, the second one is named `..._2`.

## Publishing a version

```shell
git tag v3.1.0
git push origin v3.1.0
```

The [Release workflow](.github/workflows/release.yml) tests, builds and signs the installers, then publishes the release:
the installed apps propose it at their next start. A tag like `v3.1.0-beta.1` makes a pre-release, which they ignore.
To only try the installers, run the workflow by hand in the
[Actions tab](https://github.com/team3990/TechLogManager/actions/workflows/release.yml): nothing is published.

The macOS signing secrets listed at the top of the workflow have to be set once in the settings of the repository.

## Building

Requires the .NET 11 SDK.

```shell
dotnet build TechLogManager.slnx
dotnet test --solution TechLogManager.slnx
dotnet run --project src/TechLogManager       # desktop app
dotnet run --project src/TechLogManager.Cli -- list
```
