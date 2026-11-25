namespace SystemTrace.Desktop.ViewModels;

// Display-ready rows. The View only shows text; every formatting decision is made in C#,
// where it can be read and changed in one place.

/// <param name="Since">The value SinceParser understands, e.g. "30d" or "all".</param>
public sealed record WindowOption(string Label, string Since);

/// <param name="Status">Resolution state in words, or null for an unresolved finding.</param>
public sealed record FindingItem(string ShortId, string Title, string Occurrences, string Span, string? Status, bool IsRecurred);

public sealed record CrashItem(string When, string Kind, string? StopCode, string Notes, string Evidence);

public sealed record ConfigurationLine(string Label, string Value);
