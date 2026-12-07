using System.Net;
using System.Net.Http.Headers;
using Exceptionless.Core.Configuration;
using Exceptionless.Core.Services;
using Foundatio.Caching;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Exceptionless.Tests.Services;

public sealed class OAuthClientMetadataServiceTests
{
    [Theory]
    [InlineData("https://oauth.example/client.json", true)]
    [InlineData("https://oauth.example/clients/client.json", true)]
    [InlineData("https://oauth.example", false)]
    [InlineData("https://oauth.example/", false)]
    [InlineData("http://oauth.example/client.json", false)]
    [InlineData("https://oauth.example/client.json#fragment", false)]
    public void TryCreateClientMetadataDocumentUri_WithClientId_ValidatesHttpsPath(string clientId, bool expected)
    {
        // Arrange is provided by the theory data.

        // Act
        bool isValid = OAuthClientMetadataService.TryCreateClientMetadataDocumentUri(clientId, out _);

        // Assert
        Assert.Equal(expected, isValid);
    }

    [Fact]
    public async Task GetClientMetadataAsync_PublisherTimesOut_CachesUnavailableResult()
    {
        // Arrange
        var handler = new StubHttpMessageHandler(() => throw new TaskCanceledException());
        using var service = CreateService(handler);
        const string clientId = "https://oauth.example/client.json";

        // Act
        var timedOut = await service.ClientMetadataService.GetClientMetadataAsync(clientId);
        var cached = await service.ClientMetadataService.GetClientMetadataAsync(clientId);

        // Assert
        Assert.Null(timedOut);
        Assert.Null(cached);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task GetClientMetadataAsync_NoStoreResponse_DoesNotCacheDocument()
    {
        // Arrange
        var handler = new StubHttpMessageHandler(CreateMetadataResponse);
        using var service = CreateService(handler);

        // Act
        var firstResult = await service.ClientMetadataService.GetClientMetadataAsync("https://oauth.example/client.json");
        var secondResult = await service.ClientMetadataService.GetClientMetadataAsync("https://oauth.example/client.json");

        // Assert
        Assert.NotNull(firstResult);
        Assert.NotNull(secondResult);
        Assert.Equal(2, handler.RequestCount);

        static HttpResponseMessage CreateMetadataResponse()
        {
            var response = CreateSuccessfulMetadataResponse();
            response.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
            return response;
        }
    }

    [Fact]
    public async Task GetClientMetadataAsync_PrivateResponse_DoesNotCacheDocument()
    {
        // Arrange
        var handler = new StubHttpMessageHandler(CreateMetadataResponse);
        using var service = CreateService(handler);

        // Act
        var firstResult = await service.ClientMetadataService.GetClientMetadataAsync("https://oauth.example/client.json");
        var secondResult = await service.ClientMetadataService.GetClientMetadataAsync("https://oauth.example/client.json");

        // Assert
        Assert.NotNull(firstResult);
        Assert.NotNull(secondResult);
        Assert.Equal(2, handler.RequestCount);

        static HttpResponseMessage CreateMetadataResponse()
        {
            var response = CreateSuccessfulMetadataResponse();
            response.Headers.CacheControl = new CacheControlHeaderValue
            {
                Private = true,
                MaxAge = TimeSpan.FromHours(1)
            };
            return response;
        }
    }

    [Fact]
    public async Task GetClientMetadataAsync_VaryWildcardResponse_DoesNotCacheDocument()
    {
        // Arrange
        var handler = new StubHttpMessageHandler(CreateMetadataResponse);
        using var service = CreateService(handler);

        // Act
        var firstResult = await service.ClientMetadataService.GetClientMetadataAsync("https://oauth.example/client.json");
        var secondResult = await service.ClientMetadataService.GetClientMetadataAsync("https://oauth.example/client.json");

        // Assert
        Assert.NotNull(firstResult);
        Assert.NotNull(secondResult);
        Assert.Equal(2, handler.RequestCount);

        static HttpResponseMessage CreateMetadataResponse()
        {
            var response = CreateSuccessfulMetadataResponse();
            response.Headers.CacheControl = new CacheControlHeaderValue { MaxAge = TimeSpan.FromHours(1) };
            response.Headers.Vary.Add("*");
            return response;
        }
    }

    [Fact]
    public async Task GetClientMetadataAsync_ExpiredLegacyCacheEntry_FetchesPublishedMethods()
    {
        // Arrange
        const string clientId = "https://oauth.example/client.json";
        const string legacyCacheKey = "oauth:cimd:lfHB35jnNfNOS-tQDAdnF_W8BE5KeiT1d2mz526j49g";
        var handler = new StubHttpMessageHandler(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                {
                  "client_id": "https://oauth.example/client.json",
                  "client_name": "Example Client",
                  "redirect_uris": ["https://oauth.example/callback"],
                  "token_endpoint_auth_method": "private_key_jwt",
                  "token_endpoint_auth_methods_supported": ["none", "private_key_jwt"]
                }
                """)
        });
        var clock = new FakeTimeProvider();
        using var service = CreateService(handler, clock);
        await service.Cache.SetAsync(legacyCacheKey, new OAuthClientMetadataDocument
        {
            ClientId = clientId,
            ClientName = "Example Client",
            RedirectUris = ["https://oauth.example/callback"],
            TokenEndpointAuthMethod = "private_key_jwt"
        }, TimeSpan.FromMinutes(1));

        // Act
        var cached = await service.ClientMetadataService.GetClientMetadataAsync(clientId);
        int requestsBeforeExpiry = handler.RequestCount;
        clock.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1));
        var metadata = await service.ClientMetadataService.GetClientMetadataAsync(clientId);

        // Assert
        Assert.NotNull(cached);
        Assert.Null(cached.TokenEndpointAuthMethodsSupported);
        Assert.Equal(0, requestsBeforeExpiry);
        Assert.NotNull(metadata);
        Assert.NotNull(metadata.TokenEndpointAuthMethodsSupported);
        Assert.Equal(["none", "private_key_jwt"], metadata.TokenEndpointAuthMethodsSupported);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task GetClientMetadataAsync_MaxAgeResponse_CachesDocument()
    {
        // Arrange
        var handler = new StubHttpMessageHandler(CreateMetadataResponse);
        using var service = CreateService(handler);

        // Act
        var firstResult = await service.ClientMetadataService.GetClientMetadataAsync("https://oauth.example/client.json");
        var secondResult = await service.ClientMetadataService.GetClientMetadataAsync("https://oauth.example/client.json");

        // Assert
        Assert.NotNull(firstResult);
        Assert.NotNull(secondResult);
        Assert.Equal(1, handler.RequestCount);

        static HttpResponseMessage CreateMetadataResponse()
        {
            var response = CreateSuccessfulMetadataResponse();
            response.Headers.CacheControl = new CacheControlHeaderValue { MaxAge = TimeSpan.FromMinutes(10) };
            return response;
        }
    }

    [Fact]
    public async Task GetClientMetadataAsync_ZeroSharedMaxAgeResponse_DoesNotCacheDocument()
    {
        // Arrange
        var handler = new StubHttpMessageHandler(CreateMetadataResponse);
        using var service = CreateService(handler);

        // Act
        var firstResult = await service.ClientMetadataService.GetClientMetadataAsync("https://oauth.example/client.json");
        var secondResult = await service.ClientMetadataService.GetClientMetadataAsync("https://oauth.example/client.json");

        // Assert
        Assert.NotNull(firstResult);
        Assert.NotNull(secondResult);
        Assert.Equal(2, handler.RequestCount);

        static HttpResponseMessage CreateMetadataResponse()
        {
            var response = CreateSuccessfulMetadataResponse();
            response.Headers.CacheControl = new CacheControlHeaderValue
            {
                MaxAge = TimeSpan.FromHours(1),
                SharedMaxAge = TimeSpan.Zero
            };
            return response;
        }
    }

    [Fact]
    public async Task GetClientMetadataAsync_ExpiresResponse_UsesResponseDateAndAge()
    {
        // Arrange
        var localTime = new FakeTimeProvider(new DateTimeOffset(2026, 8, 15, 10, 0, 0, TimeSpan.Zero));
        var handler = new StubHttpMessageHandler(CreateMetadataResponse);
        using var service = CreateService(handler, localTime);

        // Act
        var firstResult = await service.ClientMetadataService.GetClientMetadataAsync("https://oauth.example/client.json");
        localTime.Advance(TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(1));
        var secondResult = await service.ClientMetadataService.GetClientMetadataAsync("https://oauth.example/client.json");

        // Assert
        Assert.NotNull(firstResult);
        Assert.NotNull(secondResult);
        Assert.Equal(2, handler.RequestCount);

        static HttpResponseMessage CreateMetadataResponse()
        {
            var response = CreateSuccessfulMetadataResponse();
            response.Headers.Date = new DateTimeOffset(2026, 8, 15, 11, 0, 0, TimeSpan.Zero);
            response.Headers.Age = TimeSpan.FromMinutes(1);
            response.Content.Headers.Expires = new DateTimeOffset(2026, 8, 15, 11, 5, 0, TimeSpan.Zero);
            return response;
        }
    }

    private static OAuthClientMetadataServiceFixture CreateService(HttpMessageHandler handler, TimeProvider? timeProvider = null)
    {
        timeProvider ??= TimeProvider.System;
        var cache = new InMemoryCacheClient(new InMemoryCacheClientOptions
        {
            LoggerFactory = NullLoggerFactory.Instance,
            TimeProvider = timeProvider
        });
        var httpClient = new HttpClient(handler);
        var service = new OAuthClientMetadataService(
            httpClient,
            new OAuthServerOptions(),
            cache,
            NullLogger<OAuthClientMetadataService>.Instance,
            timeProvider);

        return new OAuthClientMetadataServiceFixture(service, httpClient, cache);
    }

    private static HttpResponseMessage CreateSuccessfulMetadataResponse()
    {
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                {
                  "client_id": "https://oauth.example/client.json",
                  "client_name": "Example Client",
                  "redirect_uris": ["https://oauth.example/callback"]
                }
                """)
        };
    }

    private sealed class StubHttpMessageHandler(Func<HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            return Task.FromResult(responseFactory());
        }
    }

    private sealed record OAuthClientMetadataServiceFixture(
        OAuthClientMetadataService ClientMetadataService,
        HttpClient HttpClient,
        InMemoryCacheClient Cache) : IDisposable
    {
        public void Dispose()
        {
            HttpClient.Dispose();
            Cache.Dispose();
        }
    }
}
