using SystemTrace.Core;
using System.Globalization;
using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Cli;

/// <summary>Commands that read or annotate the local history: resolve, note, compare, history.</summary>
internal static class HistoryCommands
{
    public static async Task<int> ResolveAsync(string id, string? atText, string? note, string? historyPath, CancellationToken cancellationToken)
    {
        if (!SinceParser.TryParsePointInTime(atText ?? "now", DateTimeOffset.Now, out var at))
        {
            return await FailAsync("Invalid --at value. Use a date like 2026-11-08, a date and time like \"2026-11-08 14:30\", or 3d for three days ago.");
        }

        using var store = History.Open(historyPath);
        var findings = await LoadAllFindingsAsync(store, cancellationToken);
        if (await FindAsync(findings, id) is not { } finding)
        {
            return 1;
        }

        store.SetResolution(new FindingResolution(finding.Key, at, note));
        Console.WriteLine($"Resolved [{finding.ShortId}] {finding.Title} as of {TextFormat.DateTime(at)}.");

        // Say immediately if it has already happened again since the given date.
        var events = store.GetEvents();
        var resolved = FindingReview.Review(EventAnalyzer.Analyze(events), events, store.GetResolutions())
            .First(f => f.Key == finding.Key);
        Console.WriteLine(resolved.State == FindingState.Recurred
            ? $"It has occurred {resolved.CountSinceResolved} time(s) since then, so it shows as RECURRED."
            : "Older occurrences are now hidden by default. If it happens again it will be flagged RECURRED.");
        return 0;
    }

    public static async Task<int> UnresolveAsync(string id, string? historyPath, CancellationToken cancellationToken)
    {
        using var store = History.Open(historyPath);
        var findings = await LoadAllFindingsAsync(store, cancellationToken);
        if (await FindAsync(findings, id) is not { } finding)
        {
            return 1;
        }

        Console.WriteLine(store.RemoveResolution(finding.Key)
            ? $"[{finding.ShortId}] {finding.Title} is active again."
            : $"[{finding.ShortId}] {finding.Title} was not resolved or ignored.");
        return 0;
    }

    /// <summary>Hides a finding for good: for known, harmless noise that would otherwise keep recurring.</summary>
    public static async Task<int> IgnoreAsync(string id, string? note, string? historyPath, CancellationToken cancellationToken)
    {
        using var store = History.Open(historyPath);
        var findings = await LoadAllFindingsAsync(store, cancellationToken);
        if (await FindAsync(findings, id) is not { } finding)
        {
            return 1;
        }

        store.SetResolution(new FindingResolution(finding.Key, DateTimeOffset.Now, note) { Kind = ResolutionKind.Ignored });
        Console.WriteLine($"Ignoring [{finding.ShortId}] {finding.Title}. It is still collected and charted, but hidden and never flagged.");
        Console.WriteLine($"Undo with: systemtrace unresolve {finding.ShortId}");
        return 0;
    }

