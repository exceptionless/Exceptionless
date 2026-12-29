using System.Net;
using Amazon;
using Amazon.Runtime;
using Amazon.Runtime.Credentials;
using Exceptionless.Core;
using Exceptionless.Core.Configuration;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Geo;
using Exceptionless.Core.Jobs;
using Exceptionless.Core.Jobs.Elastic;
using Exceptionless.Core.Mail;
using Exceptionless.Core.Queues.Models;
using Exceptionless.Core.Utility;
using Exceptionless.Insulation.Geo;
using Exceptionless.Insulation.HealthChecks;
using Exceptionless.Insulation.Mail;
using Exceptionless.Insulation.Redis;
using Foundatio.Caching;
using Foundatio.Extensions.Hosting.Startup;
using Foundatio.Jobs;
using Foundatio.Messaging;
using Foundatio.Queues;
using Foundatio.Resilience;
using Foundatio.Serializer;
using Foundatio.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using Serilog.Sinks.Exceptionless;
using StackExchange.Redis;
using QueueOptions = Exceptionless.Core.Configuration.QueueOptions;

namespace Exceptionless.Insulation;

public class Bootstrapper
{
    public static void RegisterServices(IServiceCollection services, AppOptions appOptions, bool runMaintenanceTasks)
    {
        if (!String.IsNullOrEmpty(appOptions.ExceptionlessApiKey) && !String.IsNullOrEmpty(appOptions.ExceptionlessServerUrl))
        {
            var client = ExceptionlessClient.Default;
            client.Configuration.ServerUrl = appOptions.ExceptionlessServerUrl;
            client.Configuration.ApiKey = appOptions.ExceptionlessApiKey;

            client.Configuration.SetDefaultMinLogLevel(Logging.LogLevel.Warn);
            client.Configuration.UseLogger(new SelfLogLogger());

            if (!String.IsNullOrEmpty(appOptions.Version))
                client.Configuration.SetVersion(appOptions.Version);

            if (String.IsNullOrEmpty(appOptions.InternalProjectId))
                client.Configuration.Enabled = false;

            client.Configuration.UseInMemoryStorage();
            client.Configuration.UseReferenceIds();

            services.ReplaceSingleton<ICoreLastReferenceIdManager, ExceptionlessClientCoreLastReferenceIdManager>();
            services.AddSingleton<ExceptionlessClient>(client);
        }

        if (!String.IsNullOrEmpty(appOptions.GoogleGeocodingApiKey))
            services.ReplaceSingleton<IGeocodeService>(s => new GoogleGeocodeService(appOptions.GoogleGeocodingApiKey));

        if (!String.IsNullOrEmpty(appOptions.MaxMindGeoIpKey))
            services.ReplaceSingleton<IGeoIpService, MaxMindGeoIpService>();

        ValidateConnectionStrings(appOptions.CacheOptions, appOptions.MessageBusOptions, appOptions.QueueOptions);
        RegisterCache(services, appOptions.CacheOptions);
        RegisterMessageBus(services, appOptions.MessageBusOptions);
        RegisterQueue(services, appOptions.QueueOptions, runMaintenanceTasks);
        RegisterStorage(services, appOptions.StorageOptions);

        RegisterHealthChecks(services);

        if (!String.IsNullOrEmpty(appOptions.EmailOptions.SmtpHost))
            services.ReplaceSingleton<IMailSender, MailKitMailSender>();
    }

