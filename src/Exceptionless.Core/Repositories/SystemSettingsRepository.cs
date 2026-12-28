using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories.Configuration;
using Exceptionless.Core.Validation;
using Foundatio.Repositories;
using Foundatio.Repositories.Models;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Repositories;

public sealed class SystemSettingsRepository : RepositoryBase<SystemSettings>, ISystemSettingsRepository
{
    private const string CurrentCacheKey = "current";
    private static readonly TimeSpan CurrentCacheDuration = TimeSpan.FromMinutes(5);

    public SystemSettingsRepository(ExceptionlessElasticConfiguration configuration, MiniValidationValidator validator, AppOptions options)
        : base(configuration.SystemSettings, validator, options)
    {
        DefaultConsistency = Consistency.Immediate;
    }

    public async Task<SystemSettings?> GetCurrentAsync()
    {
        // Use a separate cache key, because the entry of GetByIdAsync does not remember that no settings are saved.
        var cachedHits = await GetCachedFindHit(new CommandOptions().CacheKey(CurrentCacheKey));
        if (cachedHits is not null)
            return cachedHits.FirstOrDefault()?.Document;

        var settings = await GetByIdAsync(SystemSettings.DefaultId, o => o.Cache(false));

        try
        {
            // Only add the entry if there is none. Newer settings may have been saved while these were loading.
            await Cache.AddAsync(CurrentCacheKey, ToCacheEntry(settings), CurrentCacheDuration);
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

        // Replace the entry instead of removing it, so a read that started before this change can't add the old settings again.
        foreach (var document in documents)
            await Cache.SetAsync(CurrentCacheKey, ToCacheEntry(changeType is ChangeType.Removed ? null : document.Value), CurrentCacheDuration);
    }

    private static ICollection<FindHit<SystemSettings>> ToCacheEntry(SystemSettings? settings)
    {
        return settings is null ? [] : [new FindHit<SystemSettings>(settings.Id, settings, 0)];
    }
}
