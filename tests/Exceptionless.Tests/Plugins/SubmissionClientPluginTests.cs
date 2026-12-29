using Exceptionless.Core;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Plugins.EventProcessor.Default;
using Exceptionless.Core.Queues.Models;
using Foundatio.Serializer;
using Xunit;

namespace Exceptionless.Tests.Plugins;

public sealed class SubmissionClientPluginTests : TestWithServices
{
    private readonly AppOptions _options;
    private readonly ITextSerializer _serializer;

    public SubmissionClientPluginTests(ITestOutputHelper output) : base(output)
    {
        _options = GetService<AppOptions>();
        _serializer = GetService<ITextSerializer>();
    }

    [Fact]
    public async Task EventBatchProcessingAsync_PostsFromDifferentClients_KeepsClientOfEachPost()
    {
        // Arrange
        var plugin = new SubmissionClientPlugin(_options, Log);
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
        var clients = contexts.Select(c => c.Event.GetSubmissionClient(_serializer, _logger)).Select(c => (c?.IpAddress, c?.UserAgent, c?.Version));
        Assert.Equal([("8.8.8.8", "exceptionless", "1.0.0"), ("8.8.4.4", "browser", null), (null, null, null)], clients);
    }

    [Theory]
    [InlineData(" 8.8.8.8 ", "exceptionless/1.0.0", true, "8.8.8.8", "exceptionless", "1.0.0")]
    [InlineData("::1", "Browser", true, "127.0.0.1", "browser", null)]
    [InlineData("8.8.8.8", "exceptionless/latest", false, null, "exceptionless/latest", null)]
    [InlineData("8.8.8.8", null, true, "8.8.8.8", null, null)]
    [InlineData(null, null, true, null, null, null)]
    public async Task EventBatchProcessingAsync_PostInfo_ReplacesSubmittedClient(string? ipAddress, string? userAgent, bool includePrivateInformation, string? expectedIpAddress, string? expectedUserAgent, string? expectedVersion)
    {
        // Arrange
        var plugin = new SubmissionClientPlugin(_options, Log);
        var context = CreateContext(new EventPostInfo { IpAddress = ipAddress, UserAgent = userAgent });
        context.IncludePrivateInformation = includePrivateInformation;

        // Act
        await plugin.EventBatchProcessingAsync([context]);

        // Assert
        var client = context.Event.GetSubmissionClient(_serializer, _logger);
        Assert.Equal((expectedIpAddress, expectedUserAgent, expectedVersion), (client?.IpAddress, client?.UserAgent, client?.Version));
    }

    [Fact]
    public async Task EventBatchProcessingAsync_WithoutPostInfo_RemovesSubmittedClient()
    {
        // Arrange
        var plugin = new SubmissionClientPlugin(_options, Log);
        var context = CreateContext(null);

        // Act
        await plugin.EventBatchProcessingAsync([context]);
        await plugin.EventBatchProcessingAsync([]);

        // Assert
        Assert.Null(context.Event.GetSubmissionClient(_serializer, _logger));
    }

    private static EventContext CreateContext(EventPostInfo? post)
    {
        var ev = new PersistentEvent();
        ev.SetSubmissionClient(new SubmissionClient { IpAddress = "1.2.3.4", UserAgent = "submitted" });
        return new EventContext(ev, new Organization(), new Project(), post);
    }
}
