using Exceptionless.Core;
using Foundatio.Xunit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Xunit;

namespace Exceptionless.Tests.Configuration;

public class ConnectionStringTests(ITestOutputHelper output) : TestWithLoggingBase(output)
{
    private const string Redis = "localhost:6379,ssl=true,password=a=b";
    private const string RabbitMQ = "amqps://user:p%40ss@localhost:5671/my%2Fvhost?heartbeat=10";

    // service, its connection string, shared name, shared connection string, expected provider, expected connection string
    public static TheoryData<string, string?, string?, string?, string?, string?> ValidConnectionStrings => new()
    {
        { "Cache", "", "Redis", Redis, "", null },
        { "Cache", "provider=redis", "Redis", "localhost:6379", "redis", "localhost:6379" },
        { "Cache", "provider=redis", "Redis", $"{Redis};", "redis", Redis },
        { "Cache", "provider=redis", "Redis", "localhost:6379,password=a;b@c%d=e", "redis", "localhost:6379,password=a;b@c%d=e" },
        { "Cache", "provider=redis", "Redis", "localhost:6379,password=\"a;b\"", "redis", "localhost:6379,password=a;b" },
        { "Cache", "provider=redis", "Redis", "localhost:6379,password=a\"b", "redis", "localhost:6379,password=a\"b" },
        { "Cache", "provider=redis", "Redis", "localhost:6379,password=a;server=b", "redis", "localhost:6379,password=a;server=b" },
        { "Cache", "provider=redis", "Redis", "localhost:6379,password==a,ssl=true", "redis", "localhost:6379,password==a,ssl=true" },
        { "Cache", "provider=redis", "MessageBus", $"provider=redis;{Redis}", "redis", null },
        { "Cache", "provider=redis;", "Redis", Redis, "redis", Redis },
        { "Cache", "provider=Redis", "Redis", Redis, "redis", Redis },
        { "Cache", "provider=redis;server=ignored:6380", "Redis", Redis, "redis", Redis },
        { "Cache", $"provider=redis;server=\"{Redis}\"", null, null, "redis", Redis },
        { "Cache", "provider=redis;server=localhost:6379,password=a;b,ssl=true", null, null, "redis", "localhost:6379,password=a;b,ssl=true" },
        { "Cache", $"provider=redis;{Redis}", null, null, "redis", Redis },
        { "Cache", $"provider=redis;{Redis}", "Redis", "other:6379", "redis", Redis },
        { "Cache", "provider=redis;localhost:6379,password=a", "Redis", "localhost:6379,password=b,ssl=true", "redis", "localhost:6379,password=b,ssl=true" },
        { "Cache", "provider=redis;localhost:6379,password=a", "Redis", "other:6379,password=b", "redis", "localhost:6379,password=a;other:6379,password=b" },
        { "Cache", "provider=redis;localhost:6379,password=a", "Redis", "localhost:6379,password=b;c", "redis", "localhost:6379,password=a;server=localhost:6379,password=b;c" },
        { "Cache", "provider=redis;localhost:6379,password=a;server=b", null, null, "redis", "localhost:6379,password=a;server=b" },
        { "Cache", $"{Redis};provider=redis", null, null, "redis", Redis },
        { "MessageBus", "provider=redis", "Redis", Redis, "redis", Redis },
        { "MessageBus", "provider=rabbitmq", "RabbitMQ", RabbitMQ, "rabbitmq", RabbitMQ },
        { "MessageBus", "provider=rabbitmq", "RabbitMQ", "amqp://localhost", "rabbitmq", "amqp://localhost" },
        { "MessageBus", "provider=rabbitmq", "RabbitMQ", "amqp://user:YWI==@localhost?heartbeat=10", "rabbitmq", "amqp://user:YWI==@localhost?heartbeat=10" },
        { "MessageBus", "provider=RabbitMQ", "RabbitMQ", RabbitMQ, "rabbitmq", RabbitMQ },
        { "MessageBus", $"provider=rabbitmq;server={RabbitMQ}", null, null, "rabbitmq", RabbitMQ },
        { "MessageBus", $"provider=rabbitmq;{RabbitMQ}", null, null, "rabbitmq", RabbitMQ },
        { "Queue", null, "Redis", "localhost:6379", "redis", "localhost:6379" },
        { "Queue", "provider=Redis", "Redis", Redis, "redis", Redis },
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

    [Fact]
    public void RegisterServices_OnlyQueueUsesRedis_RegistersConnection()
    {
        // Arrange
        var options = AppOptions.ReadFromConfiguration(CreateConfiguration("Queue", $"provider=redis;{Redis}", null, null));
        var services = new ServiceCollection();

        // Act
        Insulation.Bootstrapper.RegisterServices(services, options, runMaintenanceTasks: false);

        // Assert
        Assert.Contains(services, s => s.ServiceType == typeof(IConnectionMultiplexer));
    }

    [Theory]
    [InlineData("Cache", "provider=redis;server=rediss://user:hunter2@localhost:6380", null, null)]
    [InlineData("Cache", "provider=redis;server=localhost:6379;password=hunter2", null, null)]
    [InlineData("MessageBus", "provider=redis", "Redis", "redis://user:hunter2@localhost:6379?ssl=true")]
    [InlineData("MessageBus", "provider=redis;password=hunter2", null, null)]
    [InlineData("Queue", "provider=redis;password=hunter2", null, null)]
    [InlineData("MessageBus", "provider=rabbitmq", "RabbitMQ", "user:hunter2@localhost:5672")]
    [InlineData("MessageBus", "provider=rabbitmq", "RabbitMQ", "amqp://user:20#hunter2@localhost:5672")]
    [InlineData("MessageBus", "provider=rabbitmq", null, null)]
    public void RegisterServices_MalformedConnectionString_NamesSettingWithoutCredentials(
        string service, string value, string? sharedName, string? sharedValue)
    {
        // Arrange
        var configuration = CreateConfiguration(service, value, sharedName, sharedValue);

        // Act
        var exception = Record.Exception(() =>
        {
            var options = AppOptions.ReadFromConfiguration(configuration);
            Insulation.Bootstrapper.RegisterServices(new ServiceCollection(), options, runMaintenanceTasks: false);
        });

        // Assert
        Assert.IsType<ArgumentException>(exception);
        Assert.Contains($"ConnectionStrings:{service} ", exception.Message);
        Assert.DoesNotContain("hunter2", exception.ToString());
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
