namespace SystemTrace.Core.Models;

/// <summary>Display names for crash kinds, shared by every front end so the wording matches.</summary>
public static class CrashKindText
{
    public static string Describe(CrashKind kind) => kind switch
    {
        CrashKind.KernelCrash => "Kernel crash",
        CrashKind.ForcedPowerOff => "Forced power-off",
        CrashKind.UnexplainedShutdown => "Unexplained shutdown",
        _ => kind.ToString(),
    };

    /// <summary>"1 kernel crash", "6 kernel crashes".</summary>
    public static string Count(CrashKind kind, int count)
    {
        var name = Describe(kind).ToLowerInvariant();
        return count == 1 ? $"1 {name}" : $"{count} {name}{(name.EndsWith("sh", StringComparison.Ordinal) ? "es" : "s")}";
    }
}
