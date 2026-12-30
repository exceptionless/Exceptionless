using Foundatio.Utility;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Exceptionless.Core.Extensions;

public static class ConfigurationExtensions
{
    public static IServiceCollection AddAppOptions(this IServiceCollection services, AppOptions appOptions)
    {
        services.AddSingleton(appOptions);
        services.AddSingleton(appOptions.CacheOptions);
        services.AddSingleton(appOptions.MessageBusOptions);
        services.AddSingleton(appOptions.QueueOptions);
        services.AddSingleton(appOptions.StorageOptions);
        services.AddSingleton(appOptions.EmailOptions);
        services.AddSingleton(appOptions.ElasticsearchOptions);
        services.AddSingleton(appOptions.IntercomOptions);
        services.AddSingleton(appOptions.SlackOptions);
        services.AddSingleton(appOptions.StripeOptions);
        services.AddSingleton(appOptions.AuthOptions);
        services.AddSingleton(appOptions.OAuthServerOptions);

        return services;
    }

    public static string ToScope(this AppMode mode)
    {
        return mode switch
        {
            AppMode.Development => "dev",
            AppMode.Staging => "stage",
            AppMode.Production => "prod",
            _ => String.Empty
        };
    }

    public static List<string> GetValueList(this IConfiguration config, string key, char[]? separators = null)
    {
        string? value = config.GetValue<string>(key);
        if (String.IsNullOrEmpty(value))
            return [];

        separators ??= [','];
        return value.Split(separators, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToList();
    }

    /// <summary>
    /// Gets a connection string in the driver's own format: the inline value, or the one named after the provider when the
    /// inline value is missing or is only a server=... fallback. When both have options they are combined, and the named one can win.
    /// </summary>
    public static string? GetNativeConnectionString(this IConfiguration config, string provider, IReadOnlyDictionary<string, string?> inline)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(inline);

        var named = config.GetConnectionString(provider).ParseConnectionString(defaultKey: "server");
        string? inlineNative = JoinNativeConnectionString(inline, out bool isInlineServer);
        string? namedNative = JoinNativeConnectionString(named, out _);

        if (inlineNative is null || isInlineServer)
            return namedNative ?? inlineNative;

        // A host without options has nothing to add.
        if (namedNative is null || !namedNative.Contains('='))
            return inlineNative;

        var combined = new Dictionary<string, string?>(inline, StringComparer.OrdinalIgnoreCase);
        combined.AddRange(named);
        return JoinNativeConnectionString(combined, out _);
    }

    // The key=value parser splits a native value at its first single "=" and unescapes any "==" before it,
    // or returns the value whole as "server" when it can't. It also splits at every ";", such as one in a password,
    // so whatever follows the first pair belongs to the same value.
    private static string? JoinNativeConnectionString(IReadOnlyDictionary<string, string?> data, out bool isServer)
    {
        var pairs = data.Where(p => !String.Equals(p.Key, "provider", StringComparison.OrdinalIgnoreCase)).ToList();
        isServer = pairs.Count > 0 && String.Equals(pairs[0].Key, "server", StringComparison.OrdinalIgnoreCase);

        var segments = pairs.Select(p => $"{p.Key.Replace("=", "==")}={p.Value}");
        if (isServer)
            segments = segments.Skip(1).Prepend(pairs[0].Value ?? String.Empty);

        string native = String.Join(';', segments);
        return native.Length > 0 ? native : null;
    }

    public static Dictionary<string, object> ToDictionary(this IConfiguration section, params string[] sectionsToSkip)
    {
        var dict = new Dictionary<string, object>();
        foreach (var value in section.GetChildren())
        {
            // kubernetes service variables
            if (value.Key.StartsWith("DEV_", StringComparison.Ordinal))
                continue;

            if (String.IsNullOrEmpty(value.Key) || sectionsToSkip.Contains(value.Key, StringComparer.OrdinalIgnoreCase))
                continue;

            if (value.Value is not null)
                dict[value.Key] = value.Value;

            var subDict = ToDictionary(value);
            if (subDict.Count > 0)
                dict[value.Key] = subDict;
        }

        return dict;
    }
}
