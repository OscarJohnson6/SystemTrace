using SystemTrace.Core.Analysis;
using SystemTrace.Core.Models;
using SystemTrace.Services;
using SystemTrace.Storage;

namespace SystemTrace.Cli;

/// <summary>"changes": updates, drivers, services and programs installed or removed, from the Windows logs.</summary>
internal static class ChangesCommand
{
    public static async Task<int> RunAsync(DateTimeOffset? since, bool includeMinor, string? historyPath, CancellationToken cancellationToken)
    {
        using var store = History.Open(historyPath);
        if (await EventOverviewLoader.LoadAsync(store, since, cancellationToken: cancellationToken) is not { } overview)
        {
            await Console.Error.WriteLineAsync("Change collection is only implemented on Windows so far.");
            return 2;
        }

        var shown = overview.Changes.Where(c => includeMinor || !c.Minor).ToList();
        var hidden = overview.Changes.Count - shown.Count;
        Console.WriteLine(shown.Count == 0
            ? "No updates, drivers, services or programs were installed or removed in this period."
            : $"Changes {(since is null ? "in all history" : $"since {TextFormat.DateTime(since.Value)}")}, newest first:");

        foreach (var burst in ChangeTimeline.Bursts(shown))
        {
            var change = burst.Newest;
            Console.WriteLine($"  {TextFormat.DateTime(burst.Time)}  {ChangeTimeline.Describe(change.Type),-18} {Name(change)}");
            var indent = $"  {string.Empty,16}  {string.Empty,-18} ";

            if (change.TotalCount > 1 || !change.IsNewInPeriod(since))
            {
                var first = change.AtLogStart
                    ? $"first logged {TextFormat.DateTime(change.FirstSeen)}, as far back as the logs go"
                    : $"first {TextFormat.DateTime(change.FirstSeen)}";
                Console.WriteLine($"{indent}{change.TotalCount} times, {first}");
            }

            if (change.EarlierVersion is not null)
            {
                Console.WriteLine($"{indent}replaced {change.EarlierVersion}");
            }

            if (change.Path is not null)
            {
                Console.WriteLine($"{indent}{change.Path}");
            }

            // The rest of one installer run: a few names, then a count.
            if (burst.Changes.Count > 1)
            {
                const int Listed = 4;
                Console.WriteLine($"{indent}and {burst.Changes.Count - 1} more at the same time:");
                foreach (var other in burst.Changes.Skip(1).Take(Listed))
                {
                    Console.WriteLine($"{indent}  {Name(other)}");
                }

                if (burst.Changes.Count - 1 > Listed)
                {
                    Console.WriteLine($"{indent}  ...");
                }
            }
        }

        if (hidden > 0)
        {
            Console.WriteLine();
            Console.WriteLine($"{hidden} routine change(s) hidden (Defender definitions, Store apps). Show them with --all.");
        }

        Console.WriteLine();
        if (OperatingSystem.IsWindows())
        {
            Console.WriteLine("Programs installed without Windows Installer don't appear here; their drivers and services do.");
        }

        Console.WriteLine("Compare stability before and after a change: systemtrace compare <date>");
        return 0;
    }

    private static string Name(ChangeGroup change) =>
        change.Version is null || change.Name.Contains(change.Version, StringComparison.Ordinal) ? change.Name : $"{change.Name} {change.Version}";
}
