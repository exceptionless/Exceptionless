using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories.Configuration;
using Exceptionless.Core.Validation;
using Foundatio.Repositories;
using Foundatio.Repositories.Models;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Repositories;

public sealed class SystemSettingsRepository : RepositoryBase<SystemSettings>, ISystemSettingsRepository
{
    private const string CurrentCacheKey = "Current";
    private static readonly TimeSpan _currentCacheExpiration = TimeSpan.FromMinutes(5);

    public SystemSettingsRepository(ExceptionlessElasticConfiguration configuration, MiniValidationValidator validator, AppOptions options)
        : base(configuration.SystemSettings, validator, options)
    {
        DefaultConsistency = Consistency.Immediate;
    }

    public async Task<SystemSettings?> GetCurrentAsync()
    {
        // GetByIdAsync asks Elasticsearch every time when the document does not exist, so keep that answer in an entry of its own.
        try
        {
            var cachedSettings = await Cache.GetAsync<SystemSettings?>(CurrentCacheKey);
            if (cachedSettings.HasValue)
                return cachedSettings.Value;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting cached system settings: {Message}", ex.Message);
        }

        var settings = await GetByIdAsync(SystemSettings.DefaultId, o => o.Cache(false));

        // Only add: when somebody saved settings in the meantime, the entry already holds newer ones.
        try
        {
            await Cache.AddAsync(CurrentCacheKey, settings, _currentCacheExpiration);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error caching system settings: {Message}", ex.Message);
        }

        return settings;
    }

    protected override async Task InvalidateCacheAsync(IReadOnlyCollection<ModifiedDocument<SystemSettings>> documents, ChangeType? changeType = null)
    {
        await base.InvalidateCacheAsync(documents, changeType);

        // Replace the entry instead of removing it. Otherwise a reader that started before the save could put the old answer back.
        var settings = documents.Select(d => d.Value).FirstOrDefault(s => String.Equals(s.Id, SystemSettings.DefaultId, StringComparison.Ordinal));
        if (settings is not null)
            await Cache.SetAsync(CurrentCacheKey, changeType is ChangeType.Removed ? null : settings, _currentCacheExpiration);
    }
}