    private static IHealthChecksBuilder RegisterHealthChecks(IServiceCollection services)
    {
        services.AddStartupActionToWaitForHealthChecks("Critical");

        return services.AddHealthChecks()
            .AddCheckForStartupActions("Critical")

            .AddAutoNamedCheck<ElasticsearchHealthCheck>("Critical")
            .AddAutoNamedCheck<CacheHealthCheck>("Critical")
            //.AddAutoNamedCheck<StorageHealthCheck>("EventPosts", "AllJobs")

            .AddAutoNamedCheck<QueueHealthCheck<EventPost>>("EventPosts", "AllJobs")
            .AddAutoNamedCheck<QueueHealthCheck<EventUserDescription>>("EventUserDescriptions", "AllJobs")
            .AddAutoNamedCheck<QueueHealthCheck<EventNotification>>("EventNotifications", "AllJobs")
            .AddAutoNamedCheck<QueueHealthCheck<WebHookNotification>>("WebHooks", "AllJobs")
            .AddAutoNamedCheck<QueueHealthCheck<MailMessage>>("AllJobs")
            .AddAutoNamedCheck<QueueHealthCheck<WorkItemData>>("WorkItem", "AllJobs")

            .AddAutoNamedCheck<CloseInactiveSessionsJob>("AllJobs")
            .AddAutoNamedCheck<DailySummaryJob>("AllJobs")
            .AddAutoNamedCheck<DownloadGeoIPDatabaseJob>("AllJobs")
            .AddAutoNamedCheck<MaintainIndexesJob>("AllJobs")
            .AddAutoNamedCheck<CleanupDataJob>("AllJobs")
            .AddAutoNamedCheck<StackStatusJob>("AllJobs")
            .AddAutoNamedCheck<StackEventCountJob>("AllJobs");
    }

    private static void RegisterCache(IServiceCollection container, CacheOptions options)
    {
        if (String.Equals(options.Provider, "redis"))
        {
            container.ReplaceSingleton(s => GetRedisConnection(options.ConnectionString!, s.GetRequiredService<ILoggerFactory>()));

            if (!String.IsNullOrEmpty(options.Scope))
                container.ReplaceSingleton<ICacheClient>(s => new ScopedCacheClient(CreateRedisCacheClient(s), options.Scope));
            else
                container.ReplaceSingleton<ICacheClient>(CreateRedisCacheClient);

            container.ReplaceSingleton<IConnectionMapping, RedisConnectionMapping>();
        }
    }

    private static void RegisterMessageBus(IServiceCollection container, MessageBusOptions options)
    {
        if (String.Equals(options.Provider, "redis"))
        {
            container.ReplaceSingleton(s => GetRedisConnection(options.ConnectionString!, s.GetRequiredService<ILoggerFactory>()));

            container.ReplaceSingleton<IMessageBus>(s => new RedisMessageBus(new RedisMessageBusOptions
            {
                Subscriber = s.GetRequiredService<IConnectionMultiplexer>().GetSubscriber(),
                Topic = options.Topic,
                Serializer = s.GetRequiredService<ISerializer>(),
                TimeProvider = s.GetRequiredService<TimeProvider>(),
                ResiliencePolicyProvider = s.GetRequiredService<IResiliencePolicyProvider>(),
                LoggerFactory = s.GetRequiredService<ILoggerFactory>()
            }));
        }
        else if (String.Equals(options.Provider, "rabbitmq"))
        {
            container.ReplaceSingleton<IMessageBus>(s => new RabbitMQMessageBus(new RabbitMQMessageBusOptions
            {
                ConnectionString = options.ConnectionString,
                Topic = options.Topic,
                Serializer = s.GetRequiredService<ISerializer>(),
                TimeProvider = s.GetRequiredService<TimeProvider>(),
                ResiliencePolicyProvider = s.GetRequiredService<IResiliencePolicyProvider>(),
                LoggerFactory = s.GetRequiredService<ILoggerFactory>()
            }));
        }
    }

    private static IConnectionMultiplexer GetRedisConnection(string connectionString, ILoggerFactory loggerFactory)
    {
        return ConnectionMultiplexer.Connect(connectionString, o => o.LoggerFactory = loggerFactory);
    }

    // Driver errors can repeat the credentials, so these checks run first and replace them.
    private static void ValidateConnectionStrings(CacheOptions cache, MessageBusOptions messageBus, QueueOptions queue)
    {
        if (String.Equals(messageBus.Provider, "rabbitmq", StringComparison.Ordinal))
            ValidateRabbitMQConnectionString(messageBus.ConnectionString);

        // Every service shares one Redis connection: the message bus's, or else the cache's, or else the queue's.
        if (String.Equals(messageBus.Provider, "redis", StringComparison.Ordinal))
            ValidateRedisConnectionString("MessageBus", messageBus.ConnectionString);
        else if (String.Equals(cache.Provider, "redis", StringComparison.Ordinal))
            ValidateRedisConnectionString("Cache", cache.ConnectionString);
        else if (String.Equals(queue.Provider, "redis", StringComparison.Ordinal))
            ValidateRedisConnectionString("Queue", queue.ConnectionString);
    }

