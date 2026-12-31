using System.Net;
using Exceptionless.Core;
using Exceptionless.Core.Configuration;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Queues.Models;
using Foundatio.Caching;
using Foundatio.Messaging;
using Foundatio.Queues;
using Foundatio.Storage;
using Foundatio.Xunit;
using StackExchange.Redis;
using Xunit;

namespace Exceptionless.Tests.Configuration;

/// <summary>
/// Reads the complete set of environment variables of each documented way to host Exceptionless. All values are synthetic.
/// </summary>
public class HostingConfigurationTests(ITestOutputHelper output) : TestWithLoggingBase(output)
{
    private const string RedisPassword = "aB3+dE6/gH9@jK2:mN5!pQ8";
    private const string RedisHost = "redis.example.test:6379";
    private const string RedisWithPassword = $"{RedisHost},password={RedisPassword},abortConnect=false";
    // Nothing listens on this port, so the client is created without a server.
    private const string OfflineRedis = "localhost:1,connectTimeout=1";
    private const string RedisWithoutPort = "redis,abortConnect=false";
    private const string AzureStorage = "DefaultEndpointsProtocol=https;AccountName=acme;AccountKey=c3ludGhldGljK2tleS9mb3IrdGVzdHM9PQ==;EndpointSuffix=core.windows.net";
    private const string FolderStorage = "provider=folder;path=/app/storage";

