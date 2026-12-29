# SystemTrace architecture

How SystemTrace is built and why. Written for someone coming to C# from Java, JavaScript or Python.

## 1. The big picture

```
        SystemTrace.Cli                    SystemTrace.Desktop
        commands, text/JSON output         Avalonia GUI (MVVM)
                    |                              |
                    +--------------+---------------+
                                   v
                          SystemTrace.Services
        picks the platform, syncs history, loads an analyzed overview
                                   |
          +------------------------+------------------+
          v                        v                  v
  SystemTrace.Windows      SystemTrace.Linux    SystemTrace.Storage
  event logs, WMI, registry  /proc, /sys        SQLite history
          |                        |                  |
          +------------------------+------------------+
                                   v
                           SystemTrace.Core
     models, interfaces, analysis, reporting (no OS code, no database)
```

The one rule that matters: **dependencies only point down, toward Core.** Core knows nothing about Windows, Linux, SQLite or the console.

- **Most of the logic can be tested without a real PC.** Crash grouping, signatures, findings and comparisons are all in Core, so tests feed them made-up events.
- **Both front ends share one path.** The CLI and the GUI both load data through [EventOverviewLoader.cs](../src/SystemTrace.Services/EventOverviewLoader.cs) (sync → load → analyze → review), so they can't show different findings.
- **Linux is just another implementation.** `ISystemInfoProvider` has a Windows and a Linux version, and Core doesn't care which one it gets.

**One class per system.** [IPlatform.cs](../src/SystemTrace.Core/Interfaces/IPlatform.cs) lists everything a system can offer: logs, hardware, recording, deep scan, crash dumps. `WindowsPlatform` and `LinuxPlatform` each implement it in their own project. A part a system doesn't have is `null`: the window hides it and the command line says so.

[PlatformServices.cs](../src/SystemTrace.Services/PlatformServices.cs) is the only place that asks which system this is; `SystemSeparationTests` checks the source for that. The tool that draws the README's pictures puts a made-up PC there instead, so they can't show the computer they're made on.

## 2. Core: the models

Files: [Models/](../src/SystemTrace.Core/Models/).

**Records instead of classes.** `public sealed record BugCheck(uint Code, ulong Parameter1, ...)` gives you a constructor, properties, equality and `ToString` in one line, like a Java record. Records are immutable, so to change one value you make a modified copy with `event with { Subject = "x" }`. The interpreter builds each event this way, and the tests use it constantly.

**Null means "not reported".** Nullable reference types are turned on in [Directory.Build.props](../Directory.Build.props), so `string?` and `string` are different types and the compiler warns if you might use a null. Every model follows one rule: if the OS didn't report a value, it's `null`, shown as "Unavailable", and never guessed. That builds the "evidence before conclusions" principle into the type system.

**What happens to an event:**

1. [DiagnosticEvent.cs](../src/SystemTrace.Core/Models/DiagnosticEvent.cs): one normalized log record. It holds the provider, channel and ID; an `EventKind` saying what it means (such as `UnexpectedShutdown`); optional parsed fields like `BugCheck`; and the raw `Data` and `Message` as evidence.
2. [Incidents.cs](../src/SystemTrace.Core/Models/Incidents.cs): a `CrashIncident` groups several events into one crash, and its `CrashKind` is the classification.
3. [Findings.cs](../src/SystemTrace.Core/Models/Findings.cs): a `Finding` is something recurring you can resolve, such as a crash signature, unexplained shutdowns, or a repeated event.

## 3. Core: the analysis

All of this is in [Analysis/](../src/SystemTrace.Core/Analysis/), written as `static` methods on plain data. Given the same input they always give the same output, which makes them easy to test.

### Grouping crash records ([EventAnalyzer.cs](../src/SystemTrace.Core/Analysis/EventAnalyzer.cs))

One crash leaves four or five records: Kernel-Power 41 and EventLog 6008 at boot, the bugcheck report about a minute later, and volmgr's dump status.

1. **Anchors:** records that mean "the system restarted" form clusters. A new cluster starts if more than 10 minutes pass, or if a kind repeats (two Kernel-Power 41s are two restarts, however close together).
2. **Supporting records** (dump status, WHEA errors, display resets, restart requests) attach to the *nearest* incident. Real data showed why: with "first match", two crashes six minutes apart gave both dump records to the earlier crash.
3. **Classification:** a stop code means `KernelCrash`. Otherwise, a power-button press means `ForcedPowerOff`. Otherwise it's `UnexplainedShutdown`. The tool never upgrades a guess into a diagnosis.
4. **Notes** state only facts about that incident, like "dump write failed" or "restart was requested 6 minutes before". The general meaning of each kind is defined once, in the report's definitions.

### Signatures ([BugCheck.cs](../src/SystemTrace.Core/Models/BugCheck.cs))

