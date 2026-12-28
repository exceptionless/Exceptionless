using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories.Configuration;
using Exceptionless.Core.Validation;
using Foundatio.Repositories;
using Foundatio.Repositories.Models;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Repositories;

public sealed class SystemSettingsRepository : RepositoryBase<SystemSettings>, ISystemSettingsRepository
{
    public SystemSettingsRepository(ExceptionlessElasticConfiguration configuration, MiniValidationValidator validator, AppOptions options)
        : base(configuration.SystemSettings, validator, options)
    {
        DefaultConsistency = Consistency.Immediate;
    }

    public async Task<SystemSettings?> GetCurrentAsync()
    {
        // GetByIdAsync ignores a cached entry without a document, so it would ask Elasticsearch every time while no settings are saved.
        try
        {
            var cachedHits = await Cache.GetAsync<ICollection<FindHit<SystemSettings>>>(SystemSettings.DefaultId);
            if (cachedHits is { HasValue: true, IsNull: false })
                return cachedHits.Value.FirstOrDefault()?.Document;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting cached system settings: {Message}", ex.Message);
        }

        var settings = await GetByIdAsync(SystemSettings.DefaultId, o => o.Cache(false));

        // Add the entry here instead of with Cache(), which would replace newer settings that somebody saved in the meantime.
        try
        {
            await Cache.AddAsync<ICollection<FindHit<SystemSettings>>>(SystemSettings.DefaultId, [new FindHit<SystemSettings>(SystemSettings.DefaultId, settings, 0)], TimeSpan.FromMinutes(5));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error caching system settings: {Message}", ex.Message);
        }

        return settings;
    }
}
