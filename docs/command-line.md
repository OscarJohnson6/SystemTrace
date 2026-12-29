# The command line

Everything the app shows is also available in a terminal. In the download it's `systemtrace-cli.exe`; from the source code it's
`dotnet run --project src/SystemTrace.Cli --`. Both use the same history as the app.

`systemtrace-cli --help` lists everything, and `systemtrace-cli <command> --help` explains one command.

## Looking

| Command | What it does |
|---|---|
| `info` | Identifies the PC |
| `config` | Firmware, memory (speed, voltage, part number), graphics drivers and disks |
| `problems --since 7d` | What looks wrong, in plain words: whether it matters and what to try |
| `events --since 7d` | Crashes, unexpected shutdowns and repeated errors. Several log records about one crash count once |
| `changes --since 90d` | Updates, drivers, services and programs installed or removed. `--all` adds routine ones |
| `history` | What the database holds |

## Recording and scanning

| Command | What it does |
|---|---|
| `record --seconds 60` | Records load. Without `--seconds`, until Ctrl+C |
| `recording [id]` | Lists recordings, or shows one. `-o file.json` exports it |
| `scan` | Deep scan: saves drivers, programs, services and startup entries, and analyzes new crash dumps (`--no-dumps` skips those) |
| `inventory [id]` | Lists scans, or shows what changed in one. `--category drivers` lists a category, `-o file.json` exports it |
| `dumps` | Lists crash dump files, the crash each belongs to and what analysis found. `--stack` adds the call stack |
| `dumps analyze` | Copies new crash dumps (Windows asks for permission) and runs the Windows debugger if it's installed. `--no-symbol-server` stays offline |

## Keeping track

| Command | What it does |
|---|---|
| `resolve <id> --note "Replaced PSU"` | Marks a finding as fixed. If it happens again, it's shown as **RECURRED** |
| `ignore <id>` | Hides harmless noise for good |
| `unresolve <id>` | Undoes either |
| `note add "Disabled XMP"` | Records a change you made, now or `--at 2026-11-08` |
| `compare <note or date>` | Compares crashes, errors and hardware settings before and after |

## Sharing and deleting

| Command | What it does |
|---|---|
| `report --since 60d -o file.json` | Everything in one file, with definitions of its terms and the original log records |
| `wipe --yes` | Forgets everything marked as fixed or ignored. `--everything` deletes all SystemTrace data |

Exports hide names, account IDs, email and MAC addresses and serial numbers. `--include-personal` keeps them. Hardware models
always stay.

`info`, `config` and `events` also print JSON with `--json`. Every command accepts `--history-db file.db` to use another
database, for experiments.