For stop codes like 0x1A and 0x133, the first parameter names the failure subtype, so the signature includes it (`0x1A/0x41792`). For others, like 0xF7, the first parameter is an address that differs on every crash, so the code alone is the signature. Without that distinction, crashes that are really the same wouldn't group together, or unrelated ones would.

### Resolutions ([FindingReview.cs](../src/SystemTrace.Core/Analysis/FindingReview.cs))

Each finding has a stable key like `crash:0x1A/0x41792`. The short ID is the first 6 characters of a SHA-256 hash of that key, so it's the same on every run and needs no database. Checking a resolution is plain arithmetic: count occurrences after the resolution date. If any exist, the finding is `Recurred`.

### Comparing before and after ([BeforeAfterComparison.cs](../src/SystemTrace.Core/Analysis/BeforeAfterComparison.cs), [SnapshotDiff.cs](../src/SystemTrace.Core/Analysis/SnapshotDiff.cs))

Counts are split at the note's date. Rates are withheld if either period is under 14 days, because an intermittent problem can easily go that long without occurring. The snapshot diff converts both snapshots to JSON and compares them field by field, so new fields added to the models later get compared automatically.

### LINQ

Most of the analysis is written in LINQ. Calls like `.Where().GroupBy().Select().OrderBy()` work like Java streams or JS array methods, but lazily: nothing runs until something like `.ToList()` asks for results.

## 4. Windows: reading the OS

[SystemTrace.Windows/](../src/SystemTrace.Windows/) is the most Windows-specific part.

- **[WindowsEventCatalog.cs](../src/SystemTrace.Windows/Events/WindowsEventCatalog.cs) is the table of events SystemTrace collects.** Each entry is matched on provider, channel and ID together: ID 1001 alone could be a bugcheck report or an ordinary app fault bucket. Adding a new event type is one line here.
- **[WindowsEventLogProvider.cs](../src/SystemTrace.Windows/Events/WindowsEventLogProvider.cs) reads the logs.** It sends Windows an XPath filter on ID and time, so Windows does the filtering instead of returning every record. Each log reports whether it was read, not found, or denied, so a log that couldn't be read never looks like a log with no errors.
- **[WindowsEventInterpreter.cs](../src/SystemTrace.Windows/Events/WindowsEventInterpreter.cs) handles Windows' field formats.** Kernel-Power stores the stop code in decimal (`26`) but its parameters in hex (`0x41792`). WER stores everything as one string, parsed with a regex. Newer providers name their fields; older ones like Application Error only give positions, so lookups try the name and then the position. Keeping this separate from log reading means tests can feed it fake records.
- **[Kernel32.cs](../src/SystemTrace.Windows/Interop/Kernel32.cs) is P/Invoke: calling a C function in a Windows DLL directly.** The `[StructLayout(Sequential)]` struct must match the C struct's memory layout exactly. `[LibraryImport]` is a source generator: the compiler writes the conversion code between C# and C.
- **[WindowsConfigurationProvider.cs](../src/SystemTrace.Windows/Configuration/WindowsConfigurationProvider.cs) uses WMI**, Windows' query interface for hardware (`SELECT ... FROM Win32_PhysicalMemory`). WMI objects hold resources outside .NET, so each one is disposed with `using` as soon as it's been read. Testing XMP on and off showed two fields can't be trusted on every board (SMBIOS speed and voltage), and the labels say so.
- **`[SupportedOSPlatform("windows")]`** marks Windows-only code. With warnings treated as errors, the build fails if Windows-only code can be reached from shared code without an OS check.

## 5. Storage: the SQLite history

File: [HistoryStore.cs](../src/SystemTrace.Storage/HistoryStore.cs). Default location: `%LOCALAPPDATA%\SystemTrace\history.db`.

- **Raw events are stored; incidents and findings are not.** They're rebuilt from events on every run, so improving the grouping rules automatically reinterprets old history.
- **Duplicates are skipped by the database.** A rule makes channel + record ID + timestamp unique, and inserts use `INSERT OR IGNORE`, so syncing can overlap by an hour without creating duplicates.
- **Times are stored as UTC ticks plus the original time-zone offset.** UTC sorts correctly across daylight-saving changes, and the offset lets times display as they appeared locally.
- **Repeated text:** a failing device logs the same message thousands of times, so messages and event data are stored once in `event_texts` (schema 9) and events refer to them.
- **Deep scans:** `inventory_items` holds each driver, program, service and startup entry once, as first seen. `inventory_changes` gets a row only when a later scan finds it different or gone (schema 10, [ScanItems.cs](../src/SystemTrace.Storage/ScanItems.cs)). Any scan is rebuilt from the newest change up to it, or else the item itself, and counting an item's `Updated` rows says how often it was updated.
- **Numbers are never reused:** recordings and scans use `AUTOINCREMENT` (schema 11), so an old export of recording #9 can't be confused with a newer one after #9 is deleted.
- **Deleting old events:** the cutoff is remembered, so a later sync doesn't collect them again from the Windows logs, and the covered periods are shortened, so the graph shows that time as unknown instead of quiet.
- **Auto refresh:** off by default. The chosen interval redraws a running recording's graphs. For the lists it is only the shortest time between updates: Windows calls back when a cataloged event is logged ([WindowsEventLogWatcher.cs](../src/SystemTrace.Windows/Events/WindowsEventLogWatcher.cs)), so there is no polling, and [SignalThrottle.cs](../src/SystemTrace.Services/SignalThrottle.cs) limits a flood of errors.
- **Coverage:** Windows logs are limited by size and overwrite their oldest records, and SystemTrace only collects while it's open. Each sync therefore compares the oldest record a log still has with the previous sync. If it's newer, records were lost in between and a new row starts in `log_coverage`. The graph folds time that no log covers into one "No records" column, and marks months without crash records, so missing data never looks like a quiet period.
- **Migrations:** `PRAGMA user_version` records the schema version. Each entry in `Migrations` upgrades it by one, and old entries are never edited, so future versions can change the database without breaking old ones.
- **Parameters (`$provider`, `$channel`) are used for every value**, never string building, which is how you avoid SQL injection.

