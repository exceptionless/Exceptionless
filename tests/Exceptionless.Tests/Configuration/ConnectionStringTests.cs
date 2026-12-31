using System.Net;
using Exceptionless.Core;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Queues.Models;
using Exceptionless.Core.Utility;
using Exceptionless.Insulation.Redis;
using Foundatio.Caching;
using Foundatio.Jobs;
using Foundatio.Messaging;
using Foundatio.Queues;
using Foundatio.Xunit;
using StackExchange.Redis;
using Xunit;

namespace Exceptionless.Tests.Configuration;

public class ConnectionStringTests(ITestOutputHelper output) : TestWithLoggingBase(output)
{
    private const string Redis = "localhost:6379,ssl=true,password=a=b";
    // Nothing listens on this port, so the client is created without a server.
    private const string OfflineRedis = "localhost:1,abortConnect=false,connectTimeout=1";
    private const string RabbitMQ = "amqps://user:p%40ss@localhost:5671/my%2Fvhost?heartbeat=10";

    // service, its connection string, shared name, shared connection string, expected provider, expected connection string
    public static TheoryData<string, string?, string?, string?, string?, string?> ValidConnectionStrings => new()
    {
        { "Cache", null, null, null, null, null },
        { "Cache", null, "Redis", Redis, "redis", Redis },
        { "Cache", "", "Redis", Redis, "", null },
        { "Cache", "provider=redis", "Redis", $"{Redis};", "redis", Redis },
        { "Cache", "provider=redis", "Redis", "localhost:6379,password=a;b@c%d=e", "redis", "localhost:6379,password=a;b@c%d=e" },
        { "Cache", "provider=redis", "Redis", "localhost:6379,password=\"a;b\"", "redis", "localhost:6379,password=a;b" },
        { "Cache", "provider=redis", "Redis", "localhost:6379,password=a;server=b", "redis", "localhost:6379,password=a;server=b" },
        { "Cache", "provider=redis", "Redis", "localhost:6379,password==a,ssl=true", "redis", "localhost:6379,password=a,ssl=true" },
        { "Cache", "provider=redis;", "Redis", Redis, "redis", Redis },
        { "Cache", "provider=Redis", "Redis", Redis, "Redis", Redis },
        { "Cache", $"provider=redis;{Redis}", null, null, "redis", Redis },
        { "Cache", $"provider=redis;server=\"{Redis}\"", null, null, "redis", Redis },
        { "Cache", "provider=redis;localhost:6379,password=a", "Redis", "localhost:6379,password=b,ssl=true", "redis", "localhost:6379,password=b,ssl=true" },
        { "Cache", "provider=redis;localhost:6379,password=a", "Redis", "other:6379,password=b", "redis", "localhost:6379,password=a;other:6379,password=b" },
        { "Cache", "provider=redis;localhost:6379,password=a;server=b", null, null, "redis", "localhost:6379,password=a;server=b" },
        { "Cache", $"{Redis};provider=redis", null, null, "redis", Redis },
        { "MessageBus", null, null, null, null, null },
        { "MessageBus", null, "Redis", Redis, "redis", Redis },
        { "MessageBus", "", "Redis", Redis, "", null },
        { "MessageBus", "provider=redis", "Redis", Redis, "redis", Redis },
        { "MessageBus", $"provider=redis;server=\"{Redis}\"", null, null, "redis", Redis },
        { "MessageBus", "provider=rabbitmq", "RabbitMQ", "amqps://user:p%40ss@localhost:5671/my%2Fvhost", "rabbitmq", "amqps://user:p%40ss@localhost:5671/my%2Fvhost" },
        { "MessageBus", $"provider=rabbitmq;server={RabbitMQ}", null, null, "rabbitmq", RabbitMQ },
        { "MessageBus", "provider=rabbitmq", "RabbitMQ", RabbitMQ, "rabbitmq", RabbitMQ },
        { "MessageBus", "provider=rabbitmq", "RabbitMQ", "amqp://localhost?heartbeat=10#fragment", "rabbitmq", "amqp://localhost?heartbeat=10#fragment" },
        { "MessageBus", $"provider=rabbitmq;{RabbitMQ}", null, null, "rabbitmq", RabbitMQ },
        { "MessageBus", "provider=rabbitmq", "RabbitMQ", "amqp://user:p==ss@localhost?heartbeat=10", "rabbitmq", "amqp://user:p=ss@localhost?heartbeat=10" },
        { "Queue", null, null, null, null, null },
        { "Queue", null, "Redis", Redis, "redis", Redis },
        { "Queue", "provider=redis", "Redis", Redis, "redis", Redis },
        { "Queue", "provider=sqs;region=us-east-1", "sqs", "accesskey=a;secretkey=b", "sqs", "region=us-east-1;accesskey=a;secretkey=b" },
        { "Queue", null, "AzureQueues", "AccountName=a;AccountKey=b==", "azurestorage", "AccountName=a;AccountKey=b==" }
    };

    [Theory]
    [MemberData(nameof(ValidConnectionStrings))]
    public void RegisterServices_ValidConnectionString_ResolvesProviderAndConnectionString(
        string service, string? value, string? sharedName, string? sharedValue, string? expectedProvider, string? expectedConnectionString)
    {
        // Arrange
        var configuration = CreateConfiguration(service, value, sharedName, sharedValue);

        // Act
        var options = AppOptions.ReadFromConfiguration(configuration);
        Insulation.Bootstrapper.RegisterServices(new ServiceCollection(), options, runMaintenanceTasks: false);

        // Assert
        var (provider, connectionString) = service switch
        {
            "Cache" => (options.CacheOptions.Provider, options.CacheOptions.ConnectionString),
            "MessageBus" => (options.MessageBusOptions.Provider, options.MessageBusOptions.ConnectionString),
            _ => (options.QueueOptions.Provider, options.QueueOptions.ConnectionString)
        };
        Assert.Equal(expectedProvider, provider);
        Assert.Equal(expectedConnectionString, connectionString);
    }

