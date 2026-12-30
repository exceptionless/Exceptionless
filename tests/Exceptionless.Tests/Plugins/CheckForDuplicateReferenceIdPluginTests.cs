using Exceptionless.Core;
using Exceptionless.Core.Models;
using Exceptionless.Core.Pipeline;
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
    public async Task EventBatchFailedAsync_RemovalFails_DiscardsRedeliveredEvent()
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
        await plugin.EventBatchFailedAsync([context]);
        await plugin.EventProcessingAsync(redelivered);

        // Assert
        Assert.Equal("replaced", context.Event.ReferenceId);
        Assert.False(context.IsCancelled);
        Assert.True(redelivered.IsCancelled);
        cache.VerifyAll();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData(TruncateFieldsAction.InvalidReferenceId)]
    public async Task EventProcessingAsync_ReferenceIdIsNotUnique_KeepsBothEvents(string? referenceId)
    {
        // Arrange
        using var cache = new InMemoryCacheClient(o => o.TimeProvider(TimeProvider).LoggerFactory(Log));
        var plugin = new CheckForDuplicateReferenceIdPlugin(cache, _options, Log);
        var organization = new Organization { Id = ObjectId.GenerateNewId().ToString() };
        var project = new Project { Id = ObjectId.GenerateNewId().ToString() };
        EventContext[] contexts =
        [
            new(new PersistentEvent { ReferenceId = referenceId }, organization, project),
            new(new PersistentEvent { ReferenceId = referenceId }, organization, project)
        ];

        // Act
        foreach (var context in contexts)
            await plugin.EventProcessingAsync(context);
        await plugin.EventBatchProcessedAsync(contexts);

        // Assert
        Assert.All(contexts, c => Assert.False(c.IsCancelled));
        Assert.Equal(0, cache.Count);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    public async Task EventBatchFailedAsync_SavedOrCancelledEvent_KeepsReferenceId(bool isSaved, bool isCancelled, bool expectedDuplicate)
    {
        // Arrange
        using var cache = new InMemoryCacheClient(o => o.TimeProvider(TimeProvider).LoggerFactory(Log));
        var plugin = new CheckForDuplicateReferenceIdPlugin(cache, _options, Log);
        var organization = new Organization { Id = ObjectId.GenerateNewId().ToString() };
        var project = new Project { Id = ObjectId.GenerateNewId().ToString() };
        var context = new EventContext(new PersistentEvent { ReferenceId = "reference" }, organization, project);
        await plugin.EventProcessingAsync(context);
        context.IsSaved = isSaved;
        context.IsCancelled = isCancelled;
        var repeated = new EventContext(new PersistentEvent { ReferenceId = "reference" }, organization, project);

        // Act
        await plugin.EventBatchFailedAsync([context]);
        await plugin.EventProcessingAsync(repeated);

        // Assert
        Assert.Equal(expectedDuplicate, repeated.IsCancelled);
    }
}
