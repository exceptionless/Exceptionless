using System.Net;
using System.Net.Http.Headers;
using System.Net.ServerSentEvents;
using System.Net.WebSockets;
using System.Text;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Messaging.Models;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Utility;
using Exceptionless.Tests.Extensions;
using Exceptionless.Tests.Hubs;
using Exceptionless.Web.Hubs;
using Exceptionless.Web.Models;
using FluentRest;
using Foundatio.Messaging;
using Foundatio.Repositories;
using Foundatio.Repositories.Models;
using Microsoft.AspNetCore.TestHost;
using Xunit;

namespace Exceptionless.Tests.Api.Endpoints;

public sealed class PushEndpointTests : IntegrationTestsBase
{
    private readonly AppWebHostFactory _factory;
    private readonly IMessagePublisher _publisher;
    private readonly IUserRepository _userRepository;

    public PushEndpointTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _factory = factory;
        _publisher = GetService<IMessagePublisher>();
        _userRepository = GetService<IUserRepository>();
    }

    protected override async Task ResetDataAsync()
    {
        await base.ResetDataAsync();
        var service = GetService<SampleDataService>();
        await service.CreateDataAsync();
    }

    [Fact]
    public async Task GetAsync_OrganizationMessage_StreamsSameJsonAsWebSocket()
    {
        // Arrange
        string token = await LoginAsync();
        await using var stream = await ConnectAsync(token);
        using var socket = await ConnectWebSocketAsync(token);
        await WaitForConnectionCountAsync(2);

        // Act
        await _publisher.PublishAsync(new PlanOverage { OrganizationId = SampleDataService.FREE_ORG_ID }, cancellationToken: TestCancellationToken);
        await _publisher.PublishAsync(new PlanOverage { OrganizationId = SampleDataService.TEST_ORG_ID, IsHourly = true }, cancellationToken: TestCancellationToken);
        string streamed = await stream.ReadMessageAsync();
        string sent = await ReceiveMessageAsync(socket);
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, TestCancellationToken);

        // Assert
        Assert.Equal("text/event-stream", stream.Response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no", Assert.Single(stream.Response.Headers.GetValues("X-Accel-Buffering")));
        Assert.Equal($$$"""{"type":"PlanOverage","message":{"organization_id":"{{{SampleDataService.TEST_ORG_ID}}}","is_hourly":true}}""", streamed);
        Assert.Equal(sent, streamed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("invalid")]
    [InlineData(SampleDataService.TEST_API_KEY)]
    [InlineData(SampleDataService.TEST_USER_API_KEY)]
    public async Task GetAsync_NotSignedIn_ReturnsUnauthorized(string? token)
    {
        // Arrange
        using var client = _server.CreateClient();

        // Act
        using var response = await SendPushRequestAsync(token, client);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ConnectWebSocketAsync_InvalidToken_ClosesWithUnauthorizedStatus()
    {
        // Arrange
        using var socket = await ConnectWebSocketAsync("invalid");

        // Act
        var result = await socket.ReceiveAsync(new byte[256], TestCancellationToken);

        // Assert
        Assert.Equal((WebSocketCloseStatus)4401, result.CloseStatus);
        Assert.Equal("Unauthorized", result.CloseStatusDescription);
    }

    [Fact]
    public async Task GetAsync_UserLogsOut_EndsStreamAndRejectsReconnect()
    {
        // Arrange
        string token = await LoginAsync();
        await using var stream = await ConnectAsync(token);

        // Act
        await SendRequestAsync(r => r.BearerToken(token).AppendPath("auth/logout").StatusCodeShouldBeOk());
        string? next = await stream.ReadAsync();
        using var reconnect = await SendPushRequestAsync(token);

        // Assert
        Assert.Null(next);
        Assert.Equal(HttpStatusCode.Unauthorized, reconnect.StatusCode);
    }

    [Fact]
    public async Task GetAsync_TokenExpires_EndsStream()
    {
        // Arrange
        var connectionManager = GetService<SseConnectionManager>();
        await using var stream = await ConnectAsync(await LoginAsync());

        // Act
        TimeProvider.Advance(TimeSpan.FromDays(100));
        connectionManager.KeepAlive();
        string? next = await stream.ReadAsync();

        // Assert
        Assert.Null(next);
    }

    [Fact]
    public async Task GetAsync_ServerShutsDown_EndsStream()
    {
        // Arrange
        string token = await LoginAsync();
        await using var factory = _factory.WithWebHostBuilder(_ => { });
        await factory.Server.WaitForReadyAsync();
        var lifetime = factory.Services.GetRequiredService<IHostApplicationLifetime>();
        await using var stream = await ConnectAsync(token, factory.CreateClient());

        // Act
        lifetime.StopApplication();
        string? next = await stream.ReadAsync();

        // Assert
        Assert.Null(next);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetAsync_AccessChangesDuringRegistration_EndsStreamBeforeFirstMessage(bool logsOut)
    {
        // Arrange
        string token = await LoginAsync();
        var user = await GetUserAsync();
        var canAdd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var innerMapping = new ConnectionMapping();
        var connectionMapping = new DelayedConnectionMapping(innerMapping) { CanAdd = canAdd.Task };
        // This server has its own message bus, so like a stream that isn't registered yet, it misses the change message.
        await using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.ReplaceSingleton<IConnectionMapping>(connectionMapping)));
        await factory.Server.WaitForReadyAsync();
        using var timeout = CreateTimeout();

        // Act
        var request = SendPushRequestAsync(token, factory.CreateClient());
        await connectionMapping.AddStarted.WaitAsync(timeout.Token);
        if (logsOut)
        {
            await SendRequestAsync(r => r.BearerToken(token).AppendPath("auth/logout").StatusCodeShouldBeOk());
        }
        else
        {
            user.OrganizationIds.Remove(SampleDataService.TEST_ORG_ID);
            await _userRepository.SaveAsync(user, o => o.ImmediateConsistency());
        }

        canAdd.SetResult();
        using var response = await request.WaitAsync(timeout.Token);
        string body = await response.Content.ReadAsStringAsync(timeout.Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(body);
        Assert.Equal(0, innerMapping.TrackedKeyCount);
    }

    [Fact]
    public async Task ConnectWebSocketAsync_PeerNeverAnswersLogout_UnregistersConnection()
    {
        // Arrange
        string token = await LoginAsync();
        using var socket = await ConnectWebSocketAsync(token);
        await WaitForConnectionCountAsync(1);

        // Act
        await SendRequestAsync(r => r.BearerToken(token).AppendPath("auth/logout").StatusCodeShouldBeOk());

        // Assert
        await WaitForConnectionCountAsync(0);
    }

    [Fact]
    public async Task GetAsync_UserRemovedFromOrganization_StopsItsMessages()
    {
        // Arrange
        await using var stream = await ConnectAsync(await LoginAsync());
        var user = await GetUserAsync();

        // Act
        await PublishMembershipChangedAsync(ChangeType.Removed, SampleDataService.TEST_ORG_ID, user.Id);
        await _publisher.PublishAsync(new PlanChanged { OrganizationId = SampleDataService.TEST_ORG_ID }, cancellationToken: TestCancellationToken);
        await _publisher.PublishAsync(new EntityChanged { ChangeType = ChangeType.Saved, Id = user.Id, Type = nameof(User) }, cancellationToken: TestCancellationToken);
        string removed = await stream.ReadMessageAsync();
        string next = await stream.ReadMessageAsync();

        // Assert
        Assert.Contains("UserMembershipChanged", removed);
        Assert.Contains("UserChanged", next);
    }

    [Fact]
    public async Task GetAsync_UserJoinsOrganization_StreamsItsMessages()
    {
        // Arrange
        await using var stream = await ConnectAsync(await LoginAsync());
        var user = await GetUserAsync();

        // Act
        await PublishMembershipChangedAsync(ChangeType.Added, SampleDataService.FREE_ORG_ID, user.Id);
        await _publisher.PublishAsync(new PlanChanged { OrganizationId = SampleDataService.FREE_ORG_ID }, cancellationToken: TestCancellationToken);
        string added = await stream.ReadMessageAsync();
        string next = await stream.ReadMessageAsync();

        // Assert
        Assert.Contains("UserMembershipChanged", added);
        Assert.Contains("PlanChanged", next);
    }

    [Fact]
    public async Task GetAsync_StreamEndsAfterUserJoinsOrganization_UnregistersFromIt()
    {
        // Arrange
        var connectionMapping = GetService<IConnectionMapping>();
        string token = await LoginAsync();
        await using var stream = await ConnectAsync(token);
        await PublishMembershipChangedAsync(ChangeType.Added, SampleDataService.FREE_ORG_ID, (await GetUserAsync()).Id);
        await stream.ReadMessageAsync();

        // Act
        await SendRequestAsync(r => r.BearerToken(token).AppendPath("auth/logout").StatusCodeShouldBeOk());
        string? next = await stream.ReadAsync();

        // Assert
        Assert.Null(next);
        Assert.Equal(0, await connectionMapping.GetGroupConnectionCountAsync(SampleDataService.FREE_ORG_ID));
    }

    private async Task<string> LoginAsync()
    {
        var result = await SendRequestAsAsync<TokenResult>(r => r
            .Post()
            .AppendPath("auth/login")
            .Content(new Login { Email = SampleDataService.TEST_ORG_USER_EMAIL, Password = SampleDataService.TEST_ORG_USER_PASSWORD })
            .StatusCodeShouldBeOk());
        Assert.NotNull(result);
        return result.Token;
    }

    private async Task<User> GetUserAsync()
    {
        var user = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_ORG_USER_EMAIL);
        Assert.NotNull(user);
        return user;
    }

    private Task PublishMembershipChangedAsync(ChangeType changeType, string organizationId, string userId)
    {
        var message = new UserMembershipChanged { ChangeType = changeType, OrganizationId = organizationId, UserId = userId };
        return _publisher.PublishAsync(message, cancellationToken: TestCancellationToken);
    }

    private Task<HttpResponseMessage> SendPushRequestAsync(string? token, HttpClient? client = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "api/v2/push");
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return (client ?? _server.CreateClient()).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestCancellationToken);
    }

    private async Task<PushStream> ConnectAsync(string token, HttpClient? client = null)
    {
        var response = await SendPushRequestAsync(token, client);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // One limit for the whole stream. Keepalives would keep restarting a limit on each read.
        var timeout = CreateTimeout();
        var body = await response.Content.ReadAsStreamAsync(timeout.Token);
        var stream = new PushStream(response, timeout, SseParser.Create(body).EnumerateAsync(timeout.Token).GetAsyncEnumerator(timeout.Token));
        Assert.Equal("{}", await stream.ReadAsync());
        return stream;
    }

    private Task<WebSocket> ConnectWebSocketAsync(string token)
    {
        return _server.CreateWebSocketClient().ConnectAsync(new Uri($"ws://localhost/api/v2/push?access_token={token}"), TestCancellationToken);
    }

    /// <summary>
    /// Waits until the organization and its user both have this many connections. The server registers a WebSocket only after
    /// the handshake returns, so a message or logout sent right away can miss it.
    /// </summary>
    private async Task WaitForConnectionCountAsync(int expected)
    {
        var user = await GetUserAsync();
        var connectionMapping = GetService<IConnectionMapping>();
        using var timeout = CreateTimeout();
        while (await connectionMapping.GetGroupConnectionCountAsync(SampleDataService.TEST_ORG_ID) != expected
            || (await connectionMapping.GetUserIdConnectionsAsync(user.Id)).Count != expected)
            await Task.Delay(50, timeout.Token);
    }

    private async Task<string> ReceiveMessageAsync(WebSocket socket)
    {
        using var timeout = CreateTimeout();
        byte[] buffer = new byte[4096];
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, timeout.Token);
            string message = Encoding.UTF8.GetString(buffer, 0, result.Count);
            if (!String.Equals(message, "{}", StringComparison.Ordinal))
                return message;
        }
    }

    private CancellationTokenSource CreateTimeout()
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestCancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        return timeout;
    }

    private sealed class PushStream(HttpResponseMessage response, CancellationTokenSource timeout, IAsyncEnumerator<SseItem<string>> events) : IAsyncDisposable
    {
        public HttpResponseMessage Response => response;

        public async Task<string?> ReadAsync()
        {
            return await events.MoveNextAsync() ? events.Current.Data : null;
        }

        public async Task<string> ReadMessageAsync()
        {
            string? data;
            do
            {
                data = await ReadAsync();
            } while (String.Equals(data, "{}", StringComparison.Ordinal));

            return Assert.IsType<string>(data);
        }

        public ValueTask DisposeAsync()
        {
            response.Dispose();
            timeout.Dispose();
            return events.DisposeAsync();
        }
    }
}
