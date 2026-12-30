using System.Net;
using System.Text.Json;
using Exceptionless.Core.Models;
using Exceptionless.Core.Plugins.WebHook;
using Exceptionless.Core.Services;
using Exceptionless.Tests.Utility;
using Moq;
using Xunit;

namespace Exceptionless.Tests.Services;

public sealed class WebHookTestServiceTests : TestWithServices
{
    private readonly WebHookDataPluginManager _webHookDataPluginManager;
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly Organization _organization;
    private readonly Project _project;

    public WebHookTestServiceTests(ITestOutputHelper output) : base(output)
    {
        _webHookDataPluginManager = GetService<WebHookDataPluginManager>();
        _jsonOptions = GetService<JsonSerializerOptions>();
        _organization = new Organization { Id = TestConstants.OrganizationId, Name = "Acme" };
        _project = new Project { Id = TestConstants.ProjectId, OrganizationId = TestConstants.OrganizationId, Name = "Store API" };
    }

    [Theory]
    [InlineData(WebHook.KnownVersions.Version2, WebHook.KnownEventTypes.NewError, "https://example.com/webhook", "message")]
    [InlineData(WebHook.KnownVersions.Version2, WebHook.KnownEventTypes.StackPromoted, "https://example.com/webhook", "title")]
    [InlineData(WebHook.KnownVersions.Version1, WebHook.KnownEventTypes.NewError, "https://example.com/webhook", "Message")]
    [InlineData(WebHook.KnownVersions.Version1, WebHook.KnownEventTypes.StackPromoted, "https://example.com/webhook", "Title")]
    [InlineData(WebHook.KnownVersions.Version2, WebHook.KnownEventTypes.NewError, "https://example.com/slack", "attachments")]
    public async Task SendAsync_WebHookFormat_SendsMatchingSamplePayload(string version, string eventType, string url, string expectedProperty)
    {
        // Arrange
        string? body = null;
        var service = CreateService(async (request, cancellationToken) =>
        {
            body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        // Act
        var result = await service.SendAsync(CreateWebHook(url, version, eventType), _organization, _project, TestCancellationToken);

        // Assert
        Assert.Equal(200, result?.StatusCode);
        Assert.NotNull(body);
        using var json = JsonDocument.Parse(body);
        Assert.True(json.RootElement.TryGetProperty(expectedProperty, out _), body);
        Assert.Contains("Test message from Exceptionless", body);
    }

    [Fact]
    public async Task SendAsync_EndpointReturnsError_ReturnsStatusCode()
    {
        // Arrange
        var service = CreateService((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Gone)));

        // Act
        var result = await service.SendAsync(CreateWebHook("https://example.com/webhook"), _organization, _project, TestCancellationToken);

        // Assert
        Assert.Equal(410, result?.StatusCode);
    }

    [Fact]
    public async Task SendAsync_EndpointUnreachable_ReturnsNoStatusCodeAndLogsSafeDestination()
    {
        // Arrange
        var service = CreateService((_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("Connection failed")));

        // Act
        var result = await service.SendAsync(CreateWebHook("https://example.com/private-capability"), _organization, _project, TestCancellationToken);

        // Assert
        Assert.NotNull(result);
        Assert.Null(result.StatusCode);
        Assert.Contains(Log.LogEntries, entry => entry.Message.Contains("https://example.com", StringComparison.Ordinal));
        Assert.DoesNotContain(Log.LogEntries, entry => entry.Message.Contains("private-capability", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SendAsync_PromotedSlackWebHook_ReturnsNullWithoutSending()
    {
        // Arrange
        int requests = 0;
        var service = CreateService((_, _) =>
        {
            requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        // Act
        var result = await service.SendAsync(CreateWebHook("https://example.com/slack", eventType: WebHook.KnownEventTypes.StackPromoted), _organization, _project, TestCancellationToken);

        // Assert
        Assert.Null(result);
        Assert.Equal(0, requests);
    }

    private WebHookTestService CreateService(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
    {
        var factory = new Mock<IHttpClientFactory>(MockBehavior.Strict);
        factory.Setup(value => value.CreateClient(WebHookDelivery.HttpClientName)).Returns(() => new HttpClient(new DelegateHandler(send)));
        return new WebHookTestService(_webHookDataPluginManager, factory.Object, _jsonOptions, TimeProvider, Log.CreateLogger<WebHookTestService>());
    }

    private static WebHook CreateWebHook(string url, string version = WebHook.KnownVersions.Version2, string eventType = WebHook.KnownEventTypes.NewError) => new()
    {
        Id = TestConstants.WebHookId,
        OrganizationId = TestConstants.OrganizationId,
        ProjectId = TestConstants.ProjectId,
        Url = url,
        Version = version,
        EventTypes = [eventType]
    };

    private sealed class DelegateHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
