using System.IO.Compression;
using Exceptionless.Core;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Plugins.Formatting;
using Exceptionless.Core.Plugins.WebHook;
using Exceptionless.Core.Queues.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Exceptionless.Core.Utility;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Foundatio.Lock;
using Foundatio.Messaging;
using Foundatio.Queues;
using Foundatio.Repositories;
using Foundatio.Repositories.Models;
using Foundatio.Repositories.Options;
using Moq;
using Xunit;

namespace Exceptionless.Tests.Pipeline;

public sealed class PipelineOptimizationTests : TestWithServices
{
    private readonly AppOptions _options;
    private readonly WebHookDataPluginManager _webHookDataPluginManager;
    private readonly FormattingPluginManager _formattingPluginManager;
    private readonly SemanticVersionParser _semanticVersionParser;
    private readonly NotificationService _notificationService;

    public PipelineOptimizationTests(ITestOutputHelper output) : base(output)
    {
        _options = GetService<AppOptions>();
        _webHookDataPluginManager = GetService<WebHookDataPluginManager>();
        _formattingPluginManager = GetService<FormattingPluginManager>();
        _semanticVersionParser = GetService<SemanticVersionParser>();
        _notificationService = GetService<NotificationService>();
    }

    [Theory]
    [InlineData("gzip")]
    [InlineData("deflate")]
    public void DecompressPooled_ValidCompressedPayload_RoundTripsExactBytes(string encoding)
    {
        // Arrange
        byte[] original = System.Text.Encoding.UTF8.GetBytes(new string('A', 20_000) + "-end");
        byte[] compressed = CompressWithEncoding(original, encoding);

        // Act
        using var pooled = compressed.DecompressPooled(encoding, maxUncompressedSize: 64 * 1024);
        byte[] result = pooled.Span.ToArray();

        // Assert
        Assert.False(pooled.ExceededLimit);
        Assert.Equal(original.Length, pooled.Length);
        Assert.Equal(original, result);
    }

    [Fact]
    public void DecompressPooled_ExceedsMaxUncompressedSize_StopsEarlyAndFlagsExceededLimit()
    {
        // Arrange
        byte[] oversized = new byte[1024 * 1024];
        byte[] compressed = oversized.Compress();
        const int maxSize = 4096;

        // Act
        using var pooled = compressed.DecompressPooled("gzip", maxSize);

        // Assert
        Assert.True(pooled.ExceededLimit);
        Assert.Equal(maxSize + 1, pooled.Length);
    }

    [Fact]
    public async Task QueueNotificationAction_BatchWithNonNotifyingEvents_SkipsWebHookRepositoryQuery()
    {
        // Arrange
        var webHookRepository = new Mock<IWebHookRepository>();
        var stackRepository = new Mock<IStackRepository>();
        var notificationQueue = new Mock<IQueue<EventNotification>>();
        var webHookQueue = new Mock<IQueue<WebHookNotification>>();

        var action = new QueueNotificationAction(
            notificationQueue.Object,
            webHookQueue.Object,
            webHookRepository.Object,
            stackRepository.Object,
            _webHookDataPluginManager,
            _semanticVersionParser,
            _options,
            Log);

        var organization = new Organization { Id = TestConstants.OrganizationId, HasPremiumFeatures = true };
        var project = new Project { Id = TestConstants.ProjectId, OrganizationId = TestConstants.OrganizationId };
        var stack = new Stack { Id = "123456789012345678901234", OrganizationId = organization.Id, ProjectId = project.Id };
        var contexts = Enumerable.Range(0, 5)
            .Select(i => new EventContext(
                new PersistentEvent
                {
                    Id = $"12345678901234567890123{i}",
                    OrganizationId = organization.Id,
                    ProjectId = project.Id,
                    StackId = stack.Id,
                    Type = Event.KnownTypes.Error,
                    Date = DateTimeOffset.UtcNow
                },
                organization,
                project)
            {
                Stack = stack,
                IsNew = false,
                IsRegression = false
            })
            .ToList();

        // Act
        await action.ProcessBatchAsync(contexts);

        // Assert
        webHookRepository.Verify(
            r => r.GetByOrganizationIdOrProjectIdAsync(It.IsAny<string>(), It.IsAny<string>()),
            Times.Never);
    }

