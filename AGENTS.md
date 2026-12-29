# Notes for AI assistants (and new contributors)

SystemTrace collects evidence about a PC (logs, crashes, dumps, load, inventory), keeps it in a local database, and
connects it over time. C# on .NET 10, Avalonia for the window, SQLite for storage. `README.md` covers what it does.

## Commands

```powershell
dotnet run --project src/SystemTrace.Desktop -- --history-db test.db   # the app, on a throwaway database
dotnet run --project src/SystemTrace.Cli -- --help                     # the command line
dotnet test                                                            # every test (Windows)
./scripts/lab/run.ps1                                                  # broken-on-purpose Linux containers (needs Docker)
./scripts/lab/window.ps1                                               # the window on Linux, in your browser (needs Docker)
./scripts/publish.ps1                                                  # the shareable zip
dotnet run --project tools/SystemTrace.Screenshots                     # redraw the README's pictures, from a made-up PC
```

## Structure

| Project | Job | May use |
|---|---|---|
| `SystemTrace.Core` | Models and analysis. No files, no OS calls, so it's tested with made-up data | Nothing else here |
| `SystemTrace.Windows`, `SystemTrace.Linux` | Read one operating system | Core |
| `SystemTrace.Storage` | The SQLite history. `HistoryStore.cs` holds every query and the migrations | Core |
| `SystemTrace.Services` | Combines the above: recorder, deep scan, dump analysis, exports | All of the above |
| `SystemTrace.Desktop`, `SystemTrace.Cli` | Show it. Anything both need belongs in Services | Services |

## Rules

1. **Never invent data.** What can't be read is `null` and shown as unavailable, never `0` or a guess.
2. **Never test on the real database** (`%LOCALAPPDATA%\SystemTrace`). Pass `--history-db`; the window then says "Test database".
3. **No real personal data in the repository**: no computer names, user names or hardware from a real PC, also not in tests.
4. **Least privilege.** The app runs without administrator rights. The one exception, `DumpCopier`, only reads crash dumps
   and hands them over a pipe. Don't add writing, or input it acts on, to that helper.
5. **Tests don't assume rights.** Lab containers run as an ordinary user with no capabilities and check that from inside.
   A check must fail when the thing it tests is broken: try it once before trusting it.
   The window's own logic (saved choices, live graphs) is tested in `SystemTrace.Desktop.Tests`, without opening a window.
6. **Every export goes through `ExportFile`**, and what counts as personal is one list,
   `ReportRedactor`. Add a rule there, not in an exporter.
7. **Migrations are only ever added**, at the end of the list in `HistoryStore`. Never edit an old one.
8. **Only `PlatformServices` asks which system this is.** What differs per system goes behind `IPlatform`; what one can't do is
   null there, and hidden or explained.
9. A crash next to a change is a lead, not proof. Word findings that way.

## Versions

0.x was the command-line start and 1.0 the desktop app. The second number goes up for a substantial batch of features, the
third for fixes. A fix for an older problem still gets the next number; its notes say which version the problem came from.
1.3.0 is the first stable release: it works on several PCs with no known serious bugs. 1.4 and later are steps in the
window redesign and Linux support; 2.0.0 is when both are finished enough to rely on. Group work into few commits, and
tag only a real release.

Warnings are errors. Comments say why, not what.
