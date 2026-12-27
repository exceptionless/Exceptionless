using Exceptionless.Core.Models;
using Foundatio.Repositories;

namespace Exceptionless.Core.Repositories;

public interface ISystemSettingsRepository : IRepository<SystemSettings>
{
    /// <summary>
    /// Gets the saved settings from the cache, or null when nobody has saved any. Both answers are cached.
    /// </summary>
    Task<SystemSettings?> GetCurrentAsync();
}
