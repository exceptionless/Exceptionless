using Exceptionless.Core;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Repositories.Configuration;
using Exceptionless.Core.Services;
using Exceptionless.Core.Validation;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Foundatio.Jobs;
using Foundatio.Messaging;
using Foundatio.Queues;
using Foundatio.Repositories.Models;
using Foundatio.Resilience;
using Foundatio.Serializer;
using Moq;
using Xunit;

namespace Exceptionless.Tests.Repositories;

public sealed class SystemSettingsRepositoryTests : IntegrationTestsBase
{
    private readonly ICacheClient _cache;
    private readonly ISystemSettingsRepository _repository;
    private readonly SystemSettingsService _settingsService;

    public SystemSettingsRepositoryTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _cache = GetService<ICacheClient>();
        _repository = GetService<ISystemSettingsRepository>();
        _settingsService = GetService<SystemSettingsService>();
    }

    [Fact]
    public async Task GetCurrentAsync_NoSavedSettings_LoadsOnce()
    {
        // Arrange
        var cache = Assert.IsType<InMemoryCacheClient>(_cache);

        // Act
        var settings = await _repository.GetCurrentAsync();
        long writes = cache.Writes;
        var cachedSettings = await _repository.GetCurrentAsync();
        long writesWhenCached = cache.Writes - writes;

        // Assert
        Assert.Null(settings);
        Assert.Null(cachedSettings);
        Assert.Equal(0, writesWhenCached);
    }

    [Fact]
    public async Task GetCurrentAsync_SettingsSaved_ReturnsNewSettingsFromCache()
    {
        // Arrange
        var cache = Assert.IsType<InMemoryCacheClient>(_cache);
        await _repository.GetCurrentAsync();

        // Act
        await _settingsService.UpdateAsync(TestConstants.UserId, s => s.EventSubmissionEnabled = false);
        long writes = cache.Writes;
        var settings = await _repository.GetCurrentAsync();
        long writesWhenCached = cache.Writes - writes;

        // Assert
        Assert.NotNull(settings);
        Assert.False(settings.EventSubmissionEnabled);
        Assert.Equal(0, writesWhenCached);
    }

    [Fact]
    public async Task GetCurrentAsync_SettingsRemoved_ReturnsNull()
    {
        // Arrange
        await _settingsService.UpdateAsync(TestConstants.UserId, s => s.EventSubmissionEnabled = false);

        // Act
        await _repository.RemoveAsync(SystemSettings.DefaultId);

        // Assert
        Assert.Null(await _repository.GetCurrentAsync());
    }

    [Fact]
    public async Task GetCurrentAsync_CacheUnavailable_ReturnsSavedSettings()
    {
        // Arrange
        await _settingsService.UpdateAsync(TestConstants.UserId, s => s.EventSubmissionEnabled = false);
        var unavailable = new InvalidOperationException("Cache unavailable");
        var cache = new Mock<ICacheClient>(MockBehavior.Strict);
        cache.Setup(c => c.GetAsync<ICollection<FindHit<SystemSettings>>>(It.IsAny<string>())).ThrowsAsync(unavailable);
        cache.Setup(c => c.AddAsync(It.IsAny<string>(), It.IsAny<ICollection<FindHit<SystemSettings>>>(), It.IsAny<TimeSpan?>())).ThrowsAsync(unavailable);
        var options = GetService<AppOptions>();
        var workItemQueue = GetService<IQueue<WorkItemData>>();
        var messageBus = GetService<IMessageBus>();
        var services = GetService<IServiceProvider>();
        var serializer = GetService<ITextSerializer>();
        var resiliencePolicyProvider = GetService<IResiliencePolicyProvider>();
        var validator = GetService<MiniValidationValidator>();
        using var configuration = new ExceptionlessElasticConfiguration(options, workItemQueue, cache.Object, messageBus, services, serializer, TimeProvider, resiliencePolicyProvider, Log);
        var repository = new SystemSettingsRepository(configuration, validator, options);

        // Act
        var settings = await repository.GetCurrentAsync();

        // Assert
        Assert.NotNull(settings);
        Assert.False(settings.EventSubmissionEnabled);
        cache.VerifyAll();
    }
}
