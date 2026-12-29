using Exceptionless.Core.Billing;
using Exceptionless.Core.Jobs;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Repositories.Configuration;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Foundatio.Jobs;
using Foundatio.Lock;
using Foundatio.Repositories;
using Foundatio.Repositories.Utility;
using Foundatio.Resilience;
using Xunit;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace Exceptionless.Tests.Jobs;

// These tests need indexes that nothing refreshes. Every other integration test refreshes all indexes of the shared
// Elasticsearch server when it starts, so none may run at the same time.
[CollectionDefinition(nameof(CleanupOrphanedDataConflictTests), DisableParallelization = true)]
[Collection(nameof(CleanupOrphanedDataConflictTests))]
public sealed class CleanupOrphanedDataConflictTests(ITestOutputHelper output, AppWebHostFactory factory) : IntegrationTestsBase(output, factory)
{
    [Fact]
    public async Task DeleteOrphanedEventsByStack_VersionConflict_SkipsThatEventAndDeletesTheRest()
    {
        // Arrange - An unrefreshed update leaves the delete query with a stale version of one event
        var eventRepository = GetService<IEventRepository>();
        var events = await AddOrphanedEventsAsync(3);
        var job = CreateLoggedJob();

        // Act
        await RunWithoutRefreshAsync(async () =>
        {
            await eventRepository.SaveAsync(events[0]);
            await job.DeleteOrphanedEventsAsync(new JobContext(TestCancellationToken));
        });

        // Assert
        Assert.Equal(1, await eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency()));
        Assert.Single(Log.LogEntries, e => e.LogLevel is LogLevel.Warning && e.Message.Contains("version conflicts"));
    }

    [Fact]
    public async Task RunAsync_EventsMissingEveryParent_ReportsNoVersionConflicts()
    {
        // Arrange - Without a refresh after the delete, later phases still see the deleted events
        await AddOrphanedEventsAsync(3);
        var job = CreateLoggedJob();

        // Act
        JobResult? result = null;
        await RunWithoutRefreshAsync(async () => result = await job.RunAsync(TestCancellationToken));

        // Assert
        Assert.True(result?.IsSuccess, result?.Message);
        Assert.DoesNotContain(Log.LogEntries, e => e.Message.Contains("version conflicts"));
    }

    [Fact]
    public async Task FixDuplicateStacks_ChangesNotRefreshed_KeepsEveryEventAndMergesTheStacks()
    {
        // Arrange - A lookup that finds both stacks returns the one with the lowest ID, which is the duplicate
        var stackData = GetService<StackData>();
        var eventData = GetService<EventData>();
        var stackRepository = GetService<IStackRepository>();
        var eventRepository = GetService<IEventRepository>();
        var cacheClient = GetService<ICacheClient>();
        var duplicate = stackData.GenerateStack(generateId: true, projectId: TestConstants.ProjectId, totalOccurrences: 1, signatureHash: "duplicate");
        var target = stackData.GenerateStack(generateId: true, projectId: TestConstants.ProjectId, totalOccurrences: 2, signatureHash: "duplicate");
        await stackRepository.AddAsync([duplicate, target], o => o.ImmediateConsistency());
        await eventRepository.AddAsync(eventData.GenerateEvents(2, target.OrganizationId, target.ProjectId, target.Id), o => o.ImmediateConsistency());
        var job = CreateLoggedJob();

        // Once the stacks are saved, new events must find the target, even when the job clears the stack cache.
        string? foundStackId = null;
        using var _ = stackRepository.DocumentsSaved.AddHandler(async (_, _) =>
        {
            await cacheClient.RemoveByPrefixAsync(nameof(Stack));
            foundStackId = (await stackRepository.GetStackBySignatureHashAsync(target.ProjectId, target.SignatureHash))?.Id;
        });

        // Act
        await RunWithoutRefreshAsync(async () =>
        {
            var utcNow = TimeProvider.GetUtcNow().UtcDateTime;
            await eventRepository.AddAsync(eventData.GenerateEvent(duplicate.OrganizationId, duplicate.ProjectId, duplicate.Id));
            await stackRepository.IncrementEventCounterAsync(target.OrganizationId, target.ProjectId, target.Id, utcNow, utcNow, 1);
            await job.FixDuplicateStacks(new JobContext(TestCancellationToken));
        });

        // Assert
        Assert.Equal(target.Id, foundStackId);
        Assert.Equal(3, await eventRepository.CountAsync(q => q.Stack(target.Id), o => o.ImmediateConsistency()));
        Assert.Equal(4, (await stackRepository.GetByIdAsync(target.Id))?.TotalOccurrences);
        Assert.Null(await stackRepository.GetByIdAsync(duplicate.Id));
    }

    private CleanupOrphanedDataJob CreateLoggedJob()
    {
        var elasticConfiguration = GetService<ExceptionlessElasticConfiguration>();
        var organizationRepository = GetService<IOrganizationRepository>();
        var projectRepository = GetService<IProjectRepository>();
        var stackRepository = GetService<IStackRepository>();
        var eventRepository = GetService<IEventRepository>();
        var cacheClient = GetService<ICacheClient>();
        var lockProvider = GetService<ILockProvider>();
        var resiliencePolicyProvider = GetService<IResiliencePolicyProvider>();

        return new CleanupOrphanedDataJob(
            elasticConfiguration,
            organizationRepository,
            projectRepository,
            stackRepository,
            eventRepository,
            cacheClient,
            lockProvider,
            TimeProvider,
            resiliencePolicyProvider,
            Log);
    }

    /// <summary>Adds events without a stack. Another organization, project and stack exist, because the job stops when an index is empty.</summary>
    private async Task<PersistentEvent[]> AddOrphanedEventsAsync(int count)
    {
        var organizationRepository = GetService<IOrganizationRepository>();
        var projectRepository = GetService<IProjectRepository>();
        var stackRepository = GetService<IStackRepository>();
        var organizationData = GetService<OrganizationData>();
        var projectData = GetService<ProjectData>();
        var stackData = GetService<StackData>();
        var billingManager = GetService<BillingManager>();
        var plans = GetService<BillingPlans>();
        var organization = organizationData.GenerateOrganization(billingManager, plans, generateId: true);
        await organizationRepository.AddAsync(organization, o => o.ImmediateConsistency());
        var project = await projectRepository.AddAsync(projectData.GenerateProject(generateId: true, organizationId: organization.Id), o => o.ImmediateConsistency());
        await stackRepository.AddAsync(stackData.GenerateStack(generateId: true, organizationId: organization.Id, projectId: project.Id), o => o.ImmediateConsistency());

        var eventData = GetService<EventData>();
        var eventRepository = GetService<IEventRepository>();

        // An ID holds whole seconds, so one created in the same second as the index would count as older than it
        string missingOrganizationId = ObjectId.GenerateNewId(DateTime.UtcNow.AddHours(1)).ToString();
        var events = eventData.GenerateEvents(count, missingOrganizationId, ObjectId.GenerateNewId().ToString(), ObjectId.GenerateNewId().ToString()).ToArray();
        await eventRepository.AddAsync(events, o => o.ImmediateConsistency());

        return events;
    }

    private async Task RunWithoutRefreshAsync(Func<Task> action)
    {
        var configuration = GetService<ExceptionlessElasticConfiguration>();
        string indexes = $"{configuration.Events.VersionedName}-*,{configuration.Stacks.VersionedName}";
        await configuration.Client.Indices.PutSettingsAsync<PersistentEvent>(indexes, s => s.Settings(i => i.RefreshInterval(-1)), TestCancellationToken);

        try
        {
            await action();
        }
        finally
        {
            await configuration.Client.Indices.PutSettingsAsync<PersistentEvent>(indexes, s => s.Settings(i => i.RefreshInterval("1s")), TestCancellationToken);
        }
    }
}
