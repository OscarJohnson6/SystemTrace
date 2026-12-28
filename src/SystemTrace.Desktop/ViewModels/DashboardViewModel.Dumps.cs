using SystemTrace.Core;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemTrace.Core.Models;
using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Desktop.ViewModels;

// Crash dump analysis: the dialog that explains each step before it runs, and how results appear in the dumps card.
public sealed partial class DashboardViewModel
{
    // Analyses saved by earlier runs, by dump file name; loaded with each refresh.
    private Dictionary<string, DumpAnalysis> _dumpAnalyses = new(StringComparer.OrdinalIgnoreCase);

    private DumpAnalysisStatus? _dumpStatus;

    /// <summary>Shown at the top of the dumps card while analysis runs. 45 s per dump until real timings exist.</summary>
    public ProgressTracker DumpProgress { get; } = new(defaultSecondsPerItem: 45);

    [ObservableProperty]
    public partial bool IsDumpDialogOpen { get; set; }

    /// <summary>Step 1 in words: what will be copied, and that Windows will ask for permission.</summary>
    [ObservableProperty]
    public partial string DumpCopyStep { get; set; } = string.Empty;

    /// <summary>Step 2 in words: which debugger will run, or what's missing.</summary>
    [ObservableProperty]
    public partial string DumpDebuggerStep { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool DumpHasDebugger { get; set; }

    [ObservableProperty]
    public partial bool DumpUseSymbolServer { get; set; } = true;

    [ObservableProperty]
    public partial bool DumpReanalyze { get; set; }

    /// <summary>Shown under the dumps list: how many dumps haven't been analyzed.</summary>
    [ObservableProperty]
    public partial string? DumpsPending { get; set; }

    /// <summary>Asks the Problems view to open its crash files section and scroll to it.</summary>
    public event EventHandler? CrashFilesRequested;

    [RelayCommand]
    private void OpenCrashFiles()
    {
        SelectedTab = (int)AppTab.Problems;
        DumpsExpanded = true;
        CrashFilesRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task OpenDumpDialogAsync()
    {
        var status = await Task.Run(() =>
        {
            using var store = HistoryStore.Open(_historyPath);
            return DumpAnalysisService.GetStatus(store);
        });
        _dumpStatus = status;

        DumpCopyStep = status.ToCopy.Count == 0
            ? "All dumps in C:\\Windows\\Minidump are already copied."
            : $"Copy {status.ToCopy.Count} dump(s) from C:\\Windows\\Minidump to {DisplayPath.Shorten(DumpAnalysisService.DumpsFolder(_historyPath))}. "
              + "That folder is readable only by administrators, so Windows will ask for permission. The elevated copy does nothing else, "
              + "and keeping copies means the evidence survives Windows deleting old dumps.";

        var debugger = status.Debugger;
        DumpHasDebugger = debugger?.Ready is not null || debugger?.WinDbgPackageFolder is not null;
        DumpDebuggerStep = debugger switch
        {
            { Ready: { } ready, WinDbgPackageFolder: null } =>
                $"Run the Windows debugger's \"!analyze -v\" on each dump, using {ready.Source}.",
            { WinDbgPackageFolder: not null } =>
                $"Run the Windows debugger's \"!analyze -v\" on each dump. WinDbg {debugger.WinDbgVersion} is installed, but Windows doesn't let other "
                + string.Create(CultureInfo.InvariantCulture, $"programs run it from its app package, so its engine ({ByteSize.Text(debugger.CopySizeBytes)}) is copied once to ")
                + $"{DisplayPath.Shorten(DumpAnalysisService.DebuggerFolder(_historyPath))}.",
            _ => "No Windows debugger is installed, so only each dump's header is read (stop code, crash time, Windows build). "
                 + "For the debugger's analysis of which driver or function crashed, install WinDbg (winget install Microsoft.WinDbg) and analyze again.",
        };

        IsDumpDialogOpen = true;
    }

    /// <summary>Under the Get WinDbg button: what clicking it does, then how it went.</summary>
    [ObservableProperty]
    public partial string DebuggerInstallNote { get; set; } =
        $"Optional. Opens a window running \"{DumpAnalysisService.InstallDebuggerCommand}\", Microsoft's own package manager, "
        + "where you confirm the install. SystemTrace doesn't include WinDbg, so the app stays small for people who never need it.";

    [RelayCommand]
    private async Task InstallDebuggerAsync(CancellationToken cancellationToken)
    {
        DebuggerInstallNote = "Waiting for the install window to finish...";
        var outcome = await DumpAnalysisService.InstallDebuggerAsync(_historyPath, cancellationToken);
        if (outcome == SystemTrace.Windows.Dumps.DebuggerInstallOutcome.Installed)
        {
            // Show the dialog again with the new debugger found, so the next step is simply Analyze.
            await OpenDumpDialogAsync();
            Status = "WinDbg is installed. Analyze dumps now includes the debugger's analysis.";
            return;
        }

        DebuggerInstallNote = outcome switch
        {
            SystemTrace.Windows.Dumps.DebuggerInstallOutcome.OpenedStore =>
                "winget isn't available on this PC, so WinDbg's Microsoft Store page was opened. Install it there, then open this dialog again.",
            null => "Dump analysis with WinDbg only works on Windows.",
            _ => "WinDbg wasn't found after the install window closed. The window showed winget's reason; "
                 + "you can also run the command yourself in a terminal, then open this dialog again.",
        };
    }

    [RelayCommand]
    private void CancelDumpDialog() => IsDumpDialogOpen = false;

    [RelayCommand]
    private async Task AnalyzeDumpsAsync(CancellationToken cancellationToken)
    {
        IsDumpDialogOpen = false;
        var debugger = _dumpStatus?.Debugger;
        var copyEngine = debugger?.WinDbgPackageFolder is not null;
        var useSymbols = DumpUseSymbolServer;
        var reanalyze = DumpReanalyze;

        IsBusy = true;
        DumpsExpanded = true;
        Status = "Analyzing crash dumps; progress is shown under Crash files.";
        DumpProgress.Start("Preparing...");
        var progress = new Progress<DumpAnalysisProgress>(p => DumpProgress.Report(p.Message, p.Done, p.Total));
        try
        {
            var run = await Task.Run(
                async () =>
                {
                    using var store = HistoryStore.Open(_historyPath);
                    return await DumpAnalysisService.RunAsync(store, copyEngine, useSymbols, reanalyze, progress, cancellationToken);
                },
                cancellationToken);

            IsBusy = false;
            await RefreshCommand.ExecuteAsync(null);
            Status = run.Problem ?? (run.Analyzed == 0
                ? "Nothing new to analyze. Tick \"Analyze all copied dumps again\" to redo them."
                : $"Analyzed {run.Analyzed} dump(s), {run.WithDebugger} with the debugger. The results are under each dump.");
        }
#pragma warning disable CA1031 // The UI boundary: any failure is shown to the user instead of crashing the app.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Status = $"Dump analysis failed: {ProgramFile.Describe(ex)}";
        }
        finally
        {
            DumpProgress.Stop();
            IsBusy = false;
        }
    }

    private DumpItem ToDumpItem(DumpEntry d)
    {
        var crash = d.Crash?.BugCheck is { } bugCheck ? $"{bugCheck.Signature} {bugCheck.Name}" : null;
        var size = d.SizeBytes is { } bytes ? ByteSize.Text(bytes) : null;
        var analysis = _dumpAnalyses.GetValueOrDefault(d.FileName);
        var detail = d.OnDisk
            ? string.Join(", ", new[] { size, crash ?? "no matching crash in this period" }.OfType<string>())
            : analysis is null
                ? $"{crash}: no longer on disk (Windows deletes older dumps)"
                : $"{crash}: deleted by Windows, but SystemTrace kept a copy";

        string? header = null;
        string? debugger = null;
        string? warning = null;
        IReadOnlyList<string> stack = [];
        if (analysis?.Header is { } h)
        {
            var at = h.CrashTime is { } time ? $", crashed {Format(time)}" : string.Empty;
            header = string.Create(CultureInfo.InvariantCulture, $"Dump says {h.BugCheck}{at}, Windows build {h.BuildNumber}");
            if (d.Crash?.BugCheck is { } logged && logged.Code != h.BugCheck.Code)
            {
                warning = "The dump's stop code differs from the one Windows logged for this crash.";
            }
        }
        else if (analysis?.HeaderError is { } headerError)
        {
            header = $"Dump header unreadable: {headerError}";
        }

        if (analysis?.Debugger is { } findings)
        {
            var blamed = findings.ImageName ?? findings.ModuleName ?? "nothing named";
            debugger = $"Debugger blames {blamed}"
                + (findings.SymbolName is null ? string.Empty : $" at {findings.SymbolName}")
                + (findings.ProcessName is null ? string.Empty : $", process {findings.ProcessName}")
                + (findings.FailureBucket is null ? string.Empty : $"{Environment.NewLine}Bucket {findings.FailureBucket}");
            stack = findings.Stack;
            warning ??= findings.SymbolsMissing
                ? "The debugger reported missing symbols, so what it blames is less reliable."
                : findings.BlamesKernel
                    ? "Windows' own kernel is blamed. That usually means a driver or faulty hardware (such as memory) corrupted something the kernel later tripped over."
                    : null;
        }
        else if (analysis?.DebuggerError is { } error)
        {
            debugger = error;
        }

        return new DumpItem(Format(d.Time), d.FileName, detail, d.OnDisk, header, debugger, warning, stack);
    }

    // How many dumps on disk have no analysis yet; shown as a hint next to the Analyze button.
    private void ShowDumpsPending(IReadOnlyList<DumpEntry> entries)
    {
        var pending = entries.Count(e => e.OnDisk && _dumpAnalyses.GetValueOrDefault(e.FileName) is not { Debugger: not null });
        DumpsPending = pending == 0 ? null : $"{pending} not analyzed with the debugger yet.";
    }
}