    private static readonly IReadOnlyDictionary<string, HostingSetup> _setups = new Dictionary<string, HostingSetup>
    {
        ["Helm chart with Redis and Azure Storage"] = new()
        {
            Environment = new Dictionary<string, string>
            {
                ["EX_AppMode"] = "Production",
                ["EX_AppScope"] = "prod",
                ["EX_ConnectionStrings__Redis"] = RedisWithPassword,
                ["EX_ConnectionStrings__Cache"] = "provider=redis;",
                ["EX_ConnectionStrings__MessageBus"] = "provider=redis;",
                ["EX_ConnectionStrings__Queue"] = $"provider=azurestorage;{AzureStorage}",
                ["EX_ConnectionStrings__Storage"] = $"provider=azurestorage;{AzureStorage}"
            },
            Cache = new("redis", RedisWithPassword),
            MessageBus = new("redis", RedisWithPassword),
            Queue = new("azurestorage", AzureStorage),
            Storage = new("azurestorage", AzureStorage)
        },
        ["Helm chart defaults"] = new()
        {
            Environment = new Dictionary<string, string>
            {
                ["EX_AppMode"] = "Production",
                ["EX_ConnectionStrings__Redis"] = "exceptionless-redis,abortConnect=false",
                ["EX_ConnectionStrings__Cache"] = "provider=redis;",
                ["EX_ConnectionStrings__MessageBus"] = "provider=redis;",
                ["EX_ConnectionStrings__Queue"] = "provider=redis;",
                ["EX_ConnectionStrings__Storage"] = FolderStorage
            },
            Cache = new("redis", "exceptionless-redis,abortConnect=false"),
            MessageBus = new("redis", "exceptionless-redis,abortConnect=false"),
            Queue = new("redis", "exceptionless-redis,abortConnect=false"),
            Storage = new("folder", "path=/app/storage")
        },
        ["Sample Docker Compose file"] = new()
        {
            Environment = new Dictionary<string, string>
            {
                ["EX_AppMode"] = "Production",
                ["EX_ConnectionStrings__Redis"] = RedisWithoutPort,
                ["EX_ConnectionStrings__Cache"] = "provider=redis",
                ["EX_ConnectionStrings__MessageBus"] = "provider=redis",
                ["EX_ConnectionStrings__Queue"] = "provider=redis",
                ["EX_ConnectionStrings__Storage"] = FolderStorage
            },
            Cache = new("redis", RedisWithoutPort),
            MessageBus = new("redis", RedisWithoutPort),
            Queue = new("redis", RedisWithoutPort),
            Storage = new("folder", "path=/app/storage")
        },
        ["Docker guide with only Redis"] = new()
        {
            Environment = new Dictionary<string, string>
            {
                ["EX_AppMode"] = "Production",
                ["EX_ConnectionStrings__Redis"] = RedisWithoutPort,
                ["EX_ConnectionStrings__Storage"] = FolderStorage
            },
            Cache = new("redis", RedisWithoutPort),
            MessageBus = new("redis", RedisWithoutPort),
            Queue = new("redis", RedisWithoutPort),
            Storage = new("folder", "path=/app/storage")
        },
        ["All-in-one image"] = new()
        {
            Environment = new Dictionary<string, string>
            {
                ["EX_RunJobsInProcess"] = "true",
                ["EX_ConnectionStrings__Storage"] = FolderStorage
            },
            Cache = new(null, null),
            MessageBus = new(null, null),
            Queue = new(null, null),
            Storage = new("folder", "path=/app/storage")
        },
        ["Redis over TLS with named Azure Storage"] = new()
        {
            Environment = new Dictionary<string, string>
            {
                ["EX_ConnectionStrings__Redis"] = $"redis.example.test:6380,password={RedisPassword},ssl=True,abortConnect=False",
                ["EX_ConnectionStrings__AzureQueues"] = AzureStorage,
                ["EX_ConnectionStrings__AzureStorage"] = AzureStorage
            },
            Cache = new("redis", $"redis.example.test:6380,password={RedisPassword},ssl=True,abortConnect=False"),
            MessageBus = new("redis", $"redis.example.test:6380,password={RedisPassword},ssl=True,abortConnect=False"),
            Queue = new("azurestorage", AzureStorage),
            Storage = new("azurestorage", AzureStorage)
        },
        ["Several Redis endpoints"] = new()
        {
            Environment = new Dictionary<string, string>
            {
                ["EX_ConnectionStrings__Redis"] = $"redis-0:6379,redis-1:6379,redis-2:6379,password={RedisPassword},abortConnect=false",
                ["EX_ConnectionStrings__Cache"] = "provider=redis",
                ["EX_ConnectionStrings__MessageBus"] = "provider=redis",
                ["EX_ConnectionStrings__Queue"] = "provider=redis",
                ["EX_ConnectionStrings__Storage"] = FolderStorage
            },
            Cache = new("redis", $"redis-0:6379,redis-1:6379,redis-2:6379,password={RedisPassword},abortConnect=false"),
            MessageBus = new("redis", $"redis-0:6379,redis-1:6379,redis-2:6379,password={RedisPassword},abortConnect=false"),
            Queue = new("redis", $"redis-0:6379,redis-1:6379,redis-2:6379,password={RedisPassword},abortConnect=false"),
            Storage = new("folder", "path=/app/storage")
        },
        ["RabbitMQ message bus"] = new()
        {
            Environment = new Dictionary<string, string>
            {
                ["EX_ConnectionStrings__Redis"] = RedisWithoutPort,
                ["EX_ConnectionStrings__MessageBus"] = "provider=rabbitmq",
                ["EX_ConnectionStrings__RabbitMQ"] = "amqp://acme:p%40ss@rabbitmq:5672/exceptionless?heartbeat=30",
                ["EX_ConnectionStrings__Storage"] = FolderStorage
            },
            Cache = new("redis", RedisWithoutPort),
            MessageBus = new("rabbitmq", "amqp://acme:p%40ss@rabbitmq:5672/exceptionless?heartbeat=30"),
            Queue = new("redis", RedisWithoutPort),
            Storage = new("folder", "path=/app/storage")
        },
        ["Amazon SQS and S3"] = new()
        {
            Environment = new Dictionary<string, string>
            {
                ["EX_ConnectionStrings__Redis"] = RedisWithoutPort,
                ["EX_ConnectionStrings__Queue"] = "provider=sqs;accesskey=acme;secretkey=aB3+dE6/gH9;region=us-west-2",
                ["EX_ConnectionStrings__Storage"] = "provider=s3;bucket=acme-events;accesskey=acme;secretkey=aB3+dE6/gH9;region=us-west-2"
            },
            Cache = new("redis", RedisWithoutPort),
            MessageBus = new("redis", RedisWithoutPort),
            Queue = new("sqs", "accesskey=acme;secretkey=aB3+dE6/gH9;region=us-west-2"),
            Storage = new("s3", "bucket=acme-events;accesskey=acme;secretkey=aB3+dE6/gH9;region=us-west-2")
        }
    };

    public static TheoryData<string> SetupNames => [.. _setups.Keys];

    [Theory]
    [MemberData(nameof(SetupNames))]
    public void ReadFromConfiguration_HostingSetup_ResolvesEveryConnection(string setupName)
    {
        // Arrange
        var setup = _setups[setupName];
        var configuration = CreateConfiguration(setup.Environment);

        // Act
        var options = AppOptions.ReadFromConfiguration(configuration);

        // Assert
        Assert.Equal("prod", options.AppScope);
        Assert.Equal(setup.Cache, new Connection(options.CacheOptions.Provider, options.CacheOptions.ConnectionString));
        Assert.Equal(setup.MessageBus, new Connection(options.MessageBusOptions.Provider, options.MessageBusOptions.ConnectionString));
        Assert.Equal(setup.Queue, new Connection(options.QueueOptions.Provider, options.QueueOptions.ConnectionString));
        Assert.Equal(setup.Storage, new Connection(options.StorageOptions.Provider, options.StorageOptions.ConnectionString));
    }