    private static void ValidateRabbitMQConnectionString(string? connectionString)
    {
        try
        {
            var uri = new Uri(connectionString!);
            // Setting the factory's Uri parses it, and throws when the driver can't use it.
            _ = new ConnectionFactory { Uri = uri };

            // The driver ignores a fragment, but an unescaped "#" in the password starts one that holds the "@" and the real host.
            if (!uri.Fragment.Contains('@'))
                return;
        }
        catch (Exception) { }

        throw new ArgumentException("ConnectionStrings:MessageBus needs a RabbitMQ URI such as amqp://user:password@host:5672/vhost, with special characters percent-encoded. Set it in ConnectionStrings:RabbitMQ, or as server=\"...\" in ConnectionStrings:MessageBus.");
    }

    private static void ValidateRedisConnectionString(string name, string? connectionString)
    {
        try
        {
            // The driver doesn't support URIs: it reads one as a host name that contains the credentials.
            var endpoints = ConfigurationOptions.Parse(connectionString!).EndPoints;
            if (endpoints.Count > 0 && !endpoints.OfType<DnsEndPoint>().Any(e => e.Host.AsSpan().ContainsAny('/', '@')))
                return;
        }
        catch (Exception) { }

        throw new ArgumentException($"ConnectionStrings:{name} needs a Redis connection string such as host:6379,password=...,ssl=true. Set it in ConnectionStrings:Redis, or as server=\"...\" in ConnectionStrings:{name}.");
    }

    private static void RegisterQueue(IServiceCollection container, QueueOptions options, bool runMaintenanceTasks)
    {
        if (String.Equals(options.Provider, "azurestorage"))
        {
            container.ReplaceSingleton(s => CreateAzureStorageQueue<EventPost>(s, options, retries: 1));
            container.ReplaceSingleton(s => CreateAzureStorageQueue<EventUserDescription>(s, options));
            container.ReplaceSingleton(s => CreateAzureStorageQueue<EventNotification>(s, options));
            container.ReplaceSingleton(s => CreateAzureStorageQueue<WebHookNotification>(s, options));
            container.ReplaceSingleton(s => CreateAzureStorageQueue<MailMessage>(s, options));
            container.ReplaceSingleton(s => CreateAzureStorageQueue<WorkItemData>(s, options, workItemTimeout: TimeSpan.FromHours(1)));
        }
        else if (String.Equals(options.Provider, "redis"))
        {
            // The cache or message bus connection wins when there is one.
            container.TryAddSingleton(s =>
            {
                var loggerFactory = s.GetRequiredService<ILoggerFactory>();
                return GetRedisConnection(options.ConnectionString!, loggerFactory);
            });

            container.ReplaceSingleton(s => CreateRedisQueue<EventPost>(s, options, runMaintenanceTasks, retries: 1));
            container.ReplaceSingleton(s => CreateRedisQueue<EventUserDescription>(s, options, runMaintenanceTasks));
            container.ReplaceSingleton(s => CreateRedisQueue<EventNotification>(s, options, runMaintenanceTasks));
            container.ReplaceSingleton(s => CreateRedisQueue<WebHookNotification>(s, options, runMaintenanceTasks));
            container.ReplaceSingleton(s => CreateRedisQueue<MailMessage>(s, options, runMaintenanceTasks));
            container.ReplaceSingleton(s => CreateRedisQueue<WorkItemData>(s, options, runMaintenanceTasks, workItemTimeout: TimeSpan.FromHours(1)));
        }
        else if (String.Equals(options.Provider, "sqs"))
        {
            container.ReplaceSingleton(s => CreateSQSQueue<EventPost>(s, options, retries: 1));
            container.ReplaceSingleton(s => CreateSQSQueue<EventUserDescription>(s, options));
            container.ReplaceSingleton(s => CreateSQSQueue<EventNotification>(s, options));
            container.ReplaceSingleton(s => CreateSQSQueue<WebHookNotification>(s, options));
            container.ReplaceSingleton(s => CreateSQSQueue<MailMessage>(s, options));
            container.ReplaceSingleton(s => CreateSQSQueue<WorkItemData>(s, options, workItemTimeout: TimeSpan.FromHours(1)));
        }
    }

