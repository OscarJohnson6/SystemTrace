namespace SystemTrace.Core.Models;

public enum FindingState
{
    /// <summary>Not resolved by the user.</summary>
    Active,

    /// <summary>Resolved by the user, and nothing new has occurred since.</summary>
    Resolved,

    /// <summary>Resolved by the user, but it has occurred again since. The most important state to surface.</summary>
    Recurred,
}

/// <summary>The user's statement that a finding was dealt with as of a point in time.</summary>
/// <param name="Key">The <see cref="Finding.Key"/> it applies to.</param>
/// <param name="ResolvedAt">Occurrences at or before this time are considered handled.</param>
/// <param name="Note">What was done, e.g. "Replaced the power supply".</param>
public sealed record FindingResolution(string Key, DateTimeOffset ResolvedAt, string? Note);

/// <summary>
/// Something recurring the user may want to act on: a crash signature, a kind of unexplained
/// shutdown, or a repeated event. Findings are what the user resolves, so their keys are stable
/// across runs and machines' histories.
/// </summary>
/// <param name="Key">Stable identity, e.g. "crash:0x1A/0x41792".</param>
/// <param name="ShortId">Six hex characters derived from the key, short enough to type.</param>
/// <param name="CountSinceResolved">Occurrences after the resolution; non-zero only when Recurred.</param>
public sealed record Finding(
    string Key,
    string ShortId,
    string Title,
    int Count,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen,
    FindingState State,
    FindingResolution? Resolution,
    int CountSinceResolved);

/// <summary>A user-recorded change or observation, e.g. "Disabled XMP, RAM now 2133".</summary>
/// <param name="At">When the change happened (may be earlier than when it was recorded).</param>
public sealed record UserNote(long Id, DateTimeOffset At, string Text);
