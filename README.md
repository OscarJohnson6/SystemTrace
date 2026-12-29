# SystemTrace

Cross-platform (Windows and Debian-family Linux) system diagnostics: identify the
machine, collect evidence of failures, correlate events chronologically, and export
structured reports.

```powershell
dotnet run --project src/SystemTrace.Desktop
```

That starts the app from the source code (needs the .NET 10 SDK).

<!-- Oscar: your story goes here, in your own words. Why you built this, what it found for you, what you think of it.
     This comment isn't shown on GitHub. -->

SystemTrace is **read-only**: it does not modify your system. It needs no administrator rights except to read
crash dumps, which it asks for at that moment. The only thing it downloads is Windows' symbol files from Microsoft,
when you analyze crash dumps, plus WinDbg if you choose to install it. Anything a platform doesn't report is shown as `Unavailable`
rather than guessed.

> Early development. Currently implemented:
>
> - `systemtrace info`: identify the machine.
> - `systemtrace config`: snapshot firmware, memory modules (speed, voltage, part number) and GPU drivers.
> - `systemtrace events --since 7d`: crashes and unexpected shutdowns (one incident per crash, however many
>   log records it produced), recurring stop-code signatures, and recurring errors. Windows only so far;
>   needs no administrator rights.
> - `systemtrace report --since 60d [--include-personal] [-o file.json]`: everything above in one self-contained
>   JSON file, with definitions of its terms and the original log records behind each finding. Suitable
>   for sharing or for review by a language model. Every export hides personal details unless you add
>   `--include-personal`: machine and user names, account IDs, email and MAC addresses and serial numbers. Hardware models stay.
>
> - **History** (`%LOCALAPPDATA%\SystemTrace\history.db`): `events` and `report` save every collected event,
>   so history outlives Windows' log rotation; `config` saves a snapshot whenever the configuration changes.
> - `systemtrace resolve <id> [--at 2026-11-08] [--note "Replaced PSU"]`: mark a finding as dealt with. Its
>   older occurrences are hidden; if it happens again afterwards it is flagged **RECURRED**. `unresolve` undoes it.
> - `systemtrace ignore <id>`: hide known, harmless noise for good (unlike resolve, never flagged RECURRED).
> - Windows Memory Diagnostic results are collected; a test that found errors is a finding of its own.
>   Crash dump files are listed and matched to their crashes, including ones Windows has deleted.
> - `systemtrace dumps [--stack]` and `systemtrace dumps analyze`: copy crash dumps out of the administrator-only
>   Minidump folder (one UAC prompt), read each dump's header, and run the Windows debugger's `!analyze -v` when
>   WinDbg or the SDK debugger is installed. Symbols come from Microsoft's symbol server unless `--no-symbol-server`.
> - `systemtrace changes [--since 90d] [--all]`: Windows updates, drivers, services and programs installed or removed,
>   from the Windows logs (often months back). Drivers that register on every launch are counted, not repeated.
> - `systemtrace scan`: deep scan. Saves a dated inventory of drivers (with versions), programs, services
>   and startup entries, and analyzes new crash dumps at the same time. `systemtrace inventory [id]` shows what changed.
> - `systemtrace recording <id> -o file.json`: export one recording with every sample, per-metric statistics, the
>   hardware and anything Windows logged meanwhile.
> - `systemtrace wipe [--everything] --yes`: clear all resolutions and ignores, or delete all SystemTrace data.
> - `systemtrace note add "Disabled XMP" [--at ...]` and `systemtrace compare <note-or-date>`: record changes and
>   compare findings and configuration before and after them.
> - `systemtrace history`: what the database holds.
>
> `info`, `config` and `events` also accept `--json`. Every command accepts `--history-db <file>` to use a
> different database (handy for experiments).

## Layout

How it all fits together, and why: [docs/architecture.md](docs/architecture.md).

| Project | Purpose |
| --- | --- |
| `src/SystemTrace.Core` | Platform-neutral models and interfaces |
| `src/SystemTrace.Windows` | Windows implementations (registry, Win32 APIs) |
| `src/SystemTrace.Linux` | Linux implementations (`/proc`, `/sys`, `/etc/os-release`) |
| `src/SystemTrace.Storage` | SQLite history: events, snapshots, notes, resolutions |
| `src/SystemTrace.Services` | Shared by both front ends: picks the platform, syncs history, loads analyzed overviews |
| `src/SystemTrace.Cli` | `systemtrace` command-line tool |
| `src/SystemTrace.Desktop` | Avalonia desktop app |
| `tests/*` | xUnit tests; Linux parsers are tested against captured file samples, so they run on Windows too |

## Build and run

Requires the .NET 10 SDK.

```bash
dotnet build
dotnet test
dotnet run --project src/SystemTrace.Cli -- info
dotnet run --project src/SystemTrace.Cli -- info --json
dotnet run --project src/SystemTrace.Cli -- config
dotnet run --project src/SystemTrace.Cli -- events --since 30d
```