    private static void RegisterStorage(IServiceCollection container, StorageOptions options)
    {
        if (String.Equals(options.Provider, "azurestorage"))
        {
            container.ReplaceSingleton<IFileStorage>(s => new AzureFileStorage(new AzureFileStorageOptions
            {
                ConnectionString = options.ConnectionString,
                ContainerName = $"{options.ScopePrefix}ex-events",
                Serializer = s.GetRequiredService<ITextSerializer>(),
                TimeProvider = s.GetRequiredService<TimeProvider>(),
                ResiliencePolicyProvider = s.GetRequiredService<IResiliencePolicyProvider>(),
                LoggerFactory = s.GetRequiredService<ILoggerFactory>()
            }));
        }
        else if (String.Equals(options.Provider, "aliyun"))
        {
            container.ReplaceSingleton<IFileStorage>(s => new AliyunFileStorage(new AliyunFileStorageOptions
            {
                ConnectionString = options.ConnectionString,
                Serializer = s.GetRequiredService<ITextSerializer>(),
                TimeProvider = s.GetRequiredService<TimeProvider>(),
                ResiliencePolicyProvider = s.GetRequiredService<IResiliencePolicyProvider>(),
                LoggerFactory = s.GetRequiredService<ILoggerFactory>()
            }));
        }
        else if (String.Equals(options.Provider, "folder"))
        {
            string path = options.Data.GetString("path", "|DataDirectory|\\storage");
            container.AddSingleton<IFileStorage>(s =>
            {
                IFileStorage storage = new FolderFileStorage(new FolderFileStorageOptions
                {
                    Folder = PathHelper.ExpandPath(path),
                    Serializer = s.GetRequiredService<ITextSerializer>(),
                    TimeProvider = s.GetRequiredService<TimeProvider>(),
                    ResiliencePolicyProvider = s.GetRequiredService<IResiliencePolicyProvider>(),
                    LoggerFactory = s.GetRequiredService<ILoggerFactory>()
                });

                if (!String.IsNullOrWhiteSpace(options.Scope))
                    storage = new ScopedFileStorage(storage, options.Scope);

                return storage;
            });
        }
        else if (String.Equals(options.Provider, "s3"))
        {
            container.ReplaceSingleton<IFileStorage>(s => new S3FileStorage(o => o
                    .ConnectionString(options.ConnectionString)
                    .Credentials(GetAWSCredentials(options.Data))
                    .Region(GetAWSRegionEndpoint(options.Data))
                    .Bucket(options.Data.GetString("bucket", $"{options.ScopePrefix}ex-events"))
                    .Serializer(s.GetRequiredService<ITextSerializer>())
                    .TimeProvider(s.GetRequiredService<TimeProvider>())
                    .ResiliencePolicyProvider(s.GetRequiredService<IResiliencePolicyProvider>())
                    .LoggerFactory(s.GetRequiredService<ILoggerFactory>())));
        }
    }

    private static IQueue<T> CreateAzureStorageQueue<T>(IServiceProvider container, QueueOptions options, int retries = 2, TimeSpan? workItemTimeout = null) where T : class
    {
        return new AzureStorageQueue<T>(new AzureStorageQueueOptions<T>
        {
            ConnectionString = options.ConnectionString,
            Name = GetQueueName<T>(options).ToLowerInvariant(),
            Retries = retries,
            Behaviors = container.GetServices<IQueueBehavior<T>>().ToList(),
            WorkItemTimeout = workItemTimeout.GetValueOrDefault(TimeSpan.FromMinutes(5.0)),
            Serializer = container.GetRequiredService<ISerializer>(),
            TimeProvider = container.GetRequiredService<TimeProvider>(),
            ResiliencePolicyProvider = container.GetRequiredService<IResiliencePolicyProvider>(),
            LoggerFactory = container.GetRequiredService<ILoggerFactory>(),
            MetricsPollingEnabled = options.MetricsPollingEnabled,
            MetricsPollingInterval = options.MetricsPollingInterval
        });
    }