    [Fact]
    public async Task QueueNotificationAction_BatchWithMultipleCriticalEvents_FetchesWebHooksOncePerProject()
    {
        // Arrange
        var webHookRepository = new Mock<IWebHookRepository>();
        webHookRepository
            .Setup(r => r.GetByOrganizationIdOrProjectIdAsync(TestConstants.OrganizationId, TestConstants.ProjectId))
            .ReturnsAsync(FindResults<WebHook>.Empty);

        var stackRepository = new Mock<IStackRepository>();
        var notificationQueue = new Mock<IQueue<EventNotification>>();
        var webHookQueue = new Mock<IQueue<WebHookNotification>>();

        var action = new QueueNotificationAction(
            notificationQueue.Object,
            webHookQueue.Object,
            webHookRepository.Object,
            stackRepository.Object,
            _webHookDataPluginManager,
            _semanticVersionParser,
            _options,
            Log);

        var organization = new Organization { Id = TestConstants.OrganizationId, HasPremiumFeatures = true };
        var project = new Project { Id = TestConstants.ProjectId, OrganizationId = TestConstants.OrganizationId };
        var stack = new Stack { Id = "123456789012345678901234", OrganizationId = organization.Id, ProjectId = project.Id };
        var contexts = Enumerable.Range(0, 5)
            .Select(i => new EventContext(
                new PersistentEvent
                {
                    Id = $"12345678901234567890123{i}",
                    OrganizationId = organization.Id,
                    ProjectId = project.Id,
                    StackId = stack.Id,
                    Type = Event.KnownTypes.Error,
                    Tags = [Event.KnownTags.Critical],
                    Date = DateTimeOffset.UtcNow
                },
                organization,
                project)
            {
                Stack = stack,
                IsNew = false,
                IsRegression = false
            })
            .ToList();

        // Act
        await action.ProcessBatchAsync(contexts);

        // Assert
        webHookRepository.Verify(
            r => r.GetByOrganizationIdOrProjectIdAsync(TestConstants.OrganizationId, TestConstants.ProjectId),
            Times.Once);
    }

    [Fact]
    public async Task CheckForDuplicateReferenceIdPlugin_BatchWithIntraBatchAndCachedDuplicates_CancelsDuplicates()
    {
        // Arrange
        using var cacheClient = new InMemoryCacheClient(new InMemoryCacheClientOptions { LoggerFactory = Log });
        var plugin = new CheckForDuplicateReferenceIdPlugin(cacheClient, _options, Log);
        var organization = new Organization { Id = TestConstants.OrganizationId };
        var project = new Project { Id = TestConstants.ProjectId, OrganizationId = TestConstants.OrganizationId };

        await cacheClient.SetAsync($"Project:{project.Id}:cached-ref-01", true, TimeSpan.FromDays(1));

        var first = new EventContext(new PersistentEvent { ReferenceId = "unique-ref-01" }, organization, project);
        var intraBatchDuplicate = new EventContext(new PersistentEvent { ReferenceId = "unique-ref-01" }, organization, project);
        var secondUnique = new EventContext(new PersistentEvent { ReferenceId = "unique-ref-02" }, organization, project);
        var cachedDuplicate = new EventContext(new PersistentEvent { ReferenceId = "cached-ref-01" }, organization, project);
        var noReferenceId = new EventContext(new PersistentEvent(), organization, project);

        // Act
        await plugin.EventBatchProcessingAsync([first, intraBatchDuplicate, secondUnique, cachedDuplicate, noReferenceId]);

        // Assert
        Assert.False(first.IsCancelled);
        Assert.True(intraBatchDuplicate.IsCancelled);
        Assert.False(secondUnique.IsCancelled);
        Assert.True(cachedDuplicate.IsCancelled);
        Assert.False(noReferenceId.IsCancelled);
    }

    [Fact]
    public async Task AssignToStackAction_BatchWithMultipleDistinctSignatures_PrefetchesDistinctStacksOnce()
    {
        // Arrange
        var organization = new Organization { Id = TestConstants.OrganizationId };
        var project = new Project { Id = TestConstants.ProjectId, OrganizationId = TestConstants.OrganizationId };
        string hashA = new[] { Event.KnownTypes.Log, "SourceA" }.ToSHA1();
        string hashB = new[] { Event.KnownTypes.Log, "SourceB" }.ToSHA1();

        var stackA = new Stack { Id = "111111111111111111111111", OrganizationId = organization.Id, ProjectId = project.Id, SignatureHash = hashA };
        var stackB = new Stack { Id = "222222222222222222222222", OrganizationId = organization.Id, ProjectId = project.Id, SignatureHash = hashB };

        var stackRepository = new Mock<IStackRepository>();
        stackRepository.Setup(r => r.GetStackBySignatureHashAsync(project.Id, hashA)).ReturnsAsync(stackA);
        stackRepository.Setup(r => r.GetStackBySignatureHashAsync(project.Id, hashB)).ReturnsAsync(stackB);

        var publisher = new Mock<IMessagePublisher>();
        using var cacheClient = new InMemoryCacheClient(new InMemoryCacheClientOptions { LoggerFactory = Log });
        var lockProvider = new CacheLockProvider(cacheClient, new InMemoryMessageBus(new InMemoryMessageBusOptions { LoggerFactory = Log }), TimeProvider, null, Log);

        var action = new AssignToStackAction(
            stackRepository.Object,
            _formattingPluginManager,
            publisher.Object,
            _options,
            lockProvider,
            Log);

        var firstA = new EventContext(new PersistentEvent { OrganizationId = organization.Id, ProjectId = project.Id, Type = Event.KnownTypes.Log, Source = "SourceA", Date = DateTimeOffset.UtcNow }, organization, project);
        var secondA = new EventContext(new PersistentEvent { OrganizationId = organization.Id, ProjectId = project.Id, Type = Event.KnownTypes.Log, Source = "SourceA", Date = DateTimeOffset.UtcNow }, organization, project);
        var firstB = new EventContext(new PersistentEvent { OrganizationId = organization.Id, ProjectId = project.Id, Type = Event.KnownTypes.Log, Source = "SourceB", Date = DateTimeOffset.UtcNow }, organization, project);

        // Act
        await action.ProcessBatchAsync([firstA, secondA, firstB]);

        // Assert
        Assert.Equal(stackA.Id, firstA.Event.StackId);
        Assert.Equal(stackA.Id, secondA.Event.StackId);
        Assert.Equal(stackB.Id, firstB.Event.StackId);
        Assert.Same(firstA.Stack, secondA.Stack);
        stackRepository.Verify(r => r.GetStackBySignatureHashAsync(project.Id, hashA), Times.Once);
        stackRepository.Verify(r => r.GetStackBySignatureHashAsync(project.Id, hashB), Times.Once);
    }

