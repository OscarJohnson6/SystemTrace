using SystemTrace.Core.Models;
using SystemTrace.Services;

namespace SystemTrace.Cli;

/// <summary>"problems": the app's Problems page as text, for a PC without a desktop such as a Raspberry Pi.</summary>
internal static class ProblemsCommand
{
    public static async Task<int> RunAsync(DateTimeOffset? since, string? historyPath, CancellationToken cancellationToken)
    {
        using var store = History.OpenToUpdate(historyPath);
        if (await EventOverviewLoader.LoadAsync(store, since, cancellationToken: cancellationToken) is not { } overview)
        {
            await Console.Error.WriteLineAsync("Reading the logs isn't implemented on this platform yet.");
            return 2;
        }

        var hardware = await PlatformServices.Current.Configuration.GetSnapshotAsync(cancellationToken);
        var review = ProblemLoader.Load(store, overview, hardware);
        var period = since is { } s ? $"since {TextFormat.DateTime(s)}" : "in all history";

        // First, because "no problems" means little when a log couldn't be read.
        foreach (var source in overview.Sources.Where(r => r.Detail is not null))
        {
            Console.WriteLine($"Note: {source.Detail}");
            Console.WriteLine();
        }

        var unread = overview.Sources.Any(r => r.Source == LogCoverage.CrashLog && r.Status != EventSourceStatus.Read);
        Console.WriteLine(review.Problems.Count switch
        {
            0 when unread => "The system's log couldn't be read, so crashes and errors aren't known.",
            0 => $"No problems found {period}.",
            1 => $"1 problem {period}:",
            var n => $"{n} problems {period}:",
        });

        foreach (var problem in review.Problems)
        {
            Console.WriteLine();
            Console.WriteLine($"{problem.Title}  [{Describe(problem.Urgency)}]");
            Console.WriteLine($"  {problem.Seen}");
            if (problem.CameBack is not null)
            {
                Console.WriteLine($"  {problem.CameBack}");
            }

            Console.WriteLine($"  Does it matter? {problem.Matters}");
            Console.WriteLine("  What to try:");
            foreach (var step in problem.Try)
            {
                Console.WriteLine($"    - {step}");
            }

            foreach (var crash in problem.Crashes)
            {
                Console.WriteLine($"  {TextFormat.DateTime(crash.At)}  {crash.Code ?? crash.What}"
                    + (crash.InstalledBefore.Count == 0 ? string.Empty : $". Installed in the week before: {string.Join(", ", crash.InstalledBefore)}"));
            }

            Console.WriteLine($"  Found in: {problem.FoundIn}");
        }

        // The window lists these right below the problems; here they'd otherwise go unnoticed.
        var shown = review.Problems.SelectMany(p => p.Keys).ToHashSet(StringComparer.Ordinal);
        var others = overview.Findings.Count(f => f.Key.StartsWith("event:", StringComparison.Ordinal)
            && f.State is not (FindingState.Resolved or FindingState.Ignored) && !shown.Contains(f.Key));
        if (others > 0)
        {
            Console.WriteLine();
            Console.WriteLine($"The logs also hold {others} other {(others == 1 ? "kind of error" : "kinds of errors")}, such as failed services. See them with: systemtrace events");
        }

        if (review.Questions.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine("Is this normal for you? (Not counted as problems.)");
            foreach (var question in review.Questions)
            {
                Console.WriteLine($"  {question.Title}. {question.Detail}");
            }
        }

        return 0;
    }

    private static string Describe(ProblemUrgency urgency) => urgency switch
    {
        ProblemUrgency.LookFirst => "look at this first",
        ProblemUrgency.WorthChecking => "worth checking",
        _ => "when you have time",
    };
}
