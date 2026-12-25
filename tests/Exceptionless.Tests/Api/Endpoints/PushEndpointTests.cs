using System.Net;
using System.Net.Http.Headers;
using System.Net.ServerSentEvents;
using System.Net.WebSockets;
using System.Text;
using Exceptionless.Core.Messaging.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Utility;
using Exceptionless.Tests.Extensions;
using Exceptionless.Web.Models;
using FluentRest;
using Foundatio.Messaging;
using Foundatio.Repositories.Models;
using Xunit;

namespace Exceptionless.Tests.Api.Endpoints;

public sealed class PushEndpointTests : IntegrationTestsBase
{
    private readonly IMessagePublisher _publisher;
    private readonly IUserRepository _userRepository;

    public PushEndpointTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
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
    public async Task GetAsync_WithoutUserToken_ReturnsUnauthorized(string? token)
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

    private Task<HttpResponseMessage> SendPushRequestAsync(string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "api/v2/push");
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return _server.CreateClient().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestCancellationToken);
    }

    private async Task<PushStream> ConnectAsync(string token)
    {
        var response = await SendPushRequestAsync(token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadAsStreamAsync(TestCancellationToken);
        var stream = new PushStream(response, SseParser.Create(body).EnumerateAsync(TestCancellationToken).GetAsyncEnumerator(TestCancellationToken));
        Assert.Equal("{}", await stream.ReadAsync());
        return stream;
    }

    private Task<WebSocket> ConnectWebSocketAsync(string token)
    {
        return _server.CreateWebSocketClient().ConnectAsync(new Uri($"ws://localhost/api/v2/push?access_token={token}"), TestCancellationToken);
    }

    private async Task<string> ReceiveMessageAsync(WebSocket socket)
    {
        byte[] buffer = new byte[4096];
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, TestCancellationToken);
            string message = Encoding.UTF8.GetString(buffer, 0, result.Count);
            if (message is not "{}")
                return message;
        }
    }

    private sealed class PushStream(HttpResponseMessage response, IAsyncEnumerator<SseItem<string>> events) : IAsyncDisposable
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
            return events.DisposeAsync();
        }
    }
}
