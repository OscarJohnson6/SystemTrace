# Working on SystemTrace

How to build, test and package it. How it works inside, and why: [architecture.md](architecture.md).

## Build and run

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
dotnet run --project src/SystemTrace.Desktop
```

That starts the app from the source code, with your real history. To try things without touching it, use another database;
the window then says "Test database":

```powershell
dotnet run --project src/SystemTrace.Desktop -- --history-db test.db
```

The command line and the tests:

```powershell
dotnet run --project src/SystemTrace.Cli -- --help
dotnet test
```

## Layout

| Project | Purpose |
| --- | --- |
| `src/SystemTrace.Core` | Platform-neutral models and interfaces |
| `src/SystemTrace.Windows` | Windows implementations (registry, Win32 APIs) |
| `src/SystemTrace.Linux` | Linux implementations (`/proc`, `/sys`, `/etc/os-release`) |
| `src/SystemTrace.Storage` | SQLite history: events, snapshots, notes, resolutions |
| `src/SystemTrace.Services` | Shared by both front ends: picks the platform, syncs history, loads analyzed overviews |
| `src/SystemTrace.Cli` | `systemtrace` command-line tool |
| `src/SystemTrace.Desktop` | Avalonia desktop app |
| `tools/SystemTrace.Screenshots` | Draws the README's pictures from a made-up PC |
| `tests/*` | xUnit tests; Linux parsers are tested against captured file samples, so they run on Windows too |

## The README's pictures

```powershell
dotnet run --project tools/SystemTrace.Screenshots
```

Draws the real window off screen and writes `docs/images`. Everything in the pictures comes from a made-up PC
([SamplePc.cs](../tools/SystemTrace.Screenshots/SamplePc.cs)), never from the computer it runs on. Run it again after changing the window.

## Building the zip

```powershell
./scripts/publish.ps1
```

Writes `artifacts/SystemTrace-<version>-win-x64.zip` with `SystemTrace.exe` (the app) and `systemtrace-cli.exe` (the
command line). Each is one self-contained file: the other PC doesn't need .NET or anything else installed. They aren't
code-signed yet, so Windows SmartScreen asks first ("More info", then "Run anyway").

For Linux, `-Runtime linux-x64` (ordinary PCs) or `-Runtime linux-arm64` (a Raspberry Pi) writes a `.tar.gz` with the same two programs.
A release contains all three.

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
| `journal` | The log holds a power cut, full memory, a failing drive and more, then may not be read | Find each once, and say when it can't read the log |
| `drive` | A memory card fails the way a real one did: read errors, no answer, a failed write, then read-only | Make it one urgent drive problem, not blame the power supply, and still show it from the read-only drive |
| `calm` | Nothing | Report no problems |
| `cpu` | Two workers at full speed | Name the program using the CPU |
| `memory` | Memory almost full | Show it, measured against the container's own limit |
| `oom` | A program asks for memory forever | Record that the kernel killed a program, and keep recording |
| `lies` | `/proc/meminfo` and `/proc/diskstats` hold nonsense | Leave those readings out |
| `killed` | The recorder is killed mid-recording, as in a power cut | Keep what was saved, marked as not stopped cleanly |
| `diskfull` | The history's disk fills up | Stop with the reason and a failing exit code, and still show what's known |
| `denied` | The history folder belongs to another user | Refuse with the reason, not claim it recorded |
| `stranger` | Another user's program writes to disk | Say that program's disk use is unknown, not 0 |

Every container runs as an ordinary user with no Linux capabilities, no network and no folders of this PC (except two
read-only files for `lies`), and the lab checks that from inside each one. Root ignores file permissions, so a test run
as root can pass where a real user would be refused.

Containers share one Linux kernel, so `drive` replays the log of failing hardware instead of having any. Real drive errors
and kernel crashes need a virtual machine.

`systemtrace record --seconds 60` makes such a recording on any machine, without the desktop app. On Linux it covers
CPU, memory, disks, out-of-memory kills and per-program use, plus the processor's temperature and the graphics card's load on AMD cards and
the Raspberry Pi. NVIDIA and Intel graphics cards aren't read yet.

The system's log is read with `journalctl` (`src/SystemTrace.Linux/Events`). The lab's `journal` scenario gives it made-up logs:
a power cut, a proper shutdown, full memory, a failing drive, a crashed program and a failed service.

## The window on Linux, in your browser

```powershell
./scripts/lab/window.ps1
```

Builds the desktop app for Linux and runs it in a container with a made-up system log. Open the address it prints to
click around in it; `./scripts/lab/window.ps1 -Stop` removes it. It shows how the window looks and behaves, not how it
does on a real desktop such as GNOME or KDE, and the hardware it lists is Docker's virtual machine.

```powershell
./scripts/lab/window.ps1 -Remote pi@raspberrypi.local
```

Runs the app on another Linux computer instead and shows that computer's window in the same page, so a Raspberry Pi needs
no desktop. The container is only the screen, reached through the SSH connection. It needs a login with an SSH key
(`-Key file` if it isn't the usual one), and puts its files in `~/systemtrace-window` there.

## Running on a Raspberry Pi (or any 64-bit ARM Linux)

Build the package on your development machine; the Pi doesn't need .NET or a desktop for the command line.

```powershell
./scripts/publish.ps1 -Runtime linux-arm64
scp (Get-Item artifacts/SystemTrace-*-linux-arm64.tar.gz) pi@raspberrypi.local:
ssh pi@raspberrypi.local "tar xzf SystemTrace-*-linux-arm64.tar.gz && SystemTrace/systemtrace-cli problems"
```

Raspberry Pi OS keeps its log in memory and loses it at every restart, so crashes before the last start can't be seen there.
It also doesn't log it when a program crashes. SystemTrace says both instead of reporting that there were none.
