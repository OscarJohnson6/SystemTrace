using CommunityToolkit.Mvvm.ComponentModel;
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
/// <param name="Dates">Occurrences, newest first; the newest hundred if there are more.</param>
public sealed record FindingItem(
    string Key, string ShortId, string Title, string Occurrences, string Span, string? Status, FindingState State, IReadOnlyList<string> Dates, int DateCount)
{
    public string DateListHeader => DateCount > Dates.Count ? $"Newest {Dates.Count} of {DateCount} times" : DateCount == 1 ? "When" : $"All {DateCount} times";

    public bool HasStatus => Status is not null;

    /// <summary>Active findings can be resolved or ignored; the others can be made active again.</summary>
    public bool CanResolve => State == FindingState.Active;

    public bool CanUnresolve => State != FindingState.Active;

    public string UndoLabel => State == FindingState.Ignored ? "Stop ignoring" : "Unresolve";
}

/// <summary>What the "fixed or ignore" dialog is about.</summary>
public sealed record ResolveSubject(string Key, string Title);

/// <summary>One kind of error in the dashboard's side list.</summary>
/// <param name="Simple">What it means in a few words.</param>
/// <param name="Exact">Windows' own message, from the newest occurrence.</param>
/// <param name="Source">Where it was logged, e.g. "WHEA-Logger 17", so it can be found in Event Viewer.</param>
public sealed record ErrorItem(string Simple, string Exact, string Source, string When, string Last, string Count, FindingItem Finding);

public sealed record ConfigurationLine(string Label, string Value);

public sealed record NoteItem(string Id, string When, string Text);

/// <param name="Types">The change types it shows; null for all.</param>
public sealed partial class InstallFilter(string label, IReadOnlyList<Core.Models.ChangeType>? types) : ObservableObject
{
    public string Label { get; } = label;

    public IReadOnlyList<Core.Models.ChangeType>? Types { get; } = types;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>One row of "Installed and updated".</summary>
/// <param name="lead">e.g. "2 days before a crash"; null when no crash followed within a week.</param>
/// <param name="earlier">Which version it replaced, or when it was first seen.</param>
/// <param name="what">What it is in plain words; null when SystemTrace doesn't know.</param>
/// <param name="others">The rest of the same installer run, e.g. the other 26 packages of an SDK install.</param>
public sealed partial class InstallRow(
    DateTimeOffset at, string when, string name, string? lead, string type, string? version, string earlier, string? what, string details, IReadOnlyList<string> others) : ObservableObject
{
    public DateTimeOffset At { get; } = at;

    public string When { get; } = when;

    public string Name { get; } = name;

    public string? Lead { get; } = lead;

    public bool HasLead => Lead is not null;

    public string Type { get; } = type;

    /// <summary>Null when Windows doesn't log one, as for drivers and services; then only <see cref="Earlier"/> is shown.</summary>
    public string? Version { get; } = version;

    public bool HasVersion => Version is not null;

    public string Earlier { get; } = earlier;

    public string? What { get; } = what;

    public string Details { get; } = details;

    public IReadOnlyList<string> Others { get; } = others;

    public bool HasOthers => Others.Count > 0;

    public string OthersLabel => $"and {Others.Count} more";

    /// <summary>It was installed on the day selected in the graph.</summary>
    [ObservableProperty]
    public partial bool IsMarked { get; set; }
}

/// <param name="Count">How many times, or "Crash", "Installed", "Again" for something logged before, or "Logged" where new or not isn't known.</param>
/// <param name="What">The kind and subject, e.g. "Hardware error: PCI Express Root Port (DEV_1234)".</param>
/// <param name="Source">Where it was logged, e.g. "WHEA-Logger 17", so it can be found in Event Viewer.</param>
/// <param name="When">The time, or the first and last time for a repeated event.</param>
public sealed record BarDetailRow(string Count, string What, string Source, string When);
