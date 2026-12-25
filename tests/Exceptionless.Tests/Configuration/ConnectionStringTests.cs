using Exceptionless.Core;
using Foundatio.Xunit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Exceptionless.Tests.Configuration;

public class ConnectionStringTests(ITestOutputHelper output) : TestWithLoggingBase(output)
{
    private const string Redis = "localhost:6379,ssl=true,password=a=b";
    private const string RabbitMQ = "amqps://user:p%40ss@localhost:5671/my%2Fvhost?heartbeat=10";
    private const string RabbitMQWithoutQuery = "amqp://user:p%40ss@localhost:5672/my%2Fvhost";

    // service, its connection string, shared name, shared connection string, expected provider, expected connection string
    public static TheoryData<string, string?, string?, string?, string?, string?> ValidConnectionStrings()
    {
        var data = new TheoryData<string, string?, string?, string?, string?, string?>
        {
            { "MessageBus", "provider=rabbitmq", "RabbitMQ", RabbitMQ, "rabbitmq", RabbitMQ },
            { "MessageBus", "provider=rabbitmq", "RabbitMQ", RabbitMQWithoutQuery, "rabbitmq", RabbitMQWithoutQuery },
            { "MessageBus", $"provider=rabbitmq;{RabbitMQ}", null, null, "rabbitmq", RabbitMQ },
            { "MessageBus", $"provider=rabbitmq;{RabbitMQWithoutQuery};", null, null, "rabbitmq", RabbitMQWithoutQuery },
            { "MessageBus", $"provider=rabbitmq;server={RabbitMQ}", null, null, "rabbitmq", RabbitMQ },
            { "MessageBus", "provider=rabbitmq", "RabbitMQ", "amqp://user:YWI==@localhost?heartbeat=10", "rabbitmq", "amqp://user:YWI==@localhost?heartbeat=10" },
            { "MessageBus", "provider=redis", "Redis", $"{Redis};", "redis", Redis },
            { "MessageBus", "provider=redis", "Redis", "localhost:6379,password=\"a;b\"", "redis", "localhost:6379,password=a;b" },
            { "MessageBus", "provider=redis", "Redis", "localhost:6379,password=a\"b", "redis", "localhost:6379,password=a\"b" },
            { "Cache", "", "Redis", Redis, "", null },
            { "Cache", "provider=redis", "MessageBus", $"provider=redis;{Redis}", "redis", null },
            { "Queue", "provider=sqs;region=us-east-1", "sqs", "accesskey=a;secretkey=b", "sqs", "region=us-east-1;accesskey=a;secretkey=b" },
            { "Queue", null, "AzureQueues", "AccountName=a;AccountKey=b==", "azurestorage", "AccountName=a;AccountKey=b==" },
            { "Storage", "provider=folder;path=/app/storage", null, null, "folder", "path=/app/storage" },
            { "Storage", "provider=s3;bucket=files", "s3", "region=us-east-1", "s3", "bucket=files;region=us-east-1" },
            { "Storage", null, "AzureStorage", "AccountName=a;AccountKey=b==", "azurestorage", "AccountName=a;AccountKey=b==" }
        };

        foreach (string service in (string[])["Cache", "MessageBus", "Queue"])
        {
            data.Add(service, null, "Redis", Redis, "redis", Redis);
            data.Add(service, null, "Redis", "localhost:6379", "redis", "localhost:6379");
            data.Add(service, "provider=redis;", "Redis", Redis, "redis", Redis);
            data.Add(service, "provider=redis", "Redis", "localhost:6379", "redis", "localhost:6379");
            data.Add(service, $"provider=redis;server=\"{Redis}\"", "Redis", "ignored:6379,password=b", "redis", Redis);
            data.Add(service, $"provider=redis;{Redis}", "Redis", "ignored:6379,password=b", "redis", Redis);
            data.Add(service, "provider=redis;localhost:6379", "Redis", "ignored:6379,password=b", "redis", "localhost:6379");
        }

        return data;
    }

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
            "Queue" => (options.QueueOptions.Provider, options.QueueOptions.ConnectionString),
            _ => (options.StorageOptions.Provider, options.StorageOptions.ConnectionString)
        };
        Assert.Equal(expectedProvider, provider);
        Assert.Equal(expectedConnectionString, connectionString);
    }

    [Theory]
    [InlineData("Cache", "provider=redis;server=rediss://user:hunter2@localhost:6380", null, null)]
    [InlineData("Cache", "provider=redis;server=localhost:6379;password=hunter2", null, null)]
    [InlineData("MessageBus", "provider=redis", "Redis", "redis://user:hunter2@localhost:6379?ssl=true")]
    [InlineData("MessageBus", "provider=redis;password=hunter2", null, null)]
    [InlineData("MessageBus", "provider=rabbitmq", "RabbitMQ", "user:hunter2@localhost:5672")]
    [InlineData("MessageBus", "provider=rabbitmq;https://user:hunter2@localhost", null, null)]
    [InlineData("MessageBus", "provider=rabbitmq", null, null)]
    [InlineData("Queue", "provider=sqs;hunter2", null, null)]
    [InlineData("Storage", "provider=s3;hunter2", null, null)]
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
