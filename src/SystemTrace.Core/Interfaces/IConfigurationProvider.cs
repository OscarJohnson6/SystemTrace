using SystemTrace.Core.Models;

namespace SystemTrace.Core.Interfaces;

/// <summary>Captures the machine's current hardware and driver configuration.</summary>
public interface IConfigurationProvider
{
    Task<ConfigurationSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);
}
