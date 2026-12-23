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
    /// Parses a key=value connection string. Errors name the setting but not its value, which can contain credentials.
    /// </summary>
    public static Dictionary<string, string?> ParseConnectionString(this IConfiguration config, string name)
    {
        try
        {
            return config.GetConnectionString(name).ParseConnectionString();
        }
        catch (ArgumentException)
        {
            throw new ArgumentException($"ConnectionStrings:{name} must contain key=value pairs separated by semicolons.");
        }
    }

    /// <summary>
    /// Gets a connection string in the driver's own format. An inline value wins over the one named after the provider,
    /// and an inline server=... is only the fallback.
    /// </summary>
    public static string? GetNativeConnectionString(this IConfiguration config, string provider, Dictionary<string, string?> inline)
    {
        var shared = config.GetConnectionString(provider).ParseConnectionString(defaultKey: "server");
        return JoinNativeConnectionString(inline)
            ?? JoinNativeConnectionString(shared)
            ?? shared.GetValueOrDefault("server")
            ?? inline.GetValueOrDefault("server");
    }

    // The key=value parser splits a native value at its first "=", or returns it whole as "server" when it can't.
    private static string? JoinNativeConnectionString(Dictionary<string, string?> data)
    {
        string native = String.Join(';', data.Where(p => p.Key.ToLowerInvariant() is not ("provider" or "server")).Select(p => $"{p.Key}={p.Value}"));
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
