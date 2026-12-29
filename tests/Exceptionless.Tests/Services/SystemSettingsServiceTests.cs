using Exceptionless.Core.Models;
using Exceptionless.Core.Services;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Foundatio.Repositories.Models;
using Xunit;

namespace Exceptionless.Tests.Services;

public sealed class SystemSettingsServiceTests : IntegrationTestsBase
{
    private readonly ICacheClient _cache;
    private readonly SystemSettingsService _settingsService;

    public SystemSettingsServiceTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _cache = GetService<ICacheClient>();
        _settingsService = GetService<SystemSettingsService>();
    }

    [Fact]
    public async Task UpdateAsync_OutdatedCachedSettings_KeepsSavedSettings()
    {
        // Arrange
        await _settingsService.UpdateAsync(TestConstants.UserId, s => s.EventSubmissionEnabled = false);
        var cache = Assert.IsType<InMemoryCacheClient>(_cache);
        string cacheKey = cache.Keys.Single(k => k.EndsWith($"SystemSettings:{SystemSettings.DefaultId}", StringComparison.Ordinal));
        await cache.SetAsync<ICollection<FindHit<SystemSettings>>>(cacheKey, [new FindHit<SystemSettings>(SystemSettings.DefaultId, new SystemSettings(), 0)]);

        // Act
        await _settingsService.UpdateAsync(TestConstants.UserId, s => s.AssistantEnabled = true);

        // Assert
        var settings = await _settingsService.GetAsync();
        Assert.NotNull(settings);
        Assert.False(settings.EventSubmissionEnabled);
        Assert.True(settings.AssistantEnabled);
    }
}
