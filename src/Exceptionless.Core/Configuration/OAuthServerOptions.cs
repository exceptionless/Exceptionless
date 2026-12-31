using Microsoft.Extensions.Configuration;

namespace Exceptionless.Core.Configuration;

public class OAuthServerOptions
{
    private static readonly IReadOnlyCollection<string> KnownRedirectHosts =
    [
        "claude.ai",
        "claude.com",
        "chatgpt.com",
        "chat.openai.com",
        "vscode.dev",
        "insiders.vscode.dev",
        "cursor.com",
        "www.cursor.com",
        "grok.com"
    ];

    public TimeSpan AuthorizationCodeLifetime { get; internal set; } = TimeSpan.FromMinutes(5);
    public TimeSpan AccessTokenLifetime { get; internal set; } = TimeSpan.FromHours(1);
    public TimeSpan RefreshTokenLifetime { get; internal set; } = TimeSpan.FromDays(30);
    public TimeSpan RefreshTokenReuseGracePeriod { get; internal set; } = TimeSpan.FromHours(1);
    public bool EnableClientIdMetadataDocuments { get; internal set; } = true;
    public int DynamicClientRegistrationIpLimit { get; internal set; } = 20;
    public TimeSpan ClientMetadataDocumentCacheLifetime { get; internal set; } = TimeSpan.FromHours(1);
    public TimeSpan ClientMetadataDocumentRequestTimeout { get; internal set; } = TimeSpan.FromSeconds(5);
    public int ClientMetadataDocumentMaxBytes { get; internal set; } = 32 * 1024;
    public IReadOnlyCollection<string> AllowedRedirectHosts { get; internal set; } = [];

    /// <summary>
    /// Anyone can register a client under any name, so an authorization code may only go to this computer or a trusted host.
    /// </summary>
    public bool IsRedirectHostAllowed(Uri redirectUri)
    {
        if (redirectUri.IsLoopback)
            return true;

        return String.Equals(redirectUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && (KnownRedirectHosts.Contains(redirectUri.IdnHost, StringComparer.OrdinalIgnoreCase)
                || AllowedRedirectHosts.Contains(redirectUri.IdnHost, StringComparer.OrdinalIgnoreCase));
    }

    public static OAuthServerOptions ReadFromConfiguration(IConfiguration config)
    {
        var options = new OAuthServerOptions();
        options.AuthorizationCodeLifetime = TimeSpan.FromMinutes(config.GetValue("OAuthServer:AuthorizationCodeLifetimeMinutes", 5));
        options.AccessTokenLifetime = TimeSpan.FromMinutes(config.GetValue("OAuthServer:AccessTokenLifetimeMinutes", 60));
        options.RefreshTokenLifetime = TimeSpan.FromDays(config.GetValue("OAuthServer:RefreshTokenLifetimeDays", 30));
        options.RefreshTokenReuseGracePeriod = TimeSpan.FromMinutes(Math.Max(0, config.GetValue("OAuthServer:RefreshTokenReuseGracePeriodMinutes", 60)));
        options.EnableClientIdMetadataDocuments = config.GetValue("OAuthServer:EnableClientIdMetadataDocuments", true);
        options.DynamicClientRegistrationIpLimit = config.GetValue("OAuthServer:DynamicClientRegistrationIpLimit", 20);
        options.ClientMetadataDocumentCacheLifetime = TimeSpan.FromMinutes(config.GetValue("OAuthServer:ClientMetadataDocumentCacheLifetimeMinutes", 60));
        options.ClientMetadataDocumentRequestTimeout = TimeSpan.FromSeconds(config.GetValue("OAuthServer:ClientMetadataDocumentRequestTimeoutSeconds", 5));
        options.ClientMetadataDocumentMaxBytes = config.GetValue("OAuthServer:ClientMetadataDocumentMaxBytes", 32 * 1024);
        options.AllowedRedirectHosts = config.GetSection("OAuthServer:AllowedRedirectHosts")
            .GetChildren()
            .Select(c => c.Value?.Trim())
            .Where(v => !String.IsNullOrEmpty(v))
            .Select(v => ParseRedirectHost(v!))
            .ToList();
        return options;
    }

    private static string ParseRedirectHost(string host)
    {
        if (Uri.CheckHostName(host) is not (UriHostNameType.Dns or UriHostNameType.IPv4))
            throw new ArgumentException($"OAuthServer:AllowedRedirectHosts value '{host}' is not valid. Use a host name without a scheme, port, path, or wildcard, such as 'agent.example.com'.");

        return new Uri($"https://{host}").IdnHost;
    }
}

public record OAuthClientOptions
{
    public required string ClientId { get; init; }
    public required string Name { get; init; }
    public IReadOnlyCollection<string> RedirectUris { get; init; } = [];
    public IReadOnlyCollection<string> Scopes { get; init; } = [];
    public bool IsDisabled { get; init; }
    public bool IsAdministratorCreated { get; init; }

    internal OAuthClientOptions Normalize()
    {
        return this with
        {
            RedirectUris = RedirectUris
                .Where(u => !String.IsNullOrWhiteSpace(u))
                .Select(u => u.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToArray(),
            Scopes = Scopes
                .Where(s => !String.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().ToLowerInvariant())
                .Distinct(StringComparer.Ordinal)
                .ToArray()
        };
    }
}
