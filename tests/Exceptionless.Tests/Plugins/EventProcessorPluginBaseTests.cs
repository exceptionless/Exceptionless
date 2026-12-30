using Exceptionless.Core;
using Exceptionless.Core.Models;
using Exceptionless.Core.Plugins.EventProcessor;
using Foundatio.Repositories.Utility;
using Moq;
using Xunit;

namespace Exceptionless.Tests.Plugins;

public sealed class EventProcessorPluginBaseTests : TestWithServices
{
    private readonly AppOptions _options;

    public EventProcessorPluginBaseTests(ITestOutputHelper output) : base(output)
    {
        _options = GetService<AppOptions>();
    }

    [Fact]
    public async Task EventBatchFailedAsync_OneEventThrows_RunsOtherEventsAndKeepsOriginalError()
    {
        // Arrange
        var organization = new Organization { Id = ObjectId.GenerateNewId().ToString() };
        var project = new Project { Id = ObjectId.GenerateNewId().ToString() };
        var first = new EventContext(new PersistentEvent(), organization, project);
        var second = new EventContext(new PersistentEvent(), organization, project);
        first.SetError("Original error");
        var plugin = new Mock<EventProcessorPluginBase>(_options, Log) { CallBase = true };
        plugin.Setup(p => p.EventFailedAsync(first)).ThrowsAsync(new InvalidOperationException("Simulated failure"));

        // Act
        await plugin.Object.EventBatchFailedAsync([first, second]);

        // Assert
        Assert.Equal("Original error", first.ErrorMessage);
        plugin.Verify(p => p.EventFailedAsync(second), Times.Once);
    }
}
