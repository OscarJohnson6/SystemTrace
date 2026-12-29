using SystemTrace.Core.Models;

namespace SystemTrace.Core.Interfaces;

/// <summary>Lists what's installed (drivers, programs, services, startup entries) for a deep scan.</summary>
public interface IInventoryProvider
{
    /// <summary>
    /// The list mixes Microsoft's own parts of Windows with everything else, so it's worth being able to hide them. On other
    /// systems a program by Microsoft is a program like any other.
    /// </summary>
    bool MarksMicrosoftParts { get; }

    /// <summary>Blocks for several seconds. A part that can't be read is reported in the result instead of stopping the rest.</summary>
    InventorySnapshot Collect(string? systemVersion, IProgress<InventoryProgress>? progress, CancellationToken cancellationToken);
}