    /// <summary>Clears resolutions and ignores, or deletes the whole history. Does nothing without --yes.</summary>
    public static async Task<int> WipeAsync(bool everything, bool confirmed, string? historyPath)
    {
        var path = Path.GetFullPath(historyPath ?? HistoryStore.DefaultPath);
        if (!confirmed)
        {
            Console.WriteLine(everything
                ? $"This would permanently delete {string.Join(", ", DataRemoval.Folders(path).Prepend(path))}: all collected events, recordings, scans, notes and resolutions, and any copied crash dumps, debugger and symbol files listed."
                  + " Events still in the system's logs can be collected again; recordings and anything the system has since deleted cannot."
                : $"This would remove every resolution and ignore from {path}, making all findings active again. History itself is kept.");
            Console.WriteLine("Add --yes to do it.");
            return 1;
        }

        if (everything)
        {
            IReadOnlyList<string> deleted;
            try
            {
                deleted = DataRemoval.DeleteAll(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return await FailAsync($"{(File.Exists(path) ? "Nothing was deleted" : "The history was deleted, but not everything beside it")}: {ex.Message} Close SystemTrace first if it's open.");
            }

            Console.WriteLine(deleted.Count == 0 ? $"Nothing to delete at {path}." : $"Deleted: {string.Join(", ", deleted)}");
            return 0;
        }

        using var store = HistoryStore.Open(path);
        Console.WriteLine($"Removed {ProblemLoader.ClearAnswers(store)} resolution(s) and ignore(s).");
        await Task.CompletedTask;
        return 0;
    }

    public static async Task<int> AddNoteAsync(string text, string? atText, string? historyPath)
    {
        if (!SinceParser.TryParsePointInTime(atText ?? "now", DateTimeOffset.Now, out var at))
        {
            return await FailAsync("Invalid --at value. Use a date like 2026-11-08, a date and time like \"2026-11-08 14:30\", or 3d for three days ago.");
        }

        using var store = History.Open(historyPath);
        var saved = store.AddNote(at, text);
        Console.WriteLine($"Saved note #{saved.Id} at {TextFormat.DateTime(saved.At)}: {saved.Text}");
        Console.WriteLine($"Compare stability before and after it with: systemtrace compare {saved.Id}");
        return 0;
    }

    public static int ListNotes(string? historyPath)
    {
        using var store = History.Open(historyPath);
        var notes = store.GetNotes();
        if (notes.Count == 0)
        {
            Console.WriteLine("No notes yet. Add one with: systemtrace note add \"Disabled XMP\" [--at 2026-11-24]");
        }

        foreach (var note in notes)
        {
            Console.WriteLine($"  #{note.Id,-4} {TextFormat.DateTime(note.At)}  {note.Text}");
        }

        return 0;
    }

    public static async Task<int> CompareAsync(string target, string? historyPath, CancellationToken cancellationToken)
    {
        using var store = History.OpenToUpdate(historyPath);
        await SyncIfPossibleAsync(store, cancellationToken);

        var now = DateTimeOffset.Now;
        string label;
        DateTimeOffset pivot;
        if (long.TryParse(target, NumberStyles.None, CultureInfo.InvariantCulture, out var noteId))
        {
            if (store.GetNotes().FirstOrDefault(n => n.Id == noteId) is not { } note)
            {
                return await FailAsync($"There is no note #{noteId}. List notes with: systemtrace note list");
            }

            pivot = note.At;
            label = $"note #{note.Id}: {note.Text}";
        }
        else if (SinceParser.TryParsePointInTime(target, now, out pivot))
        {
            label = "the given time";
        }
        else
        {
            return await FailAsync("Compare around a note number (systemtrace note list) or a date like 2026-11-24.");
        }

        if (pivot > now)
        {
            return await FailAsync($"{TextFormat.DateTime(pivot)} is in the future, so there is nothing to compare yet.");
        }

        var snapshots = store.GetSnapshots();
        var before = snapshots.LastOrDefault(s => s.TakenAt <= pivot);
        var after = snapshots.LastOrDefault(s => s.TakenAt > pivot);
        var comparison = BeforeAfterComparison.Create(
            store.GetEvents(),
            store.GetLogCoverage(),
            pivot,
            now,
            before is null ? null : store.LoadSnapshot(before.Id),
            after is null ? null : store.LoadSnapshot(after.Id));

        CompareOutput.WriteText(Console.Out, comparison, label, before, after);
        return 0;
    }

    /// <summary>Lists recording sessions, or summarizes one: minimum, average and peak of each metric.</summary>
    public static async Task<int> ShowRecordingAsync(
        long? sessionId, string? outputPath, bool redact, string? historyPath, CancellationToken cancellationToken)
    {
        using var store = History.OpenForReading(historyPath);
        var sessions = store.GetRecordingSessions();
        if (sessionId is null && outputPath is not null)
        {
            return await FailAsync("Give the recording number to export, e.g. systemtrace recording 3 -o recording.json");
        }

        if (outputPath is not null && sessions.FirstOrDefault(s => s.Id == sessionId) is { } toExport)
        {
            var result = await RecordingExporter.ExportAsync(store, RecordingExportRequest.ForSession(toExport), outputPath, redact, cancellationToken);
            Console.WriteLine($"Wrote {result.Path} ({ByteSize.Text(result.Bytes)}): {result.SampleCount} samples and {result.EventCount} logged events.");
            return 0;
        }

        if (sessionId is null)
        {
            if (sessions.Count == 0)
            {
                Console.WriteLine("No recordings yet. Start one in the desktop app's Live recording card.");
            }

            foreach (var s in sessions)
            {
                var end = s.StoppedAt is { } stopped ? TextFormat.DateTime(stopped) : "ended without stopping (crash or power loss?)";
                Console.WriteLine($"  #{s.Id,-4} {TextFormat.DateTime(s.StartedAt)} .. {end}  {s.SampleCount} samples");
            }

            return 0;
        }

        if (sessions.FirstOrDefault(s => s.Id == sessionId) is not { } session)
        {
            return await FailAsync($"There is no recording #{sessionId}. List them with: systemtrace recording");
        }

        var samples = store.GetSamples(session.StartedAt, session.StoppedAt ?? DateTimeOffset.MaxValue);
        Console.WriteLine($"Recording #{session.Id}: {TextFormat.DateTime(session.StartedAt)}, {samples.Count} samples kept"
            + (session.StoppedAt is null ? ", ended without stopping" : string.Empty));
        Console.WriteLine();
        Console.WriteLine($"  {"Metric",-26} {"Min",9} {"Average",9} {"Peak",9}  {"Peak at",-8}  Time at or above {RecordingAnalysis.HighThreshold:0}%");
        foreach (var m in RecordingAnalysis.Summarize(samples, session.Interval))
        {
            var unit = m.Display.Unit == "%" ? "%" : " " + m.Display.Unit;
            string Value(double v) => string.Create(CultureInfo.InvariantCulture, $"{v:0.0}{unit}");
            var high = m.Display.IsPercent ? string.Create(CultureInfo.InvariantCulture, $"{m.TimeAtOrAboveHigh.TotalSeconds:0} s") : "-";
            Console.WriteLine($"  {m.Display.Label,-26} {Value(m.Min),9} {Value(m.Average),9} {Value(m.Max),9}  {m.MaxAt.LocalDateTime:HH:mm:ss}  {high}");
        }

        var programs = ProcessAnalysis.Summarize(store.GetProcessSamples(session.StartedAt, session.StoppedAt ?? DateTimeOffset.MaxValue));
        if (programs.Count > 0)
        {
            const double MiB = 1024.0 * 1024;
            Console.WriteLine();
            Console.WriteLine($"  Busiest programs (of {programs.Count}; CPU as a share of the whole processor):");
            Console.WriteLine($"  {"Program",-30} {"Avg CPU",8} {"Peak CPU",9} {"Peak memory",12} {"Avg GPU",8} {"Peak VRAM",10}");
            foreach (var p in programs.Take(12))
            {
                var gpu = p.AverageGpuPercent is { } g ? string.Create(CultureInfo.InvariantCulture, $"{g:0.0}%") : "-";
                var vram = p.PeakGpuDedicatedBytes is { } v && v > 0 ? string.Create(CultureInfo.InvariantCulture, $"{v / MiB:0} MB") : "-";
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"  {p.Name,-30} {p.AverageCpuPercent,7:0.0}% {p.PeakCpuPercent,8:0.0}% {p.PeakPrivateBytes / MiB,9:0} MB {gpu,8} {vram,10}"));
            }
        }

