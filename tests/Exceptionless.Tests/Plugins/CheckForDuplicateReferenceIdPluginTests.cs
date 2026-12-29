using Exceptionless.Core;
using Exceptionless.Core.Models;
using Exceptionless.Core.Plugins.EventProcessor;
using Foundatio.Caching;
using Foundatio.Repositories.Utility;
using Moq;
using Xunit;

namespace Exceptionless.Tests.Plugins;

public sealed class CheckForDuplicateReferenceIdPluginTests : TestWithServices
{
    private readonly AppOptions _options;

    public CheckForDuplicateReferenceIdPluginTests(ITestOutputHelper output) : base(output)
    {
        _options = GetService<AppOptions>();
    }

    [Fact]
    public async Task ReleaseReferenceIdsAsync_RemovalFails_DiscardsRedeliveredEvent()
    {
        // Arrange
        // The key is kept when it cannot be removed, so the retry is a known loss even if the cache is available again.
        using var storedKeys = new InMemoryCacheClient(o => o.TimeProvider(TimeProvider).LoggerFactory(Log));
        var cache = new Mock<ICacheClient>(MockBehavior.Strict);
        cache.Setup(c => c.AddAsync(It.IsAny<string>(), true, It.IsAny<TimeSpan?>()))
            .Returns((string key, bool value, TimeSpan? expiresIn) => storedKeys.AddAsync(key, value, expiresIn));
        cache.Setup(c => c.RemoveAllAsync(It.IsAny<IEnumerable<string>>())).ThrowsAsync(new InvalidOperationException("The cache is unavailable"));
        var plugin = new CheckForDuplicateReferenceIdPlugin(cache.Object, _options, Log);
        var organization = new Organization { Id = ObjectId.GenerateNewId().ToString() };
        var project = new Project { Id = ObjectId.GenerateNewId().ToString() };
        var context = new EventContext(new PersistentEvent { ReferenceId = "original" }, organization, project);
        await plugin.EventProcessingAsync(context);
        context.Event.ReferenceId = "replaced";
        var redelivered = new EventContext(new PersistentEvent { ReferenceId = "original" }, organization, project);

        // Act
        await plugin.ReleaseReferenceIdsAsync([context]);
        await plugin.EventProcessingAsync(redelivered);

        // Assert
        Assert.Equal("original", context.Event.ReferenceId);
        Assert.False(context.IsCancelled);
        Assert.True(redelivered.IsCancelled);
        cache.VerifyAll();
    }
}
