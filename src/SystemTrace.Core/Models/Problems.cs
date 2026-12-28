namespace SystemTrace.Core.Models;

/// <summary>In the order they're shown.</summary>
public enum ProblemUrgency
{
    LookFirst,
    WorthChecking,
    WhenYouHaveTime,
}

/// <summary>One crash in plain words, with Windows' own name for it and what was new on the PC shortly before.</summary>
/// <param name="Code">The stop code, e.g. "0x133 DPC_WATCHDOG_VIOLATION"; null when Windows recorded none.</param>
/// <param name="Key">The finding this crash belongs to, so one kind can be marked as fixed on its own.</param>
/// <param name="InstalledBefore">First appearances in the week before, newest first. A lead, not proof.</param>
/// <param name="WeekCovered">False when the history starts less than a week before, so the list may be incomplete.</param>
public sealed record CrashRow(
    DateTimeOffset At, string What, string? Code, string Key, IReadOnlyList<string> InstalledBefore, bool WeekCovered)
{
    /// <summary>The full record, for the details; left out of exports, where the report already has it.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public CrashIncident? Incident { get; init; }
}

/// <summary>Something that looks wrong, in words for someone who doesn't read event logs.</summary>
/// <param name="Id">Stable across refreshes, so an opened problem stays open.</param>
/// <param name="Seen">What SystemTrace sees: facts and counts, with uncertainty said out loud.</param>
/// <param name="FoundIn">Where it comes from, e.g. "Windows logs" or "recording 6, Dec 26".</param>
/// <param name="Keys">The findings it covers; marking it fixed or ignored applies to each.</param>
public sealed record Problem(
    string Id,
    string Title,
    ProblemUrgency Urgency,
    string Seen,
    string Matters,
    IReadOnlyList<string> Try,
    string FoundIn,
    IReadOnlyList<string> Keys)
{
    public IReadOnlyList<CrashRow> Crashes { get; init; } = [];

    /// <summary>Set when it was marked as fixed and happened again.</summary>
    public string? CameBack { get; init; }

    /// <summary>False for a state rather than an occurrence (memory speed): it goes away by itself once it's really changed.</summary>
    public bool CanMarkFixed { get; init; } = true;
}

/// <summary>Something only the user can judge, like a game using the whole graphics card. Not counted as a problem.</summary>
public sealed record NormalQuestion(string Id, string Title, string Detail, string FoundIn, IReadOnlyList<string> Keys)
{
    /// <summary>What to try if the answer is "no, that's not normal".</summary>
    public required IReadOnlyList<string> IfNot { get; init; }
}

/// <summary>Something the user marked as fixed, ignored or normal, listed so it can be undone.</summary>
public sealed record SettledItem(string Title, FindingResolution Resolution);

public sealed record ProblemReview(IReadOnlyList<Problem> Problems, IReadOnlyList<NormalQuestion> Questions)
{
    public IReadOnlyList<SettledItem> Settled { get; init; } = [];

    public DateTimeOffset? LastRecording { get; init; }

    public DateTimeOffset? LastDeepScan { get; init; }
}
