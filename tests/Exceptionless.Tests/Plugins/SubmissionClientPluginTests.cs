using Exceptionless.Core;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Plugins.EventProcessor.Default;
using Exceptionless.Core.Queues.Models;
using Foundatio.Serializer;
using Xunit;

namespace Exceptionless.Tests.Plugins;

public sealed class SubmissionClientPluginTests(ITestOutputHelper output) : TestWithServices(output)
{
    [Fact]
    public async Task EventBatchProcessingAsync_PostsFromDifferentClients_KeepsClientOfEachPost()
    {
        // Arrange
        var options = GetService<AppOptions>();
        var serializer = GetService<ITextSerializer>();
        var plugin = new SubmissionClientPlugin(options, Log);
        EventContext CreateContext(EventPostInfo? post) => new(new PersistentEvent(), new Organization(), new Project(), post);
        EventContext[] contexts =
        [
            CreateContext(new EventPostInfo { IpAddress = "8.8.8.8", UserAgent = "exceptionless/1.0.0" }),
            CreateContext(new EventPostInfo { IpAddress = "8.8.4.4", UserAgent = "Browser" }),
            CreateContext(null)
        ];

        // Act
        await plugin.EventBatchProcessingAsync(contexts);

        // Assert
        var clients = contexts.Select(c => c.Event.GetSubmissionClient(serializer, _logger)).Select(c => (c?.IpAddress, c?.UserAgent, c?.Version));
        Assert.Equal([("8.8.8.8", "exceptionless", "1.0.0"), ("8.8.4.4", "browser", null), (null, null, null)], clients);
    }
}
