using System.Net;
using System.Net.Http.Headers;
using System.Net.ServerSentEvents;
using System.Net.WebSockets;
using System.Text;
using Exceptionless.Core.Messaging.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Utility;
using Exceptionless.Tests.Extensions;
using Exceptionless.Web.Hubs;
using Exceptionless.Web.Models;
using FluentRest;
using Foundatio.Messaging;
using Foundatio.Repositories.Models;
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
        // Act
        using var response = await SendPushRequestAsync(token);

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
        await using var stream = await ConnectAsync(await LoginAsync());

        // Act
        TimeProvider.Advance(TimeSpan.FromDays(100));
        GetService<SseConnectionManager>().KeepAlive();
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
        await using var stream = await ConnectAsync(token, factory.CreateClient());

        // Act
        factory.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
        string? next = await stream.ReadAsync();

        // Assert
        Assert.Null(next);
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
    public async Task GetAsync_MembershipChangesWhileConnected_FollowsCurrentAccess()
    {
        // Arrange
        string token = await LoginAsync();
        await using var stream = await ConnectAsync(token);
        var user = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_ORG_USER_EMAIL);
        Assert.NotNull(user);

        // Act
        await _publisher.PublishAsync(new UserMembershipChanged { ChangeType = ChangeType.Removed, OrganizationId = SampleDataService.TEST_ORG_ID, UserId = user.Id }, cancellationToken: TestCancellationToken);
        await _publisher.PublishAsync(new PlanChanged { OrganizationId = SampleDataService.TEST_ORG_ID }, cancellationToken: TestCancellationToken);
        await _publisher.PublishAsync(new UserMembershipChanged { ChangeType = ChangeType.Added, OrganizationId = SampleDataService.FREE_ORG_ID, UserId = user.Id }, cancellationToken: TestCancellationToken);
        await _publisher.PublishAsync(new PlanChanged { OrganizationId = SampleDataService.FREE_ORG_ID }, cancellationToken: TestCancellationToken);
        string[] messages = [await stream.ReadMessageAsync(), await stream.ReadMessageAsync(), await stream.ReadMessageAsync()];
        await SendRequestAsync(r => r.BearerToken(token).AppendPath("auth/logout").StatusCodeShouldBeOk());
        string? next = await stream.ReadAsync();

        // Assert
        Assert.Contains("UserMembershipChanged", messages[0]);
        Assert.Contains(SampleDataService.TEST_ORG_ID, messages[0]);
        Assert.Contains("UserMembershipChanged", messages[1]);
        Assert.Contains(SampleDataService.FREE_ORG_ID, messages[1]);
        Assert.Contains("PlanChanged", messages[2]);
        Assert.Contains(SampleDataService.FREE_ORG_ID, messages[2]);
        Assert.Null(next);
        Assert.Equal(0, await GetService<IConnectionMapping>().GetGroupConnectionCountAsync(SampleDataService.FREE_ORG_ID));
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
        var user = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_ORG_USER_EMAIL);
        Assert.NotNull(user);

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
            if (message is not "{}")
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
            } while (data is "{}");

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