    [Fact]
    public async Task UsageService_GetEventsLeftAndIncrementCounters_LoadsOrganizationOnceAndTracksUsage()
    {
        // Arrange
        var now = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        TimeProvider.SetUtcNow(now);

        var organization = new Organization
        {
            Id = TestConstants.OrganizationId,
            MaxEventsPerMonth = 50_000
        };
        var project = new Project
        {
            Id = TestConstants.ProjectId,
            OrganizationId = organization.Id
        };

        var organizationRepository = new Mock<IOrganizationRepository>();
        organizationRepository
            .Setup(r => r.GetByIdAsync(organization.Id, It.IsAny<CommandOptionsDescriptor<Organization>>()))
            .ReturnsAsync(organization);

        var projectRepository = new Mock<IProjectRepository>();
        projectRepository
            .Setup(r => r.GetByIdAsync(project.Id, It.IsAny<CommandOptionsDescriptor<Project>>()))
            .ReturnsAsync(project);

        using var cacheClient = new InMemoryCacheClient(new InMemoryCacheClientOptions { TimeProvider = TimeProvider, LoggerFactory = Log });
        var publisher = new Mock<IMessagePublisher>();
        var usageService = new UsageService(
            organizationRepository.Object,
            projectRepository.Object,
            cacheClient,
            publisher.Object,
            _notificationService,
            TimeProvider,
            Log);

        // Act
        int initialEventsLeft = await usageService.GetEventsLeftAsync(organization.Id);
        await usageService.IncrementTotalAsync(organization.Id, project.Id, 10);
        await usageService.IncrementBlockedAsync(organization.Id, project.Id, 3);
        await usageService.IncrementDiscardedAsync(organization.Id, project.Id, 2);
        await usageService.IncrementTooBigAsync(organization.Id, project.Id);
        int updatedEventsLeft = await usageService.GetEventsLeftAsync(organization.Id);
        var organizationUsage = await usageService.GetUsageAsync(organization.Id);
        var projectUsage = await usageService.GetUsageAsync(organization.Id, project.Id);

        // Assert
        Assert.Equal(initialEventsLeft - 10, updatedEventsLeft);
        Assert.Equal(10, organizationUsage.CurrentUsage.Total);
        Assert.Equal(3, organizationUsage.CurrentUsage.Blocked);
        Assert.Equal(2, organizationUsage.CurrentUsage.Discarded);
        Assert.Equal(1, organizationUsage.CurrentUsage.TooBig);
        Assert.Equal(10, projectUsage.CurrentUsage.Total);
        Assert.Equal(3, projectUsage.CurrentUsage.Blocked);
        Assert.Equal(2, projectUsage.CurrentUsage.Discarded);
        Assert.Equal(1, projectUsage.CurrentUsage.TooBig);
        organizationRepository.Verify(
            r => r.GetByIdAsync(organization.Id, It.IsAny<CommandOptionsDescriptor<Organization>>()),
            Times.Exactly(2)); // 1 cold GetEventsLeftAsync + 1 GetUsageAsync
    }

    private static byte[] CompressWithEncoding(byte[] data, string encoding)
    {
        using var output = new MemoryStream();
        if (encoding == "gzip")
        {
            using var gzip = new GZipStream(output, CompressionMode.Compress, leaveOpen: true);
            gzip.Write(data, 0, data.Length);
        }
        else
        {
            using var deflate = new DeflateStream(output, CompressionMode.Compress, leaveOpen: true);
            deflate.Write(data, 0, data.Length);
        }

        return output.ToArray();
    }
}
