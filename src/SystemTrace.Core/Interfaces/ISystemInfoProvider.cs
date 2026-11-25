using SystemTrace.Core.Models;

namespace SystemTrace.Core.Interfaces;

/// <summary>Identifies the current machine. Implemented once per platform.</summary>
public interface ISystemInfoProvider
{
    Task<SystemInfo> GetSystemInfoAsync(CancellationToken cancellationToken = default);
}
