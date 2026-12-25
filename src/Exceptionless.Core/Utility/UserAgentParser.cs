using Foundatio.Caching;
using Microsoft.Extensions.Logging;
using UAParser;

namespace Exceptionless.Core.Utility;

public sealed class UserAgentParser
{
    private const int MaximumCachedUserAgentLength = 512;

    private static readonly Lazy<Parser> _parser = new(() => Parser.GetDefault());
    private readonly InMemoryCacheClient _localCache;
    private readonly ILogger _logger;

    public UserAgentParser(TimeProvider timeProvider, ILoggerFactory loggerFactory)
    {
        _localCache = new InMemoryCacheClient(new InMemoryCacheClientOptions { MaxItems = 1000, CloneValues = true, TimeProvider = timeProvider, LoggerFactory = loggerFactory });
        _logger = loggerFactory.CreateLogger<UserAgentParser>();
    }

    internal int CachedCount => _localCache.Count;

    public async Task<ClientInfo?> ParseAsync(string userAgent)
    {
        if (String.IsNullOrEmpty(userAgent))
            return null;

        // Clients choose this value, so keep very long ones from growing the cache.
        if (userAgent.Length > MaximumCachedUserAgentLength)
            return Parse(userAgent);

        var cacheValue = await _localCache.GetAsync<ClientInfo>(userAgent);
        if (cacheValue.HasValue)
            return cacheValue.Value;

        var info = Parse(userAgent);
        await _localCache.SetAsync(userAgent, info);
        return info;
    }

    private ClientInfo? Parse(string userAgent)
    {
        try
        {
            return _parser.Value.Parse(userAgent);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Unable to parse user agent {UserAgent}. Exception: {Message}", userAgent, ex.Message);
            return null;
        }
    }
}
