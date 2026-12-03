using Avalonia.Media;
using SystemTrace.Core.Models;

namespace SystemTrace.Desktop.ViewModels;

// Display-ready rows. The View only shows text; every formatting decision is made in C#,
// where it can be read and changed in one place.

/// <param name="Since">The value SinceParser understands, e.g. "30d" or "all"; <see cref="Custom"/> for a chosen range.</param>
public sealed record WindowOption(string Label, string Since)
{
    public const string Custom = "custom";

    public bool IsCustom => Since == Custom;
}

/// <param name="Outcome">"Passed", "Failed", or "Stopped after finding errors".</param>
public sealed record TestItem(string When, string Name, string Outcome, string Summary, bool FoundErrors);

/// <param name="Detail">Size, and the crash it belongs to (or that it's no longer on disk).</param>
/// <param name="Header">What the dump's own header says (stop code, build, crash time); null if not analyzed.</param>
/// <param name="Debugger">What the debugger blames, in a line or two; null if it hasn't run.</param>
/// <param name="Warning">A caution about the analysis, e.g. that the kernel itself is blamed or symbols were missing.</param>
/// <param name="Stack">The crashing thread's call stack, innermost first; empty if unknown.</param>
public sealed record DumpItem(
    string When, string FileName, string Detail, bool OnDisk, string? Header, string? Debugger, string? Warning, IReadOnlyList<string> Stack)
{
    public bool HasHeader => Header is not null;

    public bool HasDebugger => Debugger is not null;

    public bool HasWarning => Warning is not null;

    public bool HasStack => Stack.Count > 0;
}

/// <param name="Key">The finding's stable key, used when resolving it.</param>
/// <param name="Span">"first, last" seen dates, or one date if they're the same day.</param>
/// <param name="Status">Resolution state in words, or null for an unresolved finding.</param>
/// <param name="Dates">Every occurrence, newest first.</param>
public sealed record FindingItem(
    string Key, string ShortId, string Title, string Occurrences, string Span, string? Status, FindingState State, IReadOnlyList<string> Dates)
{
    /// <summary>With one or two occurrences, the First and Last columns already show every date.</summary>
    public bool HasDateList => Dates.Count > 2;

    public bool HasNoDateList => !HasDateList;

    public string DateListHeader => $"All {Dates.Count} dates";

    public bool IsRecurred => State == FindingState.Recurred;

    /// <summary>Resolved or ignored: shown muted, only when "Show resolved and ignored" is on.</summary>
    public bool IsSettled => State is FindingState.Resolved or FindingState.Ignored;

    public bool HasStatus => Status is not null;

    /// <summary>Active findings can be resolved or ignored; the others can be made active again.</summary>
    public bool CanResolve => State == FindingState.Active;

    public bool CanUnresolve => State != FindingState.Active;

    public string UndoLabel => State == FindingState.Ignored ? "Stop ignoring" : "Unresolve";
}

/// <param name="DetectedAt">When Windows recorded the incident; used to find the recording before it.</param>
/// <param name="HasRecording">A live recording ended within the hour before this incident.</param>
public sealed record CrashItem(string When, string Kind, string? StopCode, string Notes, string Evidence, DateTimeOffset DetectedAt, bool HasRecording);

public sealed record ConfigurationLine(string Label, string Value);

public sealed record NoteItem(string Id, string When, string Text);

/// <summary>One colored part of a stacked bar.</summary>
public sealed record ChartSegment(double Height, IBrush Brush);

/// <param name="Label">Axis label; empty for bars between labels, so they don't overlap.</param>
/// <param name="Segments">Top to bottom, as a vertical StackPanel draws them.</param>
/// <param name="Start">The period this bar covers, so clicking it can list exactly what it counts.</param>
/// <param name="IsIncidentChart">True on the crash chart, false on the other-errors chart.</param>
public sealed record ChartBar(string Label, IReadOnlyList<ChartSegment> Segments, string Tooltip, DateTimeOffset Start, DateTimeOffset End, string Range, bool IsIncidentChart)
{
    /// <summary>Labeled bars get a faint vertical guide line, so a bar can be traced down to its date.</summary>
    public bool HasLabel => Label.Length > 0;

    /// <summary>What changed on the system during this bar's period (updates, new drivers, programs), or null.</summary>
    public string? ChangeTooltip { get; init; }

    public bool HasChange => ChangeTooltip is not null;
}

public sealed record LegendItem(string Name, IBrush Brush, int Count);

/// <param name="Type">"Windows update", "Driver registered", ...</param>
/// <param name="Detail">How often and since when, and the installed file; null when there's nothing to add.</param>
/// <param name="Others">The rest of the same installer run, e.g. the other 26 packages of an SDK install.</param>
/// <param name="IsDriver">Drivers run in the kernel, where a fault is a crash, so they're shown more prominently.</param>
public sealed record ChangeItem(string When, string Type, string Name, string? Detail, IReadOnlyList<string> Others, bool IsDriver)
{
    public bool HasDetail => Detail is not null;

    public bool HasOthers => Others.Count > 0;

    public string OthersLabel => $"and {Others.Count} more";
}

/// <param name="Count">How many times; empty for a change marker.</param>
/// <param name="What">The kind and subject, e.g. "Hardware error: PCI Express Root Port (DEV_1234)".</param>
/// <param name="Source">Where it was logged, e.g. "WHEA-Logger 17", so it can be found in Event Viewer.</param>
/// <param name="When">The time, or the first and last time for a repeated event.</param>
public sealed record BarDetailRow(string Count, string What, string Source, string When);