## 6. CLI and report

- [Program.cs](../src/SystemTrace.Cli/Program.cs) only defines commands and options with System.CommandLine, then calls a handler: [EventsCommand.cs](../src/SystemTrace.Cli/EventsCommand.cs), [HistoryCommands.cs](../src/SystemTrace.Cli/HistoryCommands.cs) and [ReportCommand.cs](../src/SystemTrace.Cli/ReportCommand.cs).
- **`async`/`await`** works like JS's: `await` frees the thread while waiting. Event log reading and WMI are blocking calls, so they run inside `Task.Run`. That matters in the GUI, where blocking would freeze the window.
- **The report** ([ReportBuilder.cs](../src/SystemTrace.Core/Reporting/ReportBuilder.cs)) includes its own definitions and the original records with record IDs, so a reader can check every claim. Stop codes are written as hex strings because 64-bit numbers get rounded by many JSON readers. Redaction ([ReportRedactor.cs](../src/SystemTrace.Core/Reporting/ReportRedactor.cs)) works on the finished JSON text, so it catches names inside paths and messages too.

## 7. Tests

Each test covers a rule:

- **Desktop** tests run the view models without a window, on a stand-in for the UI thread ([UiThread.cs](../tests/SystemTrace.Desktop.Tests/UiThread.cs)), with made-up sensors and a temporary history.
- **Core** tests build fake events. The `Restart(...)` helper in [EventAnalyzerTests.cs](../tests/SystemTrace.Core.Tests/EventAnalyzerTests.cs) produces what Windows logs for one crash.
- **Windows** tests use field values copied from real logs.
- **Storage** tests use a real SQLite file in a temp folder, deleted afterwards.

None of them needs a real crash, admin rights, or a particular PC.

## 8. Known weak spots

Roughly in order of importance:

1. **Backfill only reaches what Windows still has.** When the catalog changes, history is re-collected and re-interpreted (section 12), but only for events still in the Windows logs. Older stored events keep their original interpretation. (This replaced two earlier weak spots: stale interpretation and no backfill for new event types.)
2. **Memory serial numbers often aren't reported.** Many boards report `00000000` for every module, which SystemTrace treats as "not reported". The slot (e.g. ChannelA-DIMM2) still identifies which stick was installed.
3. **The 10-minute window is a heuristic.** If the PC sits at the login screen for a long time, the bugcheck report could arrive late and split off into its own incident.
4. **`compare` uses all history as "before"**, which can mix in periods with unrelated problems. It needs a `--before 30d` option.
5. **Finding keys include Windows' text**, such as the PCI device string. If Windows changes that text, the finding gets a new ID.
6. **Formatting is duplicated between front ends.** The CLI's text output and the dashboard ViewModel each format findings and configuration their own way. Shared wording (like `CrashKindText`) lives in Core; more could move there if they drift.
7. **Comparing before and after a note is CLI-only** (`systemtrace compare`). The GUI can resolve findings and add notes.
8. **Packaged apps see a different AppData.** A program started from a packaged (MSIX) Windows app, such as a terminal inside one, can have its writes to `%LOCALAPPDATA%` redirected to `%LOCALAPPDATA%\Packages\<package>\LocalCache\Local\` without any error, and from then on it reads that copy. Two copies of SystemTrace then show different histories at the *same* path. This made a recording look lost when it wasn't. SystemTrace now detects it with a marker file and says where the history really is (section 12), but it can't make the two copies one.
9. **Performance counter names are localized.** "Processor" and "GPU Engine" are the English names; on a non-English Windows, those categories won't be found and their metrics will be missing (reported as absent, not as 0).
10. **The ViewModels have few automated tests.** Logic moved into Core (`Timeline`, `MetricContext`) is tested; the rest was checked by driving the real window with Windows UI Automation against a scratch database. Avalonia's tabs and pop-ups can't be driven that way, so those were only checked by hand.

## 9. The desktop app (Avalonia)

[SystemTrace.Desktop/](../src/SystemTrace.Desktop/) uses **MVVM** (Model-View-ViewModel):

- **Models** are what Core already has.
- **ViewModels** hold what a screen shows. [DashboardViewModel.cs](../src/SystemTrace.Desktop/ViewModels/DashboardViewModel.cs) loads data through Services, exactly like the CLI, and turns it into display-ready rows ([DashboardItems.cs](../src/SystemTrace.Desktop/ViewModels/DashboardItems.cs)). It never touches a control.
- **Views** are `.axaml` files. [MainWindow.axaml](../src/SystemTrace.Desktop/Views/MainWindow.axaml) *binds* to ViewModel properties: `Text="{Binding Summary}"` shows the property, and the screen updates whenever it changes. This is similar to React state, but declared in markup instead of re-rendering in code. Its code-behind file is empty on purpose.

How the pieces connect:

- **Startup:** [Program.cs](../src/SystemTrace.Desktop/Program.cs) starts Avalonia. [App.axaml.cs](../src/SystemTrace.Desktop/App.axaml.cs) creates the window, gives it the ViewModel as its `DataContext`, and starts the first refresh.
- **Generated code:** `[ObservableProperty]` and `[RelayCommand]` come from CommunityToolkit.Mvvm. At compile time they write the change notifications and the `RefreshCommand` the Refresh button binds to. `partial` on a class or property means "the compiler writes the other half".
- **Compiled bindings:** `x:DataType` tells the compiler which ViewModel a view binds to, so a misspelled property name in XAML is a build error instead of a silently empty field.
- **Threading:** the refresh runs the blocking work (event log, WMI, SQLite) inside `Task.Run`, so the window never freezes. After the `await`, code is back on the UI thread, where it's safe to update bound properties.
- **Theme:** colors are defined once per theme in [App.axaml](../src/SystemTrace.Desktop/App.axaml) and follow the Windows light/dark setting.
- **Fonts:** the app uses the system font, not the bundled Inter font. Inter replaces the x in `0x1A` with a multiplication sign, and stop codes must appear exactly as Windows reports them.
- **Copyable text:** data is shown in `SelectableTextBlock` (highlight + Ctrl+C) rather than `TextBlock`, which is display-only. Styles use `:is(TextBlock)` selectors so they apply to both.
- **Row buttons:** inside a list, each row's `DataContext` is the row item, not the dashboard. The Resolve button reaches the dashboard's command with `$parent[ItemsControl].((vm:DashboardViewModel)DataContext).BeginResolveCommand` and passes the row with `CommandParameter="{Binding}"`.
- **Resolve dialog:** a `Border` drawn over the whole window, visible while `ResolveTarget` is set. Writes to the history run on a background thread and are followed by a refresh, so the screen always shows what's stored.
- **Dates are typed, not picked:** the "when" fields accept the CLI's `--at` formats and reuse its parser. A date picker changed its date when the mouse wheel passed over it while scrolling the page.
- **Charts are drawn with plain controls**, not a chart library: each bar is a vertical stack of `Border`s whose heights the ViewModel computes, in a one-row `UniformGrid`. The bucketing (which day, week or month an event falls in) is [Timeline.cs](../src/SystemTrace.Core/Analysis/Timeline.cs) in Core, with tests. There are two charts because their scales differ: a few crashes a month versus hundreds of background errors a day.
- **Scratch databases:** `SystemTrace --history-db test.db` works like the CLI option, for experimenting without touching the real history.

## 10. Live recording

Recording isn't meant to compete with Task Manager's live graphs. Its job is to *keep* the minutes before a crash or freeze, so they can be examined afterwards, and to measure how hard a program pushes each component. Start and Stop sit at the top of the Recordings tab, next to the sessions they produce; a red dot in the tab's header shows a recording is running from anywhere in the app. The recorder belongs to [RecordingsViewModel.cs](../src/SystemTrace.Desktop/ViewModels/RecordingsViewModel.cs), which stops it and saves what's buffered when the app closes.

- **What's read:** [WindowsMetricSource.cs](../src/SystemTrace.Windows/Metrics/WindowsMetricSource.cs) reads Windows performance counters, the same source Task Manager uses, once per second: CPU total and busiest core, memory in use, each physical disk's active time and response time, GPU utilization (busiest engine type, as Task Manager shows it) and VRAM in use. Metric names include their unit ([Metrics.cs](../src/SystemTrace.Core/Models/Metrics.cs)), and a metric the system can't provide is left out, never recorded as 0.
- **Rate counters need two readings:** "CPU %" is the change in busy time between two readings. [CategorySampler.cs](../src/SystemTrace.Windows/Metrics/CategorySampler.cs) reads a whole counter category in one call and keeps the previous reading to compare against, so the first reading only primes it.
- **The recorder:** [Recorder.cs](../src/SystemTrace.Services/Recorder.cs) runs on a background thread with a `PeriodicTimer`. It buffers samples and writes them every 10 seconds, so a sudden power loss loses at most 10 seconds instead of costing a disk write every second. Stopping, or closing the app, writes whatever is buffered. A session that never got a stop time ended unexpectedly, which makes it exactly the recording worth looking at.
- **Storage:** schema version 2 added `recording_sessions` and `samples` ([HistoryStore.cs](../src/SystemTrace.Storage/HistoryStore.cs)). Each sample is one row with that moment's metrics as JSON, because the set of metrics varies by machine (number of disks, whether there's a GPU). Samples are kept until the user deletes the recording. Since 1.4.2 each one is rounded to three decimals and compressed ([PackedJson.cs](../src/SystemTrace.Storage/PackedJson.cs)), about 1.2 MB per hour of recording including the programs.
- **Updating the UI from a background thread:** the recorder reports progress through `IProgress<RecorderStatus>`. The ViewModel passes a `Progress<T>`, which remembers the UI thread it was created on and delivers each report there, so the background thread never touches bound properties directly.
- **Verified saves:** after every save, the recorder opens a *separate* connection and reads back the session's sample count, which is what any other program would see in the file. If it doesn't match what was written, recording stops with an error, and the status line shows the verified count and the file path. It was added while investigating a recording that looked lost. That turned out to be AppData redirection in the tool reading the database (see weak spot 8), not the recorder, but the check is cheap and catches real write failures too.
- **Tests:** [RecorderTests.cs](../tests/SystemTrace.Services.Tests/RecorderTests.cs) drives the recorder with a fake metric source at 20 ms intervals and checks that samples are saved while it runs, all are saved on stop, other connections can write to the same database at the same time, and a failing sensor stops recording with a reason.

## 11. Looking at recordings

- **Recordings tab:** a list of sessions on the left. Selecting one shows a line chart per main metric and a summary table of every metric (min, average, peak, when the peak happened, and time spent at 90% or more). [RecordingsViewModel.cs](../src/SystemTrace.Desktop/ViewModels/RecordingsViewModel.cs) owns it; the dashboard ViewModel holds it as a property, and the tab's `DataContext` binds to that property.
- **Before a crash:** a crash shows "Show recorded load before this crash" when a recording ended within an hour before Windows recorded it. [CrashContext](../src/SystemTrace.Core/Analysis/RecordingAnalysis.cs) takes the last 5 minutes of samples before that point, and says whether the recording ended without stopping (as a crash would leave it) or was stopped normally beforehand (so it may not show the moments leading up to it).
- **A custom control:** [LineChart.cs](../src/SystemTrace.Desktop/Controls/LineChart.cs) draws itself in `Render` with one `StreamGeometry`, instead of being built from XAML elements like the bar charts. That's the right tool for hundreds of points. Its properties are `StyledProperty`s registered with `AffectsRender`, which is how Avalonia knows to redraw when a binding changes them.
- **Downsampling keeps spikes:** a long recording is reduced to about 600 points for drawing, and each point keeps the *highest* value of the seconds it covers. Averaging would erase exactly the one-second spikes worth seeing.
- **CLI:** `systemtrace recording` lists sessions; `systemtrace recording <id>` prints the same summary table.
- **Export:** the Export button on a recording (or `systemtrace recording <id> -o file.json`) writes [RecordingExporter.cs](../src/SystemTrace.Services/RecordingExporter.cs)'s file: every sample at full resolution as columns and rows (in display units, `null` where a metric couldn't be read), per-metric statistics, the hardware, and anything Windows logged during the recording, or up to an hour after one that ended without stopping. Exporting a crash view exports those minutes. Example of why the logged events matter: in one real recording, `llama-server.exe` crashed in the same second available memory reached 2 MB.
- **Hardware context:** [MetricContext.cs](../src/SystemTrace.Core/Analysis/MetricContext.cs) labels metrics using the configuration snapshot nearest the recording: "Disk 1 (C:) active Example SSD 4TB" instead of "Disk 1 active", the CPU's processor count, and ranges against totals ("1.1–7.7 GiB of 8.0 GiB"). With a known total, the chart's top is that total, so a line at the top means full. It's in Core, not the ViewModel, so it has tests.

## 12. Evidence levels, ignoring, and managing data

- **Hardware tests are the strongest evidence.** Windows Memory Diagnostic results (events 1101 passed, 1102 failed, 1103 stopped) become [HardwareTestResult](../src/SystemTrace.Core/Models/DiagnosticEvent.cs)s. A test that found errors, even one stopped early, is a finding of its own, listed above crashes: crash patterns are "consistent with" a cause, but a failed test is the hardware reporting its own fault.
- **Crash files:** the section at the bottom of the Problems tab lists the dump files in `%SystemRoot%\Minidump` (and `MEMORY.DMP`) that belong to the period shown, each matched to the crash that names it ([DumpMatching.cs](../src/SystemTrace.Core/Analysis/DumpMatching.cs)), plus crashes whose dump Windows has since deleted, and hardware test results. A file written just before the period still shows if a crash inside it names the file, since the crash is logged at the next boot. The dashboard's side list has a short version, shown by default only when a Windows debugger is installed; Settings can turn it on or off. Analysis is section 13.
- **The .exe stays put while it runs.** The shared build is one file, and .NET reads libraries from it as they are first needed. Windows lets you move a running .exe, after which recording failed at once with a blank error. [ProgramFile.cs](../src/SystemTrace.Services/ProgramFile.cs) keeps the file open so Windows refuses the move.
- **Resolve versus ignore.** Resolving says "I fixed this as of this date": older occurrences hide, and anything later flags it RECURRED. Ignoring says "this is known and harmless": it hides for good and is never flagged, though it's still collected and charted. Ignoring suits noise that never stops, like a tracing session failing hundreds of times a month, where resolving would only flag RECURRED again straight away. Both are chosen in the same Resolve dialog, and both are rows in the `resolutions` table, with a `kind` column (schema 3).
- **Export:** the Export button writes the same report as `systemtrace report`, for the period shown; both use [ReportExporter.cs](../src/SystemTrace.Services/ReportExporter.cs). The save dialog is the window's job, so the window gives the ViewModel a function to ask for a path ([MainWindow.axaml.cs](../src/SystemTrace.Desktop/Views/MainWindow.axaml.cs)); the ViewModel decides what to write.
- **Catalog version and backfill.** The history stores a fingerprint of the event catalog and interpreter it was collected with ([WindowsEventCatalog.Version](../src/SystemTrace.Windows/Events/WindowsEventCatalog.cs)). When it changes, the next sync re-collects everything the Windows logs still hold, and updates the interpreted fields of events already stored. Without this, the memory tests from before the catalog learned about them would never have been collected.
- **Managing data:** "Settings..." clears every resolution and ignore, or closes the app and deletes the history database. Deleting waits until the app has exited and recording has stopped, because SQLite can't delete an open database. The CLI equivalent is `systemtrace wipe [--everything] --yes`, which only describes what it would do without `--yes`.
- **AppData redirection.** [AppDataRedirection.cs](../src/SystemTrace.Windows/AppDataRedirection.cs) writes a marker file through the normal path and looks for it in every package's private AppData. If it turns up there, the app says so, with the real location. Asking Windows for the process's package identity isn't enough: a process can leave a package's identity but still inherit its file redirection.
- **Partial classes:** the dashboard ViewModel is split by topic across [DashboardViewModel.cs](../src/SystemTrace.Desktop/ViewModels/DashboardViewModel.cs), [.Range.cs](../src/SystemTrace.Desktop/ViewModels/DashboardViewModel.Range.cs) (the custom date range), [.Maintenance.cs](../src/SystemTrace.Desktop/ViewModels/DashboardViewModel.Maintenance.cs) (wipe, the redirection notice) and [.Export.cs](../src/SystemTrace.Desktop/ViewModels/DashboardViewModel.Export.cs). `partial` lets one class live in several files; the compiler joins them.

## 13. Crash dump analysis

A minidump is Windows' own record of a crash, written at the moment it happened. Analysis runs in three steps, each explained in a dialog (or by `systemtrace dumps analyze`) before it runs:

1. **Copy, with one UAC prompt.** `%SystemRoot%\Minidump` is readable only by administrators. Instead of running SystemTrace elevated, [DumpCopier.cs](../src/SystemTrace.Windows/Dumps/DumpCopier.cs) starts a second instance of the same executable with `Verb = "runas"` (which is what makes Windows ask) and a single switch; that instance copies `*.dmp` from that one folder into a `dumps` folder next to the history database and exits. Both `Main`s check for the switch first ([DumpAnalysisService.TryRunElevatedHelper](../src/SystemTrace.Services/DumpAnalysisService.cs)). Copies are kept, so the evidence outlives Windows deleting old dumps. `MEMORY.DMP` isn't copied: it can be as large as RAM.
2. **Read the header.** [KernelDumpReader.cs](../src/SystemTrace.Core/Analysis/KernelDumpReader.cs) reads the 64-bit kernel dump header (`PAGEDU64`): stop code and parameters, exact crash time (rather than the time it was logged at the next boot), Windows build, processor count, and from a small dump's string pool the names of loaded drivers. It's plain byte parsing in Core, so it needs no tools and has tests with a synthetic dump. A stop code that differs from the logged one is pointed out.
3. **Run the debugger.** [WindowsDebugger.cs](../src/SystemTrace.Windows/Dumps/WindowsDebugger.cs) runs Microsoft's console debugger, `cdb.exe`, with `!analyze -v`, and [DebuggerOutputParser.cs](../src/SystemTrace.Core/Analysis/DebuggerOutputParser.cs) keeps the key lines: the blamed module and image, the function, the process, Microsoft's failure bucket and the call stack. The full output is stored too, as evidence. `cdb.exe` comes from the Windows SDK's Debugging Tools, or from WinDbg (Store / `winget install Microsoft.WinDbg`). Windows won't let other programs start WinDbg's copy from inside its app package, but the files can be read, so its engine (about 116 MB) is copied once into SystemTrace's `debugger` folder; WinDbg's install folder is found through the per-user package registry, which needs no admin rights. `ext.dll`, where `!analyze` lives, is loaded by path because a copied engine doesn't find it on its own.

- **Symbols are opt-in network use.** Without symbol files the debugger can't name functions inside Windows. With the checkbox on (the default) it downloads them from Microsoft's symbol server, which receives only file names and IDs, never the dump. They're cached in a `symbols` folder; the first analysis takes minutes, later ones seconds.
- **Interpretation, not proof.** The debugger names where the crash surfaced. When it blames Windows' kernel (`nt`), the cause is usually a driver or faulty hardware that corrupted something first; the app says so instead of reporting "ntoskrnl caused it".
- **Storage:** schema 4 adds `dump_analyses`: one row per dump file, the [DumpAnalysis](../src/SystemTrace.Core/Models/DumpAnalysis.cs) as JSON plus the raw debugger output. Re-analyzing replaces the row. The JSON report includes analyses for its window under `crashDumps`.

## 14. Changes: what was installed, and when

Crashes that start "for no reason" often start right after something was installed: a Windows update, a driver, a motherboard utility. Windows logs these, so SystemTrace collects them like any other event, back as far as the logs reach (often months, before SystemTrace was ever installed).

- **Sources** ([WindowsEventCatalog.cs](../src/SystemTrace.Windows/Events/WindowsEventCatalog.cs)): WindowsUpdateClient 19 (an update installed), Service Control Manager 7045 (a service registered; for a kernel driver this is how it gets loaded), and MsiInstaller 1033/1034 (a Windows Installer product installed or removed). Programs with their own installers don't log themselves, but their drivers and services do.
- **One kind, typed details:** they're `EventKind.SystemChange` with a [SystemChange](../src/SystemTrace.Core/Models/SystemChange.cs) record (stored as `change_json`, schema 5), the same pattern as hardware tests. Because the kind isn't in the analyzer's recurring kinds, changes never become findings or "errors".
- **Update titles are classified** in the interpreter: "Vendor - Class - Version" is a driver from Windows Update; Defender definition updates (several a day) and Store app updates are marked *minor* and hidden by default.
- **Repeats are counted, not listed** ([ChangeTimeline.cs](../src/SystemTrace.Core/Analysis/ChangeTimeline.cs)). Many programs register their driver each time they start (CPU-Z, anti-cheat, motherboard and RGB utilities), so a driver is one group with a count and its first appearance across all history. A first appearance at the very start of the stored log is marked as such: the logs can't say when it really arrived.
- **Installer runs are joined:** changes of one type within 5 minutes become one entry ("and 26 more"), so installing an SDK doesn't fill the list. Drivers are never joined.
- **On the chart:** a diamond above a bar marks real first appearances in that period (not repeats, not minor), with the list on hover. The Changes card lists everything; `systemtrace changes [--since 30d] [--all]` is the CLI version, and the JSON report has a `changes` section.
- **Interpretation stays with the user.** A change next to a crash is a lead, not a cause. `systemtrace compare <date>` compares stability before and after it.

## 15. Deep scan, tabs and progress

- **Inventory** ([WindowsInventoryProvider.cs](../src/SystemTrace.Windows/Inventory/WindowsInventoryProvider.cs)): kernel drivers (WMI `Win32_SystemDriver`, with each file's version, company and date), services (`Win32_Service`), installed programs (the registry's Uninstall keys, the list "Installed apps" shows), Windows updates (`Win32_QuickFixEngineering`) and startup entries (Run keys and Startup folders). No administrator rights needed. Each part is read on its own; one that fails is recorded in the snapshot (`Problems`, `Unreadable`) instead of stopping the scan. [InventoryPaths.cs](../src/SystemTrace.Windows/Inventory/InventoryPaths.cs) turns Windows' several path spellings (`\??\C:\...`, `\SystemRoot\...`, `system32\...`, quoted command lines) into file paths.
- **On Linux** ([LinuxInventoryProvider.cs](../src/SystemTrace.Linux/Inventory/LinuxInventoryProvider.cs)): loaded kernel modules (described by `modinfo`), services (`systemctl`), Debian packages (dpkg's own status file) and autostart entries. A module's path is kept without its kernel version, or one kernel update would look like every driver had changed. Nothing there is counted as "the system's own": every package has a maintainer, and all of it can be updated one by one.
- **Comparison** ([InventoryDiff.cs](../src/SystemTrace.Core/Analysis/InventoryDiff.cs)): items match by category and key; version, file or setting (start mode) differences are changes, the running state isn't. A category one scan couldn't read is left out, so it doesn't look like everything in it was removed. Windows' own components change version with every Windows update, so Microsoft-published changes are counted rather than listed.
- **Storage:** schema 6 adds `inventory_snapshots`, one row per scan, and since schema 10 the items are stored once plus their changes (see Deep scans above); every scan is kept, as an archive of what was installed when.
- **Running parts side by side** ([DeepScan.cs](../src/SystemTrace.Services/DeepScan.cs)): the inventory and the dump analysis are independent, so each runs on a thread-pool thread via `Task.Run`, and `Task.WhenAll` waits for both. Each opens its own database connection, because a SQLite connection mustn't be shared between threads. Progress comes back through `IProgress<T>`; the `Progress<T>` the ViewModel creates delivers reports on the UI thread, whichever thread sent them.
- **Measured progress** ([ProgressTracker.cs](../src/SystemTrace.Desktop/ViewModels/ProgressTracker.cs)): a bar that fills by items done and creeps forward within the current item, plus a countdown that starts from a guess (45 s per dump, 4 s per inventory part) and uses the measured average once an item finishes. A one-second timer keeps it moving. Dump analysis shows it at the top of the dumps card; the footer's busy bar hides meanwhile.
- **Tabs** are the `AppTab` enum (Dashboard, Recordings, System). The selected one is saved in `settings` and restored at start. The header's single Export button follows it ("Export report...", "Export recording...", "Export scan..."), and the dashboard-only controls (period, "show resolved") appear only on the Dashboard tab.
- **CLI:** `systemtrace scan [--no-dumps]` runs the deep scan; `systemtrace inventory [id] [--category drivers] [-o file.json]` lists scans, shows what changed, lists a category or exports a scan.

## 16. Drilling into charts, sortable tables, and packaging

- **Clicking a bar** lists exactly what it counts ([EventBreakdown.cs](../src/SystemTrace.Core/Analysis/EventBreakdown.cs)): the bar's events grouped by kind, source, event ID and subject, with counts and first/last times, so "1,892 hardware errors" becomes "all one WHEA-Logger 17 from one PCIe root port, all day". A crash bar lists its crashes and what was installed that day. Each bar is a `Button` styled to look like a plain bar (`Button.bar` in App.axaml).
- **Sortable inventory:** the System tab uses Avalonia's official `DataGrid` (package `Avalonia.Controls.DataGrid`, MIT): click a header to sort, again to reverse. Columns that show formatted text sort by a typed value through `SortMemberPath` (dates as dates, sizes by bytes). Sizes are each driver file's size, and the size a program's installer reported (registry `EstimatedSize`), which can be missing or approximate.
- **Windows updates left out of scans:** `Win32_QuickFixEngineering` lists only a handful of updates on current Windows, which is worse than Windows Update's own history. Updates are covered by the Changes timeline (from the logs) instead; comparisons skip the category so older scans that have it don't show them as removed.
- **Packaging** ([scripts/publish.ps1](../scripts/publish.ps1)): `dotnet publish` with `--self-contained` (the .NET runtime is inside the .exe), `PublishSingleFile` (one file; native libraries such as SQLite's are unpacked on first run), and compression. The CLI is renamed `systemtrace-cli.exe` in the package because Windows file names ignore case, and `systemtrace.exe` would replace `SystemTrace.exe`. Not yet code-signed: that's what removes SmartScreen's warning. For Linux it makes a `.tar.gz`, because a zip made on Windows can't say which files may be run as programs.

## 17. Which programs used what

- **Reading:** [WindowsProcessSource.cs](../src/SystemTrace.Windows/Metrics/WindowsProcessSource.cs) reads the "Process" counter category (CPU, private working set, I/O per process) and the "GPU Engine" and "GPU Process Memory" categories (GPU use and VRAM, named by process ID; the Process category's "ID Process" maps them back). Instances of one program ("chrome", "chrome#1", ...) are added up into one row. CPU is divided by the logical processor count, as Task Manager does, so 5% on a 20-thread CPU is one core fully busy. Per-process GPU is the busiest engine type after adding that type's engines ([CounterMath.GpuByProcess](../src/SystemTrace.Windows/Metrics/CounterMath.cs)), matching Task Manager's GPU column.
- **How often, and how much:** every 5 s (`Recorder.ProcessInterval`), since reading every process costs about 70 ms. Only the busiest programs are kept: the top 8 by each of CPU, memory, disk, GPU and VRAM ([ProcessAnalysis.Busiest](../src/SystemTrace.Core/Analysis/ProcessAnalysis.cs)), usually 15 to 25 per reading. Stored in `process_samples` (schema 7), one compressed JSON list per reading. SystemTrace itself is always kept, so its own cost shows.
- **Summary:** per program, average and peak CPU (and when), peak memory, average disk, average and peak GPU, peak VRAM. Averages count 0 for readings where a program wasn't among the busiest, which makes small averages approximate but keeps the busy ones exact. Shown as a sortable table under each recording (and in the minutes before a crash), included in the recording export as `programs`, and printed by `systemtrace recording <id>`.
