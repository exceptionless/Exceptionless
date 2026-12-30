using Exceptionless.Core.Models;
using Exceptionless.Core.Plugins.EventProcessor;
using Foundatio.Caching;
using Foundatio.Repositories.Utility;
using Xunit;

namespace Exceptionless.Tests.Plugins;

public sealed class CheckForDuplicateReferenceIdPluginTests : TestWithServices
{
    private readonly CheckForDuplicateReferenceIdPlugin _plugin;
    private readonly Organization _organization = new() { Id = ObjectId.GenerateNewId().ToString() };
    private readonly Project _project = new() { Id = ObjectId.GenerateNewId().ToString() };

    public CheckForDuplicateReferenceIdPluginTests(ITestOutputHelper output) : base(output)
    {
        var cache = GetService<ICacheClient>();
        Assert.IsType<InMemoryCacheClient>(cache);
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
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData(" ", true)]
    [InlineData("invalid-reference-id", true)]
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
        context.Event.ReferenceId = "changed";
        var repeated = CreateContext("changed");

        // Act
        await _plugin.EventBatchProcessedAsync([context]);
        await _plugin.EventProcessingAsync(repeated);

        // Assert
        Assert.Equal(expectedDuplicate, repeated.IsCancelled);
    }

    private EventContext CreateContext(string? referenceId, Project? project = null)
    {
        return new EventContext(new PersistentEvent { ReferenceId = referenceId }, _organization, project ?? _project);
    }
}