## Desktop app

```bash
dotnet run --project src/SystemTrace.Desktop
```

The **Dashboard** says whether anything needs a look, and shows crashes, errors and installs on one timeline: click a day
to see what happened then. Below it is what was installed or updated, with the version it replaced when Windows logged one.
A side list has recent and repeated errors, your notes and this PC's configuration.

The **Problems** tab explains each problem in plain words (what SystemTrace sees, whether it matters, what to try), lists
every crash behind it, and combines the Windows logs with recordings, deep scans and the hardware. Mark one as fixed and it
comes back only if it happens again. Heavy use, such as a game using the whole graphics card, is a question instead:
"Is this normal for you?" Crash files and hardware tests are at the bottom, for those who want them.

The **Recordings** tab starts and stops **live recording**, which samples CPU, memory, disk and GPU load every
second, with the busiest programs every 5 seconds, so the minutes before a crash or freeze are preserved. Recordings are kept until you delete them. It charts each
session, exports any of them as JSON, and a crash with a recording before it gets a "Show recorded load before
this crash" button. From the CLI: `systemtrace recording [id]`. All text can be selected and
copied. It uses the same history database as the CLI; add `-- --history-db test.db` to try things on a scratch copy.

## Sharing it: a standalone .exe

```powershell
./scripts/publish.ps1
```

Writes `artifacts/SystemTrace-<version>-win-x64.zip` with `SystemTrace.exe` (the app) and `systemtrace-cli.exe` (the
command line). Each is one self-contained file: the other PC doesn't need .NET or anything else installed. They aren't
code-signed yet, so Windows SmartScreen asks first ("More info", then "Run anyway").

A `.sha256` file is written beside the zip. To check a download, compare it with
`Get-FileHash SystemTrace-<version>-win-x64.zip`.

## Continuous integration

`.github/workflows/ci.yml` runs on GitHub Actions:

- **Every push and pull request:** builds everything and runs all tests on Windows, and runs the Core, Storage and
  Linux tests on Linux. The Linux job proves those layers contain no Windows-only code.
  GitHub's Windows machines run as administrator, so a green run there doesn't prove something works without those rights.
- **A version tag** (`git tag v1.2.1`, then `git push --tags`): after both test jobs pass, packages the zip with
  `scripts/publish.ps1` and attaches it to a GitHub release. The tag must match `<Version>` in `Directory.Build.props`.

To run the Linux job locally with Docker:

```powershell
docker run --rm --user app -v "${PWD}:/src:ro" mcr.microsoft.com/dotnet/sdk:10.0 bash -c "mkdir /tmp/w && tar -C /src --exclude=bin --exclude=obj --exclude=artifacts --exclude=.git -c . | tar -C /tmp/w -x && cd /tmp/w && dotnet test tests/SystemTrace.Linux.Tests"
```

## The instability lab

```powershell
./scripts/lab/run.ps1
```

Runs SystemTrace inside Linux containers that are broken on purpose, and checks that it reports what really happened.
Needs Docker Desktop. All scenarios run at once, in about half a minute after the first build:

| Scenario | What goes wrong | What SystemTrace must do |
|---|---|---|
| `calm` | Nothing | Report no problems |
| `cpu` | Two workers at full speed | Name the program using the CPU |
| `memory` | Memory almost full | Show it, measured against the container's own limit |
| `oom` | A program asks for memory forever | Record that the kernel killed a program, and keep recording |
| `lies` | `/proc/meminfo` and `/proc/diskstats` hold nonsense | Leave those readings out |
| `killed` | The recorder is killed mid-recording, as in a power cut | Keep what was saved, marked as not stopped cleanly |
| `diskfull` | The history's disk fills up | Stop with the reason and a failing exit code |
| `denied` | The history folder belongs to another user | Refuse with the reason, not claim it recorded |
| `stranger` | Another user's program writes to disk | Say that program's disk use is unknown, not 0 |

Every container runs as an ordinary user with no Linux capabilities, no network and no folders of this PC (except two
read-only files for `lies`), and the lab checks that from inside each one. Root ignores file permissions, so a test run
as root can pass where a real user would be refused.

Containers share one Linux kernel, so failing hardware and kernel crashes need a virtual machine instead.

`systemtrace record --seconds 60` makes such a recording on any machine, without the desktop app. On Linux it covers
CPU, memory, disks, out-of-memory kills and per-program use; the GPU and the system journal aren't read yet.

## Running on a Raspberry Pi (or any 64-bit ARM Linux)

Publish a self-contained single file on your development machine; the Pi does not need .NET installed.

```bash
dotnet publish src/SystemTrace.Cli -c Release -r linux-arm64 --self-contained -p:PublishSingleFile=true -o publish/linux-arm64
scp publish/linux-arm64/systemtrace pi@raspberrypi.local:~/
ssh pi@raspberrypi.local 'chmod +x ~/systemtrace && ~/systemtrace info'
```
