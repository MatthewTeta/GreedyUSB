# GreedyUSB

Plug in a USB drive, get a backup. GreedyUSB is a Windows service that automatically mirrors
removable drives to a local folder the moment they are connected, plus a tray icon for status,
control and settings.

It is built to stay out of the way: it reads the drive only, copies incrementally at background
priority, and lets go the instant you ask Windows to eject.

## Features

- **Automatic** – backs up a drive when it is plugged in; no clicks needed.
- **Incremental** – only new or changed files are copied; interrupted backups resume next time.
- **Never writes to the drive** – source files are opened read-only.
- **Eject-safe** – "Safely Remove Hardware" works mid-backup; the copy is cancelled and handles released.
- **Previous versions** – changed files are moved to a `_versions` folder instead of being overwritten.
- **Nothing is deleted** – files removed from the drive stay in the backup.
- **Whitelist / blacklist** – choose drives by label, volume serial, hardware serial, model or letter.
- **`.gitignore`-style exclusions** – skip junk and system folders.
- **Free-space guard** – stops before the destination disk fills up.
- **Tray app** – status, notifications, back up now / cancel / pause, settings editor.

## Requirements

- Windows 10 / 11, x64
- [.NET 10 SDK](https://dotnet.microsoft.com/download) to build
- .NET 10 runtime on the target machine (or build with `-SelfContained`)

## Install

Download a zip from the [releases page](https://github.com/MatthewTeta/GreedyUSB/releases),
extract it and run `.\scripts\install.ps1` from an elevated PowerShell. The plain zip needs the
[.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0); the
`self-contained` zip bundles it.

Or build from source:

```powershell
git clone https://github.com/MatthewTeta/GreedyUSB.git
cd GreedyUSB
.\scripts\build.ps1                  # build, test, publish to .\publish
.\scripts\install.ps1                # elevated: installs to Program Files, registers + starts service, tray at logon
```

`build.ps1` options: `-SelfContained` (bundle the .NET runtime), `-SkipTests`, `-Configuration`.

Re-run both scripts to upgrade. To remove:

```powershell
.\scripts\uninstall.ps1              # elevated; add -RemoveData to also delete config, state and logs
```

Backups are never deleted by the uninstaller.

## Usage

After install the service runs as LocalSystem and the tray icon starts at logon. Plug in a drive
and it is mirrored to `<BackupRoot>\<Label> [<VolumeSerial>]\` (default root `D:\GreedyUSB`).

Right-click the tray icon to back up now, cancel, pause, open the backup folder or edit settings.

## Configuration

Edit via the tray settings dialog; the service owns the file
(`%ProgramData%\GreedyUSB\config.json`).

| Setting | Default | |
|---|---|---|
| `BackupRoot` | `D:\GreedyUSB` | Destination folder (absolute path) |
| `MinFreeSpaceGB` | `10` | Stop copying when the destination would drop below this |
| `FilterMode` | `AllExceptBlacklist` | Or `WhitelistOnly` (blacklist still wins) |
| `Whitelist` / `Blacklist` | empty | Drive patterns, see below |
| `Exclusions` | system folders, junk files | `.gitignore`-style patterns relative to the drive root |
| `IncludeUsbFixedDisks` | `false` | Also back up USB disks Windows reports as fixed (external HDD/SSD) |
| `KeepPreviousVersions` | `true` | Move the old copy of a changed file to `_versions` |
| `BackupDrivesPresentAtStartup` | `true` | Back up drives already connected when the service starts |
| `LowPriorityIo` | `true` | Copy in Windows background mode |
| `ShowNotifications` | `true` | Tray balloon notifications |
| `SettleDelaySeconds` | `3` | Wait after a volume arrives before probing it |
| `PollIntervalSeconds` | `10` | Fallback polling interval |

**Drive patterns** – one per line: `[label:|serial:|hwserial:|model:|letter:]pattern` with `*` / `?`
wildcards. Lines starting with `#` are comments.

```
label:CAMERA*
hwserial:4C530001230405116472
model:*SanDisk*
```

**Exclusions** – `.gitignore` syntax: `*`, `?`, `[..]`, `**`, leading/inner `/` anchors, trailing
`/` directory-only, `!` negation, last match wins. `\` is treated as a path separator.

## Files

| Path | |
|---|---|
| `%ProgramData%\GreedyUSB\config.json` | Configuration |
| `%ProgramData%\GreedyUSB\state.json` | Known drives, last results, pause flag |
| `%ProgramData%\GreedyUSB\logs\` | Daily logs, 30 days retention |
| `<BackupRoot>\<Label> [<VolumeSerial>]\` | Mirror of each drive |
| `<BackupRoot>\_versions\<Label> [<Serial>]\<timestamp>\` | Previous copies of files that changed |

## How it works

- **Detection**: `CM_Register_Notification` on the volume device interface, plus a polling fallback.
  Known drives are not touched by routine polls.
- **Eligibility**: removable drives (optionally USB fixed disks); never the system drive or the
  drive holding the backup folder; then blacklist (always wins) and, in whitelist mode, whitelist.
- **Incremental**: a file is copied when size differs or mtime differs by more than 2 s
  (FAT DST 1-hour shift tolerated). Copies go to `*.greedypart`, are flushed, then renamed into place.
- **Read-only source**: files opened `FileAccess.Read` with `FileShare.ReadWrite | Delete`;
  directory listings are materialized so find-handles close immediately.
- **Eject-safe**: during a backup the service registers for handle notifications on the volume.
  On query-remove it cancels the copy, waits (≤ 10 s) for all handles to close, closes its own
  handle and lets the eject proceed. Surprise removal ends the job as "drive removed".
  Between backups the service holds no handles on any drive.
- **Interruptible**: cancel from the tray, eject, or service stop. Cancellation is checked between
  1 MB chunks.
- **Free-space threshold**: checked before each file; the job stops when a copy would leave less
  than `MinFreeSpaceGB` free.

## Control pipe

`\\.\pipe\GreedyUSB.Control` — one JSON line request / response. Commands: `GetStatus`,
`GetConfig`, `SetConfig`, `Cancel`, `Pause`, `Resume`, `BackupNow` (`Letter` optional), `Rescan`.

ACL: SYSTEM, Administrators, interactive users.

> **Security note:** any interactive user can change settings, including the destination folder,
> and the service runs as LocalSystem. That is fine for a single-user workstation; tighten the
> pipe ACL before using it on a shared machine.

## Development

| Project | What it does |
|---|---|
| `src/GreedyUSB.Core` | Config, `.gitignore`-style matcher, drive probing/filtering, copy engine, device notifications, control-pipe client |
| `src/GreedyUSB.Service` | Windows service (`GreedyUSB`, LocalSystem). Detects drives, queues and runs backups, serves the control pipe |
| `src/GreedyUSB.Tray` | Tray icon: status, notifications, back up now / cancel / pause, settings editor |
| `tests/GreedyUSB.Core.Tests` | xUnit tests for matcher, filter, engine, layout |

```powershell
dotnet build GreedyUSB.slnx
dotnet test GreedyUSB.slnx
dotnet run --project src\GreedyUSB.Service    # elevated console, so it can write to ProgramData
```

## Known limitations

- FAT/exFAT drivers may update a file's last-access date when it is read; nothing else is written
  to the drive.
- A card reader whose media is swapped without the volume interface changing is only re-probed on
  the next device notification.
- Re-enabling a drive in the lists does not back it up until it is reconnected (or "Back up now").

## License

[MIT](LICENSE)