        return 0;
    }

    public static int ShowHistory(string? historyPath)
    {
        using var store = History.OpenForReading(historyPath);
        var events = store.GetEvents();
        TextFormat.Field(Console.Out, "Database", store.DatabasePath);
        if (PlatformServices.Current.StorageRedirectionNotice(store.DatabasePath) is { } notice)
        {
            Console.WriteLine($"  NOTE: {notice}");
        }
        TextFormat.Field(Console.Out, "Events", events.Count == 0
            ? "none yet (run systemtrace events)"
            : $"{events.Count} from {TextFormat.DateTime(events[0].Timestamp)} to {TextFormat.DateTime(events[^1].Timestamp)}");

        var snapshots = store.GetSnapshots();
        TextFormat.Field(Console.Out, "Snapshots", snapshots.Count == 0 ? "none yet (run systemtrace config)" : $"{snapshots.Count}");
        foreach (var snapshot in snapshots)
        {
            Console.WriteLine($"  #{snapshot.Id,-4} {TextFormat.DateTime(snapshot.TakenAt)}");
        }

        var recordings = store.GetRecordingSessions();
        TextFormat.Field(Console.Out, "Recordings", $"{recordings.Count} ({store.CountSamples()} samples kept)");
        foreach (var recording in recordings)
        {
            var end = recording.StoppedAt is { } stopped ? TextFormat.DateTime(stopped) : "did not stop cleanly";
            Console.WriteLine($"  #{recording.Id,-4} {TextFormat.DateTime(recording.StartedAt)} .. {end}  {recording.SampleCount} samples");
        }

        var notes = store.GetNotes();
        TextFormat.Field(Console.Out, "Notes", $"{notes.Count}");
        foreach (var note in notes)
        {
            Console.WriteLine($"  #{note.Id,-4} {TextFormat.DateTime(note.At)}  {note.Text}");
        }

        var resolutions = store.GetResolutions().Values.OrderBy(r => r.ResolvedAt).ToList();
        TextFormat.Field(Console.Out, "Resolved", $"{resolutions.Count}");
        foreach (var resolution in resolutions)
        {
            var note = resolution.Note is null ? string.Empty : $"  ({resolution.Note})";
            Console.WriteLine($"  [{FindingReview.ShortId(resolution.Key)}] {TextFormat.DateTime(resolution.ResolvedAt)}  {resolution.Key}{note}");
        }

        return 0;
    }

    private static async Task<IReadOnlyList<Finding>> LoadAllFindingsAsync(HistoryStore store, CancellationToken cancellationToken)
    {
        await SyncIfPossibleAsync(store, cancellationToken);
        var events = store.GetEvents();
        return FindingReview.Review(EventAnalyzer.Analyze(events), events, store.GetResolutions());
    }

    private static async Task SyncIfPossibleAsync(HistoryStore store, CancellationToken cancellationToken)
    {
        if (PlatformServices.Current.Events is { } provider)
        {
            await HistorySync.SyncAsync(store, provider, cancellationToken);
        }
    }

    // IDs may be given as a prefix, as long as it is unambiguous.
    private static async Task<Finding?> FindAsync(IReadOnlyList<Finding> findings, string id)
    {
        var matches = findings.Where(f => f.ShortId.StartsWith(id.Trim().Trim('[', ']'), StringComparison.OrdinalIgnoreCase)).ToList();
        switch (matches.Count)
        {
            case 1:
                return matches[0];
            case 0:
                await Console.Error.WriteLineAsync($"No finding has the id '{id}'. Run systemtrace events --since all to see finding ids.");
                return null;
            default:
                await Console.Error.WriteLineAsync($"'{id}' matches {matches.Count} findings; give more characters of the id.");
                return null;
        }
    }

    private static async Task<int> FailAsync(string message)
    {
        await Console.Error.WriteLineAsync(message);
        return 2;
    }
}
