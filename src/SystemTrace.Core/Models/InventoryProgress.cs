namespace SystemTrace.Core.Models;

/// <summary>Progress of a deep scan's inventory: what it's reading, and parts done of parts total.</summary>
public sealed record InventoryProgress(string Step, int Done, int Total);
