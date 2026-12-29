# SystemTrace

**Find out why your PC crashes, and what changed just before.**

Windows keeps records of every crash, error and update, but in places few people look and in words few people understand.
SystemTrace collects them, keeps them after Windows throws them away, and explains them on one timeline.

![The dashboard: crashes, errors and installs of the last 30 days on one timeline](docs/images/dashboard.png)

*The pictures show a made-up PC.*

<!-- Oscar: your story goes here, in your own words. Why you built this, what it found for you, what you think of it.
     This comment isn't shown on GitHub. -->

## Download

For 64-bit Windows 11. Windows 10 should work too, but hasn't been tested. There's nothing to install.

1. Download the zip from the [latest release](https://github.com/OscarJohnson6/SystemTrace/releases/latest).
2. Unzip it and open `SystemTrace.exe`.
3. Windows may say "Windows protected your PC", because the app isn't signed yet. Click **More info**, then **Run anyway**.

## What it does

### Explains problems in plain words

What SystemTrace sees, whether it matters, and what to try. Under it is every crash with what was installed in the week before.
Mark a problem as fixed, and it only comes back if it happens again.

![The problems page, explaining three crashes that began after a graphics driver update](docs/images/problems.png)

### Records what your PC is doing

Press Start before a game or a heavy program. SystemTrace records the processor, memory, disk and graphics card every second,
and which programs used them. It saves every 10 seconds, so if the PC crashes you can still see the minutes before.

![A recording of a game, with graphs for processor, memory, graphics card and disk](docs/images/recordings.png)

### Remembers what was installed

A deep scan saves a dated list of your drivers, programs, services and startup entries. The next one shows exactly what changed.

![A deep scan, showing a graphics driver update and a new program since the scan before](docs/images/deep-scan.png)

### And also

- **Notes:** write down what you changed, such as "new power supply", and see whether it helped.
- **Exports:** save a report, recording or scan as one file, to send to someone who helps you. Personal details are hidden unless you
  choose to include them.
- **Crash files:** if you have Microsoft's WinDbg, SystemTrace can run it on Windows' crash files and show which driver it blames.
- **[A command line](docs/command-line.md)** for everything above.

## Is it safe?

- **It only reads.** It doesn't change Windows, your drivers or your settings.
- **Your data stays on your PC**, in `%LOCALAPPDATA%\SystemTrace`. You can delete it all in Settings.
- **It doesn't need administrator rights.** The one exception is reading crash files, and Windows asks you at that moment.
- **It goes online for one thing:** when you analyze crash files, Microsoft's debugger can download Windows' symbol files. You can turn
  that off. If you choose to install WinDbg from the app, that's a download too.
- **It doesn't guess.** What it can't read is shown as unavailable, and a driver installed just before a crash is called a clue, not proof.

## Linux

Early. The command line can identify a Linux PC and record its processor, memory and disks, but it can't read crashes from the logs yet.
See [running it on a Raspberry Pi](docs/developing.md#running-on-a-raspberry-pi-or-any-64-bit-arm-linux).

## For developers

C# on .NET 10, with Avalonia for the window and SQLite for the history. With the .NET 10 SDK installed:

```powershell
dotnet run --project src/SystemTrace.Desktop
```

- [Building, testing and packaging](docs/developing.md)
- [How it works inside, and why](docs/architecture.md)