    [Theory]
    [InlineData("tenant", typeof(ScopedCacheClient))]
    [InlineData("", typeof(RedisCacheClient))]
    public void RegisterServices_RedisCacheAndMessageBus_ResolvesRedisServices(string scope, Type expectedCacheType)
    {
        // Arrange
        using var provider = CreateServiceProvider(new()
        {
            ["AppScope"] = scope,
            ["ConnectionStrings:Cache"] = "provider=redis",
            ["ConnectionStrings:MessageBus"] = "provider=redis",
            ["ConnectionStrings:Redis"] = OfflineRedis
        });

        // Act
        var cache = provider.GetRequiredService<ICacheClient>();
        var messageBus = provider.GetRequiredService<IMessageBus>();
        var connectionMapping = provider.GetRequiredService<IConnectionMapping>();

        // Assert
        Assert.IsType(expectedCacheType, cache);
        Assert.IsType<RedisMessageBus>(messageBus);
        Assert.IsType<RedisConnectionMapping>(connectionMapping);
    }

    [Fact]
    public void RegisterServices_RedisCacheWithoutMessageBus_ResolvesConnection()
    {
        // Arrange
        using var provider = CreateServiceProvider(new()
        {
            ["ConnectionStrings:Cache"] = $"provider=redis;{OfflineRedis}"
        });

        // Act
        var connection = provider.GetRequiredService<IConnectionMultiplexer>();

        // Assert
        Assert.Equal(new DnsEndPoint("localhost", 1), Assert.Single(connection.GetEndPoints()));
    }

    [Fact]
    public void RegisterServices_RedisServerInEverySetting_ResolvesConnectionAndQueue()
    {
        // Arrange
        using var provider = CreateServiceProvider(new()
        {
            ["ConnectionStrings:Cache"] = $"provider=redis;server=\"{OfflineRedis}\"",
            ["ConnectionStrings:MessageBus"] = $"provider=redis;server=\"{OfflineRedis}\"",
            ["ConnectionStrings:Queue"] = $"provider=redis;server=\"{OfflineRedis}\""
        });

        // Act
        var connection = provider.GetRequiredService<IConnectionMultiplexer>();
        var queue = provider.GetRequiredService<IQueue<EventPost>>();

        // Assert
        Assert.Equal(new DnsEndPoint("localhost", 1), Assert.Single(connection.GetEndPoints()));
        Assert.IsType<RedisQueue<EventPost>>(queue);
    }

    [Fact]
    public void RegisterServices_RabbitMQMessageBus_ResolvesRabbitMQ()
    {
        // Arrange
        using var provider = CreateServiceProvider(new()
        {
            ["ConnectionStrings:MessageBus"] = $"provider=rabbitmq;{RabbitMQ}"
        });

        // Act
        var messageBus = provider.GetRequiredService<IMessageBus>();

        // Assert
        Assert.IsType<RabbitMQMessageBus>(messageBus);
    }

    [Theory]
    [InlineData("provider=redis", typeof(RedisQueue<>))]
    [InlineData("provider=azurestorage;UseDevelopmentStorage=true", typeof(AzureStorageQueue<>))]
    [InlineData("provider=sqs;region=us-east-1;accesskey=a;secretkey=b", typeof(SQSQueue<>))]
    public void RegisterServices_QueueProvider_ResolvesEveryQueue(string connectionString, Type expectedQueueType)
    {
        // Arrange
        using var provider = CreateServiceProvider(new()
        {
            ["ConnectionStrings:Cache"] = "provider=redis",
            ["ConnectionStrings:Queue"] = connectionString,
            ["ConnectionStrings:Redis"] = OfflineRedis
        });
        Type[] itemTypes = [typeof(EventPost), typeof(EventUserDescription), typeof(EventNotification), typeof(WebHookNotification), typeof(MailMessage), typeof(WorkItemData)];

        // Act
        var queues = itemTypes.Select(t => provider.GetRequiredService(typeof(IQueue<>).MakeGenericType(t))).ToList();

        // Assert
        Assert.Equal(itemTypes.Select(t => expectedQueueType.MakeGenericType(t)), queues.Select(q => q.GetType()));
    }

    private ServiceProvider CreateServiceProvider(Dictionary<string, string?> settings)
    {
        settings["BaseURL"] = "http://localhost";
        return CreateServiceProvider(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), Log);
    }

    internal static ServiceProvider CreateServiceProvider(IConfiguration configuration, ILoggerFactory loggerFactory)
    {
        var options = AppOptions.ReadFromConfiguration(configuration);

        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(loggerFactory);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddSingleton(configuration);
        services.AddAppOptions(options);
        Core.Bootstrapper.RegisterServices(services, options);
        Insulation.Bootstrapper.RegisterServices(services, options, runMaintenanceTasks: false);
        return services.BuildServiceProvider();
    }

    private static IConfiguration CreateConfiguration(string service, string? value, string? sharedName, string? sharedValue)
    {
        var settings = new Dictionary<string, string?> { ["BaseURL"] = "http://localhost" };
        if (value is not null)
            settings[$"ConnectionStrings:{service}"] = value;
        if (sharedName is not null)
            settings[$"ConnectionStrings:{sharedName}"] = sharedValue;

        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }
}
