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
    private readonly InMemoryCacheClient _cache;
    private readonly CheckForDuplicateReferenceIdPlugin _plugin;
    private readonly Organization _organization = new() { Id = ObjectId.GenerateNewId().ToString() };
    private readonly Project _project = new() { Id = ObjectId.GenerateNewId().ToString() };

    public CheckForDuplicateReferenceIdPluginTests(ITestOutputHelper output) : base(output)
    {
        var cache = GetService<ICacheClient>();
        _cache = Assert.IsType<InMemoryCacheClient>(cache);
        _plugin = GetService<CheckForDuplicateReferenceIdPlugin>();
    }

    [Theory]
    [InlineData(false, 0, true)]
    [InlineData(false, 25, false)]
    [InlineData(true, 0, false)]
    public async Task EventProcessingAsync_ReferenceIdIsRepeated_DiscardsDuplicateInSameProjectForOneDay(bool isOtherProject, int hoursLater, bool expectedDuplicate)
    {
        // Arrange
        TimeProvider.SetUtcNow(TimeProvider.GetUtcNow());
        var otherProject = new Project { Id = ObjectId.GenerateNewId().ToString() };
        var first = CreateContext("reference");
        var repeated = CreateContext("reference", isOtherProject ? otherProject : _project);

        // Act
        await _plugin.EventProcessingAsync(first);
        TimeProvider.Advance(TimeSpan.FromHours(hoursLater));
        await _plugin.EventProcessingAsync(repeated);

        // Assert
        Assert.False(first.IsCancelled);
        Assert.Equal(expectedDuplicate, repeated.IsCancelled);
    }

    [Theory]
    [InlineData(7, 'a')]
    [InlineData(101, 'a')]
    [InlineData(8, '_')]
    public async Task EventProcessingAsync_InvalidReferenceIdIsRepeated_KeepsBothEvents(int length, char character)
    {
        // Arrange
        string referenceId = new(character, length);
        var first = CreateContext(referenceId);
        var repeated = CreateContext(referenceId);

        // Act
        await _plugin.EventProcessingAsync(first);
        await _plugin.EventProcessingAsync(repeated);

        // Assert
        Assert.False(first.IsCancelled);
        Assert.False(repeated.IsCancelled);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData(" ", false)]
    [InlineData("invalid-reference-id", false)]
    public async Task EventProcessingAsync_ReferenceIdDoesNotIdentifyEvent_ChecksForDuplicate(string? referenceId, bool expectedDuplicate)
    {
        // Arrange
        var first = CreateContext(referenceId);
        var repeated = CreateContext(referenceId);

        // Act
        await _plugin.EventProcessingAsync(first);
        await _plugin.EventBatchProcessedAsync([first]);
        await _plugin.EventProcessingAsync(repeated);

        // Assert
        Assert.False(first.IsCancelled);
        Assert.Equal(expectedDuplicate, repeated.IsCancelled);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("original", false)]
    public async Task EventBatchProcessedAsync_ReferenceIdChangedDuringProcessing_OnlyAddsIdWhenEventHadNone(string? originalReferenceId, bool expectedDuplicate)
    {
        // Arrange
        var context = CreateContext(originalReferenceId);
        await _plugin.EventProcessingAsync(context);
        context.Event.ReferenceId = "changed-reference";
        var repeated = CreateContext("changed-reference");

        // Act
        await _plugin.EventBatchProcessedAsync([context]);
        await _plugin.EventProcessingAsync(repeated);

        // Assert
        Assert.Equal(expectedDuplicate, repeated.IsCancelled);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    public async Task EventBatchFailedAsync_SavedOrCancelledEvent_KeepsReferenceId(bool isSaved, bool isCancelled, bool expectedDuplicate)
    {
        // Arrange
        var context = CreateContext("original");
        await _plugin.EventProcessingAsync(context);
        context.Event.ReferenceId = "replaced";
        context.IsSaved = isSaved;
        context.IsCancelled = isCancelled;
        var repeated = CreateContext("original");

        // Act
        await _plugin.EventBatchFailedAsync([context]);
        await _plugin.EventProcessingAsync(repeated);

        // Assert
        Assert.Equal("replaced", context.Event.ReferenceId);
        Assert.Equal(expectedDuplicate, repeated.IsCancelled);
    }

    [Fact]
    public async Task EventBatchFailedAsync_RemovalFails_DiscardsRedeliveredEvent()
    {
        // Arrange
        // The in-memory cache cannot fail, so only the failing call is replaced.
        // The key is kept when it cannot be removed, so the retry is a known loss even if the cache is available again.
        var cache = new Mock<ICacheClient>(MockBehavior.Strict);
        cache.Setup(c => c.AddAsync(It.IsAny<string>(), true, It.IsAny<TimeSpan?>()))
            .Returns((string key, bool value, TimeSpan? expiresIn) => _cache.AddAsync(key, value, expiresIn));
        cache.Setup(c => c.RemoveAllAsync(It.IsAny<IEnumerable<string>>())).ThrowsAsync(new InvalidOperationException("The cache is unavailable"));
        var options = GetService<AppOptions>();
        var plugin = new CheckForDuplicateReferenceIdPlugin(cache.Object, options, Log);
        var context = CreateContext("reference");
        await plugin.EventProcessingAsync(context);
        var redelivered = CreateContext("reference");

        // Act
        await plugin.EventBatchFailedAsync([context]);
        await plugin.EventProcessingAsync(redelivered);

        // Assert
        Assert.False(context.IsCancelled);
        Assert.True(redelivered.IsCancelled);
        cache.VerifyAll();
    }

    private EventContext CreateContext(string? referenceId, Project? project = null)
    {
        return new EventContext(new PersistentEvent { ReferenceId = referenceId }, _organization, project ?? _project);
    }
}