    [Fact]
    public void ReadFromConfiguration_HelmChartWithRedisPassword_DriverReadsExactPassword()
    {
        // Arrange
        var configuration = CreateConfiguration(_setups["Helm chart with Redis and Azure Storage"].Environment);

        // Act
        var options = AppOptions.ReadFromConfiguration(configuration);
        var cache = ConfigurationOptions.Parse(options.CacheOptions.ConnectionString!);
        var messageBus = ConfigurationOptions.Parse(options.MessageBusOptions.ConnectionString!);

        // Assert
        Assert.All([cache, messageBus], redis =>
        {
            Assert.Equal(RedisPassword, redis.Password);
            Assert.Equal(new DnsEndPoint("redis.example.test", 6379), Assert.Single(redis.EndPoints));
            Assert.False(redis.AbortOnConnectFail);
            Assert.False(redis.Ssl);
        });
    }

    [Theory]
    [InlineData("Helm chart with Redis and Azure Storage", typeof(ScopedCacheClient), typeof(RedisMessageBus), typeof(AzureStorageQueue<EventPost>), null)]
    [InlineData("Sample Docker Compose file", typeof(ScopedCacheClient), typeof(RedisMessageBus), typeof(RedisQueue<EventPost>), typeof(ScopedFileStorage))]
    [InlineData("All-in-one image", typeof(InMemoryCacheClient), typeof(InMemoryMessageBus), typeof(InMemoryQueue<EventPost>), typeof(ScopedFileStorage))]
    [InlineData("RabbitMQ message bus", typeof(ScopedCacheClient), typeof(RabbitMQMessageBus), typeof(RedisQueue<EventPost>), typeof(ScopedFileStorage))]
    public void RegisterServices_HostingSetup_ResolvesProviders(string setupName, Type cacheType, Type messageBusType, Type queueType, Type? storageType)
    {
        // Arrange
        using var provider = CreateServiceProvider(_setups[setupName].Environment);

        // Act
        var cache = provider.GetRequiredService<ICacheClient>();
        var messageBus = provider.GetRequiredService<IMessageBus>();
        var queue = provider.GetRequiredService<IQueue<EventPost>>();
        // Azure Storage connects to the server when it is created.
        var storage = storageType is null ? null : provider.GetRequiredService<IFileStorage>();

        // Assert
        Assert.IsType(cacheType, cache);
        Assert.IsType(messageBusType, messageBus);
        Assert.IsType(queueType, queue);
        Assert.Equal(storageType, storage?.GetType());
    }

    private ServiceProvider CreateServiceProvider(IReadOnlyDictionary<string, string> environment)
    {
        var offline = environment.ToDictionary(v => v.Key, v => v.Value.Replace(RedisHost, OfflineRedis).Replace(RedisWithoutPort, $"{OfflineRedis},abortConnect=false")
            .Replace("/app/storage", Path.Combine(AppContext.BaseDirectory, "storage")));
        var configuration = CreateConfiguration(offline);
        var options = AppOptions.ReadFromConfiguration(configuration);

        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(Log);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddSingleton<IConfiguration>(configuration);
        services.AddAppOptions(options);
        Core.Bootstrapper.RegisterServices(services, options);
        Insulation.Bootstrapper.RegisterServices(services, options, runMaintenanceTasks: false);
        return services.BuildServiceProvider();
    }

    private static IConfiguration CreateConfiguration(IReadOnlyDictionary<string, string> environment)
    {
        // The configuration loads the environment of this machine first. Loading again replaces it.
        var provider = new CustomEnvironmentVariablesConfigurationProvider();
        var configuration = new ConfigurationRoot([provider]);
        provider.Load(new Dictionary<string, string>(environment)
        {
            ["EX_BaseURL"] = "http://localhost:7110",
            ["EX_ConnectionStrings__Elasticsearch"] = "server=http://elasticsearch:9200"
        });
        return configuration;
    }

    private sealed record Connection(string? Provider, string? ConnectionString);

    private sealed record HostingSetup
    {
        public required IReadOnlyDictionary<string, string> Environment { get; init; }
        public required Connection Cache { get; init; }
        public required Connection MessageBus { get; init; }
        public required Connection Queue { get; init; }
        public required Connection Storage { get; init; }
    }
}