    private static IQueue<T> CreateRedisQueue<T>(IServiceProvider container, QueueOptions options, bool runMaintenanceTasks, int retries = 2, TimeSpan? workItemTimeout = null) where T : class
    {
        return new RedisQueue<T>(new RedisQueueOptions<T>
        {
            ConnectionMultiplexer = container.GetRequiredService<IConnectionMultiplexer>(),
            Name = GetQueueName<T>(options),
            Retries = retries,
            Behaviors = container.GetServices<IQueueBehavior<T>>().ToList(),
            WorkItemTimeout = workItemTimeout.GetValueOrDefault(TimeSpan.FromMinutes(5.0)),
            RunMaintenanceTasks = runMaintenanceTasks,
            Serializer = container.GetRequiredService<ISerializer>(),
            TimeProvider = container.GetRequiredService<TimeProvider>(),
            ResiliencePolicyProvider = container.GetRequiredService<IResiliencePolicyProvider>(),
            LoggerFactory = container.GetRequiredService<ILoggerFactory>(),
            MetricsPollingEnabled = options.MetricsPollingEnabled,
            MetricsPollingInterval = options.MetricsPollingInterval
        });
    }

    private static RedisCacheClient CreateRedisCacheClient(IServiceProvider container)
    {
        return new RedisCacheClient(new RedisCacheClientOptions
        {
            ConnectionMultiplexer = container.GetRequiredService<IConnectionMultiplexer>(),
            Serializer = container.GetRequiredService<ISerializer>(),
            TimeProvider = container.GetRequiredService<TimeProvider>(),
            ResiliencePolicyProvider = container.GetRequiredService<IResiliencePolicyProvider>(),
            LoggerFactory = container.GetRequiredService<ILoggerFactory>()
        });
    }

    private static IQueue<T> CreateSQSQueue<T>(IServiceProvider container, QueueOptions options, int retries = 2, TimeSpan? workItemTimeout = null) where T : class
    {
        return new SQSQueue<T>(new SQSQueueOptions<T>
        {
            Name = GetQueueName<T>(options),
            Credentials = GetAWSCredentials(options.Data),
            Region = GetAWSRegionEndpoint(options.Data),
            CanCreateQueue = false,
            Retries = retries,
            Behaviors = container.GetServices<IQueueBehavior<T>>().ToList(),
            WorkItemTimeout = workItemTimeout.GetValueOrDefault(TimeSpan.FromMinutes(5.0)),
            Serializer = container.GetRequiredService<ISerializer>(),
            TimeProvider = container.GetRequiredService<TimeProvider>(),
            ResiliencePolicyProvider = container.GetRequiredService<IResiliencePolicyProvider>(),
            LoggerFactory = container.GetRequiredService<ILoggerFactory>(),
            MetricsPollingEnabled = options.MetricsPollingEnabled,
            MetricsPollingInterval = options.MetricsPollingInterval
        });
    }

    private static string GetQueueName<T>(QueueOptions options)
    {
        return String.Concat(options.ScopePrefix, typeof(T).Name);
    }

    private static RegionEndpoint GetAWSRegionEndpoint(IDictionary<string, string?> data)
    {
        string region = data.GetString("region");
        return RegionEndpoint.GetBySystemName(String.IsNullOrEmpty(region) ? "us-east-1" : region);
    }

    private static AWSCredentials GetAWSCredentials(IDictionary<string, string?> data)
    {
        string accessKey = data.GetString("accesskey");
        string secretKey = data.GetString("secretkey");
        if (!String.IsNullOrEmpty(accessKey) && !String.IsNullOrEmpty(secretKey))
            return new BasicAWSCredentials(accessKey, secretKey);

        return DefaultAWSCredentialsIdentityResolver.GetCredentials();
    }
}
