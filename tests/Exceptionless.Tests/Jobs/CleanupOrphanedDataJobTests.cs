using Exceptionless.Core;
using Exceptionless.Core.Billing;
using Exceptionless.Core.Jobs;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Repositories.Configuration;
using Exceptionless.DateTimeExtensions;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Foundatio.Jobs;
using Foundatio.Lock;
using Foundatio.Messaging;
using Foundatio.Queues;
using Foundatio.Repositories;
using Foundatio.Repositories.Elasticsearch.Extensions;
using Foundatio.Repositories.Utility;
using Foundatio.Resilience;
using Foundatio.Serializer;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;

namespace Exceptionless.Tests.Jobs;

public class CleanupOrphanedDataJobTests : IntegrationTestsBase
{
    private const string SlowMove = "&scroll_size=1&requests_per_second=1";
    private const string PartialMove = "&max_docs=1";
    private readonly CleanupOrphanedDataJob _job;
    private readonly ExceptionlessElasticConfiguration _elasticConfiguration;
    private readonly OrganizationData _organizationData;
    private readonly IOrganizationRepository _organizationRepository;
    private readonly ProjectData _projectData;
    private readonly IProjectRepository _projectRepository;
    private readonly StackData _stackData;
    private readonly IStackRepository _stackRepository;
    private readonly EventData _eventData;
    private readonly IEventRepository _eventRepository;
    private readonly BillingManager _billingManager;
    private readonly BillingPlans _plans;

    public CleanupOrphanedDataJobTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _job = GetService<CleanupOrphanedDataJob>();
        _elasticConfiguration = GetService<ExceptionlessElasticConfiguration>();
        _organizationData = GetService<OrganizationData>();
        _organizationRepository = GetService<IOrganizationRepository>();
        _projectData = GetService<ProjectData>();
        _projectRepository = GetService<IProjectRepository>();
        _stackData = GetService<StackData>();
        _stackRepository = GetService<IStackRepository>();
        _eventData = GetService<EventData>();
        _eventRepository = GetService<IEventRepository>();
        _billingManager = GetService<BillingManager>();
        _plans = GetService<BillingPlans>();
    }

    [Fact]
    public async Task DeleteOrphanedEventsByStack_WithValidStack_DoesNotDeleteEvents()
    {
        // Arrange - Two tenants, each with valid stacks and events
        var organization1 = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId);
        var organization2 = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId2);
        await _organizationRepository.AddAsync([organization1, organization2], o => o.ImmediateConsistency());

        var project1 = _projectData.GenerateProject(id: TestConstants.ProjectId, organizationId: organization1.Id);
        var project2 = _projectData.GenerateProject(generateId: true, organizationId: organization2.Id);
        await _projectRepository.AddAsync([project1, project2], o => o.ImmediateConsistency());

        var stack1 = _stackData.GenerateStack(id: TestConstants.StackId, organizationId: organization1.Id, projectId: project1.Id);
        var stack2 = _stackData.GenerateStack(generateId: true, organizationId: organization2.Id, projectId: project2.Id);
        await _stackRepository.AddAsync([stack1, stack2], o => o.ImmediateConsistency());

        var events1 = _eventData.GenerateEvents(100, organization1.Id, project1.Id, stack1.Id).ToList();
        var events2 = _eventData.GenerateEvents(100, organization2.Id, project2.Id, stack2.Id).ToList();
        await _eventRepository.AddAsync(events1.Concat(events2), o => o.ImmediateConsistency());

        // Act
        await _job.RunAsync(TestCancellationToken);

        // Assert - All events should remain (no orphans)
        var totalCount = await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency());
        Assert.Equal(200, totalCount);
    }

    [Fact]
    public async Task DeleteOrphanedEventsByStack_WithMixedOrphanedAndValid_OnlyDeletesOrphaned()
    {
        // Arrange - Tenant 1 has valid events; Tenant 2 has orphaned events (stack doesn't exist)
        var organization1 = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId);
        var organization2 = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId2);
        await _organizationRepository.AddAsync([organization1, organization2], o => o.ImmediateConsistency());

        var project1 = _projectData.GenerateProject(id: TestConstants.ProjectId, organizationId: organization1.Id);
        var project2 = _projectData.GenerateProject(generateId: true, organizationId: organization2.Id);
        await _projectRepository.AddAsync([project1, project2], o => o.ImmediateConsistency());

        var stack1 = _stackData.GenerateStack(id: TestConstants.StackId, organizationId: organization1.Id, projectId: project1.Id);
        var stack2 = _stackData.GenerateStack(generateId: true, organizationId: organization2.Id, projectId: project2.Id);
        await _stackRepository.AddAsync([stack1, stack2], o => o.ImmediateConsistency());

        // Valid events for both tenants
        var validEvents1 = _eventData.GenerateEvents(50, organization1.Id, project1.Id, stack1.Id).ToList();
        var validEvents2 = _eventData.GenerateEvents(50, organization2.Id, project2.Id, stack2.Id).ToList();

        // Orphaned events (stack IDs that don't exist) in both tenants
        string fakeStackId1 = ObjectId.GenerateNewId().ToString();
        string fakeStackId2 = ObjectId.GenerateNewId().ToString();
        var orphanedEvents1 = _eventData.GenerateEvents(30, organization1.Id, project1.Id, fakeStackId1).ToList();
        var orphanedEvents2 = _eventData.GenerateEvents(20, organization2.Id, project2.Id, fakeStackId2).ToList();

        await _eventRepository.AddAsync(validEvents1.Concat(validEvents2).Concat(orphanedEvents1).Concat(orphanedEvents2), o => o.ImmediateConsistency());

        var totalBefore = await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency());
        Assert.Equal(150, totalBefore);

        // Act
        await _job.RunAsync(TestCancellationToken);

        // Assert - Only valid events remain
        var totalAfter = await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency());
        Assert.Equal(100, totalAfter);
    }

    [Fact]
    public async Task DeleteOrphanedEventsByStack_AcrossPartitions_PreservesAllValidEvents()
    {
        // More than 1,000 unique stack IDs forces two 500-ID partitions in the job.
        // Retain a few valid events while verifying that every orphan is removed.
        var organization = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId);
        await _organizationRepository.AddAsync(organization, o => o.ImmediateConsistency());

        var project = _projectData.GenerateProject(id: TestConstants.ProjectId, organizationId: organization.Id);
        await _projectRepository.AddAsync(project, o => o.ImmediateConsistency());

        var stack = _stackData.GenerateStack(id: TestConstants.StackId, organizationId: organization.Id, projectId: project.Id);
        await _stackRepository.AddAsync(stack, o => o.ImmediateConsistency());

        // Valid events for an existing stack.
        await _eventRepository.AddAsync(_eventData.GenerateEvents(3, organization.Id, project.Id, stack.Id), o => o.ImmediateConsistency());

        // Each orphan has a distinct missing stack ID.
        var orphanedEvents = _eventData.GenerateEvents(1001, organization.Id, project.Id).ToList();
        orphanedEvents.ForEach(e => e.StackId = ObjectId.GenerateNewId().ToString());
        await _eventRepository.AddAsync(orphanedEvents, o => o.ImmediateConsistency());

        var totalBefore = await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency());
        Assert.Equal(1004, totalBefore);

        // Act
        await _job.RunAsync(TestCancellationToken);

        // Assert - Only the valid events remain after all partitions.
        var totalAfter = await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency());
        Assert.Equal(3, totalAfter);
    }

    [Fact]
    public async Task DeleteOrphanedEventsByStack_MultipleValidStacks_PreservesAll()
    {
        // Arrange - Multiple valid stacks in two organizations, no orphans
        var organization1 = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId);
        var organization2 = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId2);
        await _organizationRepository.AddAsync([organization1, organization2], o => o.ImmediateConsistency());

        var project1 = _projectData.GenerateProject(id: TestConstants.ProjectId, organizationId: organization1.Id);
        var project2 = _projectData.GenerateProject(generateId: true, organizationId: organization2.Id);
        await _projectRepository.AddAsync([project1, project2], o => o.ImmediateConsistency());

        // Multiple stacks per project
        var stacks = new List<Stack>();
        for (int i = 0; i < 10; i++)
        {
            stacks.Add(_stackData.GenerateStack(generateId: true, organizationId: organization1.Id, projectId: project1.Id));
            stacks.Add(_stackData.GenerateStack(generateId: true, organizationId: organization2.Id, projectId: project2.Id));
        }

        await _stackRepository.AddAsync(stacks, o => o.ImmediateConsistency());

        // Events across all stacks
        var events = new List<PersistentEvent>();
        foreach (var stack in stacks)
            events.AddRange(_eventData.GenerateEvents(10, stack.OrganizationId, stack.ProjectId, stack.Id));
        await _eventRepository.AddAsync(events, o => o.ImmediateConsistency());

        // Act
        await _job.RunAsync(TestCancellationToken);

        // Assert - All 200 events preserved
        var totalAfter = await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency());
        Assert.Equal(200, totalAfter);
    }

    [Fact]
    public async Task DeleteOrphanedEventsByStack_OnlyOrphanedEventsInOneTenant_OtherTenantUnaffected()
    {
        // Arrange - Tenant 1 has all orphaned events (will be deleted); Tenant 2 has all valid events
        var organization1 = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId);
        var organization2 = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId2);
        await _organizationRepository.AddAsync([organization1, organization2], o => o.ImmediateConsistency());

        var project1 = _projectData.GenerateProject(id: TestConstants.ProjectId, organizationId: organization1.Id);
        var project2 = _projectData.GenerateProject(generateId: true, organizationId: organization2.Id);
        await _projectRepository.AddAsync([project1, project2], o => o.ImmediateConsistency());

        // Tenant 2 has a valid stack
        var validStack = _stackData.GenerateStack(generateId: true, organizationId: organization2.Id, projectId: project2.Id);
        await _stackRepository.AddAsync(validStack, o => o.ImmediateConsistency());

        // Tenant 1 events are all orphaned (fake stack IDs)
        var orphanedEvents = _eventData.GenerateEvents(100, organization1.Id, project1.Id).ToList();
        orphanedEvents.ForEach(e => e.StackId = ObjectId.GenerateNewId().ToString());

        // Tenant 2 events are all valid
        var validEvents = _eventData.GenerateEvents(100, organization2.Id, project2.Id, validStack.Id).ToList();

        await _eventRepository.AddAsync(orphanedEvents.Concat(validEvents), o => o.ImmediateConsistency());

        // Act
        await _job.RunAsync(TestCancellationToken);

        // Assert - Only tenant 2's events remain
        var totalAfter = await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency());
        Assert.Equal(100, totalAfter);
    }

    [Fact]
    public async Task DeleteOrphanedEventsByStack_SoftDeletedStack_DeletesItsEvents()
    {
        // Arrange
        var stack = await AddValidEventsAsync(5);
        stack.IsDeleted = true;
        await _stackRepository.SaveAsync(stack, o => o.ImmediateConsistency());

        // Act
        await _job.DeleteOrphanedEventsByStackAsync(new JobContext(TestCancellationToken));

        // Assert
        Assert.Equal(0, await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency()));
    }

    [Fact]
    public async Task DeleteOrphanedEventsByProject_WithValidProjects_DoesNotDeleteEvents()
    {
        // Arrange
        var organization = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId);
        await _organizationRepository.AddAsync(organization, o => o.ImmediateConsistency());

        var project1 = _projectData.GenerateProject(id: TestConstants.ProjectId, organizationId: organization.Id);
        var project2 = _projectData.GenerateProject(generateId: true, organizationId: organization.Id);
        await _projectRepository.AddAsync([project1, project2], o => o.ImmediateConsistency());

        var stack1 = _stackData.GenerateStack(id: TestConstants.StackId, organizationId: organization.Id, projectId: project1.Id);
        var stack2 = _stackData.GenerateStack(generateId: true, organizationId: organization.Id, projectId: project2.Id);
        await _stackRepository.AddAsync([stack1, stack2], o => o.ImmediateConsistency());

        var events = _eventData.GenerateEvents(50, organization.Id, project1.Id, stack1.Id)
            .Concat(_eventData.GenerateEvents(50, organization.Id, project2.Id, stack2.Id)).ToList();
        await _eventRepository.AddAsync(events, o => o.ImmediateConsistency());

        // Act
        await _job.RunAsync(TestCancellationToken);

        // Assert
        var totalAfter = await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency());
        Assert.Equal(100, totalAfter);
    }

    [Fact]
    public async Task DeleteOrphanedEventsByProject_WithOrphanedProject_DeletesEventsForMissingProject()
    {
        // Arrange - Events reference a project that doesn't exist
        var organization1 = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId);
        var organization2 = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId2);
        await _organizationRepository.AddAsync([organization1, organization2], o => o.ImmediateConsistency());

        var validProject = _projectData.GenerateProject(id: TestConstants.ProjectId, organizationId: organization1.Id);
        await _projectRepository.AddAsync(validProject, o => o.ImmediateConsistency());

        var validStack = _stackData.GenerateStack(id: TestConstants.StackId, organizationId: organization1.Id, projectId: validProject.Id);
        await _stackRepository.AddAsync(validStack, o => o.ImmediateConsistency());

        // Valid events for existing project
        var validEvents = _eventData.GenerateEvents(75, organization1.Id, validProject.Id, validStack.Id).ToList();

        // Orphaned events referencing a non-existent project in organization 2
        string fakeProjectId = ObjectId.GenerateNewId().ToString();
        string fakeStackId = ObjectId.GenerateNewId().ToString();
        var orphanedEvents = _eventData.GenerateEvents(50, organization2.Id, fakeProjectId, fakeStackId).ToList();

        await _eventRepository.AddAsync(validEvents.Concat(orphanedEvents), o => o.ImmediateConsistency());

        // Act
        await _job.RunAsync(TestCancellationToken);

        // Assert - Orphaned events deleted, valid events preserved
        var totalAfter = await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency());
        Assert.Equal(75, totalAfter);
    }

    [Fact]
    public async Task DeleteOrphanedEventsByProject_MultiTenant_EachTenantIndependent()
    {
        // Arrange - Tenant 1 has valid project, Tenant 2 has orphaned project
        var organization1 = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId);
        var organization2 = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId2);
        await _organizationRepository.AddAsync([organization1, organization2], o => o.ImmediateConsistency());

        // Only Tenant 1 has a real project
        var project1 = _projectData.GenerateProject(id: TestConstants.ProjectId, organizationId: organization1.Id);
        await _projectRepository.AddAsync(project1, o => o.ImmediateConsistency());

        var stack1 = _stackData.GenerateStack(id: TestConstants.StackId, organizationId: organization1.Id, projectId: project1.Id);
        await _stackRepository.AddAsync(stack1, o => o.ImmediateConsistency());

        // Tenant 1 valid events
        var validEvents = _eventData.GenerateEvents(60, organization1.Id, project1.Id, stack1.Id).ToList();

        // Tenant 2 orphaned events (project doesn't exist)
        string nonExistentProjectId = ObjectId.GenerateNewId().ToString();
        string fakeStackId = ObjectId.GenerateNewId().ToString();
        var orphanedEvents = _eventData.GenerateEvents(40, organization2.Id, nonExistentProjectId, fakeStackId).ToList();

        await _eventRepository.AddAsync(validEvents.Concat(orphanedEvents), o => o.ImmediateConsistency());

        // Act
        await _job.RunAsync(TestCancellationToken);

        // Assert
        var totalAfter = await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency());
        Assert.Equal(60, totalAfter);
    }

    [Fact]
    public async Task DeleteOrphanedEventsByOrganization_WithValidOrganizations_DoesNotDeleteEvents()
    {
        // Arrange
        var organization1 = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId);
        var organization2 = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId2);
        await _organizationRepository.AddAsync([organization1, organization2], o => o.ImmediateConsistency());

        var project1 = _projectData.GenerateProject(id: TestConstants.ProjectId, organizationId: organization1.Id);
        var project2 = _projectData.GenerateProject(generateId: true, organizationId: organization2.Id);
        await _projectRepository.AddAsync([project1, project2], o => o.ImmediateConsistency());

        var stack1 = _stackData.GenerateStack(id: TestConstants.StackId, organizationId: organization1.Id, projectId: project1.Id);
        var stack2 = _stackData.GenerateStack(generateId: true, organizationId: organization2.Id, projectId: project2.Id);
        await _stackRepository.AddAsync([stack1, stack2], o => o.ImmediateConsistency());

        var events = _eventData.GenerateEvents(80, organization1.Id, project1.Id, stack1.Id)
            .Concat(_eventData.GenerateEvents(80, organization2.Id, project2.Id, stack2.Id)).ToList();
        await _eventRepository.AddAsync(events, o => o.ImmediateConsistency());

        // Act
        await _job.RunAsync(TestCancellationToken);

        // Assert - All events preserved (both organizations exist)
        var totalAfter = await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency());
        Assert.Equal(160, totalAfter);
    }

    [Fact]
    public async Task DeleteOrphanedEventsByOrganization_WithOrphanedOrganization_DeletesEventsForMissingOrganization()
    {
        // Arrange - Valid organization1 + events referencing non-existent organization
        var organization1 = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId);
        await _organizationRepository.AddAsync(organization1, o => o.ImmediateConsistency());

        var project = _projectData.GenerateProject(id: TestConstants.ProjectId, organizationId: organization1.Id);
        await _projectRepository.AddAsync(project, o => o.ImmediateConsistency());

        var stack = _stackData.GenerateStack(id: TestConstants.StackId, organizationId: organization1.Id, projectId: project.Id);
        await _stackRepository.AddAsync(stack, o => o.ImmediateConsistency());

        // Valid events
        var validEvents = _eventData.GenerateEvents(100, organization1.Id, project.Id, stack.Id).ToList();

        // Orphaned events referencing a non-existent organization
        string fakeOrganizationId = ObjectId.GenerateNewId().ToString();
        string fakeProjectId = ObjectId.GenerateNewId().ToString();
        string fakeStackId = ObjectId.GenerateNewId().ToString();
        var orphanedEvents = _eventData.GenerateEvents(50, fakeOrganizationId, fakeProjectId, fakeStackId).ToList();

        await _eventRepository.AddAsync(validEvents.Concat(orphanedEvents), o => o.ImmediateConsistency());

        // Act
        await _job.RunAsync(TestCancellationToken);

        // Assert - Only valid events survive
        var totalAfter = await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency());
        Assert.Equal(100, totalAfter);
    }

    [Fact]
    public async Task DeleteOrphanedEventsByOrganization_TwoTenantsOneDeleted_OnlyDeletesOrphanedTenantEvents()
    {
        // Arrange - Organization 1 exists, Organization 2 does NOT exist (never created) but has events
        var organization1 = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId);
        await _organizationRepository.AddAsync(organization1, o => o.ImmediateConsistency());

        var project1 = _projectData.GenerateProject(id: TestConstants.ProjectId, organizationId: organization1.Id);
        await _projectRepository.AddAsync(project1, o => o.ImmediateConsistency());

        var stack1 = _stackData.GenerateStack(id: TestConstants.StackId, organizationId: organization1.Id, projectId: project1.Id);
        await _stackRepository.AddAsync(stack1, o => o.ImmediateConsistency());

        // Tenant 1 valid events
        var validEvents = _eventData.GenerateEvents(120, organization1.Id, project1.Id, stack1.Id).ToList();

        // Tenant 2 events (organization doesn't exist, simulates post-hard-delete orphans)
        string ghostOrganizationId = ObjectId.GenerateNewId().ToString();
        string ghostProjectId = ObjectId.GenerateNewId().ToString();
        string ghostStackId = ObjectId.GenerateNewId().ToString();
        var ghostEvents = _eventData.GenerateEvents(80, ghostOrganizationId, ghostProjectId, ghostStackId).ToList();

        await _eventRepository.AddAsync(validEvents.Concat(ghostEvents), o => o.ImmediateConsistency());

        // Act
        await _job.RunAsync(TestCancellationToken);

        // Assert
        var totalAfter = await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency());
        Assert.Equal(120, totalAfter);
    }

    [Fact]
    public async Task DeleteOrphanedEventsByOrganization_OnlyInReindexErrorIndex_DeletesItsEvents()
    {
        // Arrange - A reindex writes a failure record to a separate "-error" index for each document it could not copy. The record has the ID
        // of that document, so the job must not take it for a live organization and keep the orphaned events. The test creates that index here.
        await _eventRepository.AddAsync(_eventData.GenerateEvents(3, TestConstants.OrganizationId2, TestConstants.ProjectId, TestConstants.StackId), o => o.ImmediateConsistency());
        var client = _elasticConfiguration.Client;
        string errorIndex = $"{_elasticConfiguration.Organizations.VersionedName}-error";
        var indexResponse = await client.IndexAsync(new { Status = 403 }, i => i.Index(errorIndex).Id(TestConstants.OrganizationId2), TestCancellationToken);
        _logger.LogRequest(indexResponse);
        Assert.True(indexResponse.IsValidResponse);

        // Act
        try
        {
            await _job.DeleteOrphanedEventsByOrganizationAsync(new JobContext(TestCancellationToken));
        }
        finally
        {
            var deleteResponse = await client.Indices.DeleteAsync(errorIndex, TestCancellationToken);
            _logger.LogRequest(deleteResponse);
        }

        // Assert
        Assert.Equal(0, await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency()));
    }

    [Fact]
    public async Task FixDuplicateStacks_WithDuplicatesAcrossTenants_MergesCorrectly()
    {
        // Arrange - Two stacks in the same project with the same signature (duplicate)
        var organization = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId);
        await _organizationRepository.AddAsync(organization, o => o.ImmediateConsistency());

        var project = _projectData.GenerateProject(id: TestConstants.ProjectId, organizationId: organization.Id);
        await _projectRepository.AddAsync(project, o => o.ImmediateConsistency());

        string signatureHash = "abc123def456";
        var stack1 = _stackData.GenerateStack(generateId: true, organizationId: organization.Id, projectId: project.Id, signatureHash: signatureHash);
        stack1.CreatedUtc = DateTime.UtcNow.AddDays(-10);
        stack1.TotalOccurrences = 5;
        var stack2 = _stackData.GenerateStack(generateId: true, organizationId: organization.Id, projectId: project.Id, signatureHash: signatureHash);
        stack2.CreatedUtc = DateTime.UtcNow.AddDays(-5);
        stack2.TotalOccurrences = 10;
        stack1.Status = StackStatus.Fixed;
        stack2.IsNewNotificationPending = true;
        stack2.IsRegressionNotificationPending = true;
        await _stackRepository.AddAsync([stack1, stack2], o => o.ImmediateConsistency());

        // Events on both stacks
        var events1 = _eventData.GenerateEvents(3, organization.Id, project.Id, stack1.Id).ToList();
        var events2 = _eventData.GenerateEvents(7, organization.Id, project.Id, stack2.Id).ToList();
        await _eventRepository.AddAsync(events1.Concat(events2), o => o.ImmediateConsistency());

        // Act
        await _job.RunAsync(TestCancellationToken);

        // Assert - One stack should be deleted, all events should point to the surviving stack
        await RefreshDataAsync();
        var allStacks = await _stackRepository.GetAllAsync(o => o.IncludeSoftDeletes());
        var activeStacks = allStacks.Documents.Where(s => !s.IsDeleted).ToList();
        var deletedStacks = allStacks.Documents.Where(s => s.IsDeleted).ToList();
        Assert.Single(activeStacks);
        Assert.Single(deletedStacks);

        // Merging changes the status, which drops notifications that were waiting for a notifying environment
        Assert.Equal(StackStatus.Fixed, activeStacks[0].Status);
        Assert.False(activeStacks[0].IsNewNotificationPending);
        Assert.False(activeStacks[0].IsRegressionNotificationPending);
        Assert.Equal(15, activeStacks[0].TotalOccurrences);

        // All events should now reference the surviving stack
        var allEvents = await _eventRepository.GetAllAsync();
        Assert.Equal(10, allEvents.Total);
        Assert.All(allEvents.Documents, e => Assert.Equal(activeStacks[0].Id, e.StackId));
    }

    [Fact]
    public async Task FixDuplicateStacks_StacksHaveDifferentValues_KeepsTheMergedValues()
    {
        // Arrange - The duplicate has every value that must win
        var (target, duplicate) = await AddDuplicateStacksAsync();
        var utcNow = TimeProvider.GetUtcNow().UtcDateTime.Floor(TimeSpan.FromSeconds(1));
        target.CreatedUtc = utcNow.SubtractDays(5);
        target.LastOccurrence = utcNow.SubtractDays(3);
        target.DateFixed = utcNow.SubtractDays(3);
        target.SnoozeUntilUtc = utcNow.AddDays(1);
        target.Tags = ["shared", "target"];
        target.References = ["shared", "target"];
        duplicate.CreatedUtc = utcNow.SubtractDays(10);
        duplicate.LastOccurrence = utcNow.SubtractDays(2);
        duplicate.DateFixed = utcNow.SubtractDays(2);
        duplicate.SnoozeUntilUtc = utcNow.AddDays(2);
        duplicate.Tags = ["shared", "duplicate"];
        duplicate.References = ["shared", "duplicate"];
        duplicate.OccurrencesAreCritical = true;
        await _stackRepository.SaveAsync([target, duplicate], o => o.ImmediateConsistency());

        // Act
        await FixDuplicateStacksAsync();

        // Assert
        var stack = await _stackRepository.GetByIdAsync(target.Id);
        Assert.NotNull(stack);
        Assert.Equal(duplicate.CreatedUtc, stack.CreatedUtc);
        Assert.Equal(duplicate.LastOccurrence, stack.LastOccurrence);
        Assert.Equal(duplicate.DateFixed, stack.DateFixed);
        Assert.Equal(duplicate.SnoozeUntilUtc, stack.SnoozeUntilUtc);
        Assert.True(stack.OccurrencesAreCritical);
        Assert.Equal(["duplicate", "shared", "target"], stack.Tags.Order());
        Assert.Equal(["duplicate", "shared", "target"], stack.References.Order());
    }

    [Fact]
    public async Task FixDuplicateStacks_NoDuplicates_DoesNotModifyAnything()
    {
        // Arrange - Two stacks with different signatures across two tenants
        var organization1 = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId);
        var organization2 = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId2);
        await _organizationRepository.AddAsync([organization1, organization2], o => o.ImmediateConsistency());

        var project1 = _projectData.GenerateProject(id: TestConstants.ProjectId, organizationId: organization1.Id);
        var project2 = _projectData.GenerateProject(generateId: true, organizationId: organization2.Id);
        await _projectRepository.AddAsync([project1, project2], o => o.ImmediateConsistency());

        var stack1 = _stackData.GenerateStack(generateId: true, organizationId: organization1.Id, projectId: project1.Id, signatureHash: "unique_hash_1");
        var stack2 = _stackData.GenerateStack(generateId: true, organizationId: organization2.Id, projectId: project2.Id, signatureHash: "unique_hash_2");
        await _stackRepository.AddAsync([stack1, stack2], o => o.ImmediateConsistency());

        var events1 = _eventData.GenerateEvents(20, organization1.Id, project1.Id, stack1.Id).ToList();
        var events2 = _eventData.GenerateEvents(20, organization2.Id, project2.Id, stack2.Id).ToList();
        await _eventRepository.AddAsync(events1.Concat(events2), o => o.ImmediateConsistency());

        // Act
        await _job.RunAsync(TestCancellationToken);

        // Assert - Nothing deleted
        var allStacks = await _stackRepository.GetAllAsync(o => o.IncludeSoftDeletes());
        Assert.Equal(2, allStacks.Total);
        Assert.All(allStacks.Documents, s => Assert.False(s.IsDeleted));

        var totalEvents = await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency());
        Assert.Equal(40, totalEvents);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FixDuplicateStacks_NoEvents_KeepsTheOldestStack(bool hasEventIndex)
    {
        // Arrange - There is no event index when all of them are older than the retention
        if (!hasEventIndex)
            await _elasticConfiguration.Events.DeleteAsync();

        var stacks = await AddStacksAsync(signatureHash: "duplicate");
        stacks[1].CreatedUtc = stacks[0].CreatedUtc.SubtractDays(1);
        await _stackRepository.SaveAsync(stacks, o => o.ImmediateConsistency());

        // Act
        await FixDuplicateStacksAsync();

        // Assert
        var remainingStack = Assert.Single(await _stackRepository.GetByIdsAsync(stacks.Select(s => s.Id).ToArray()));
        Assert.Equal(stacks[1].Id, remainingStack.Id);
    }

    [Fact]
    public async Task FixDuplicateStacks_MoreDuplicatesThanOnePass_MergesAllOfThem()
    {
        // Arrange - One pass reads up to 10 stacks of a signature
        var stacks = _stackData.GenerateStacks(12, generateId: true, projectId: TestConstants.ProjectId).ToList();
        foreach (var stack in stacks)
        {
            stack.SignatureHash = "duplicate";
            stack.DuplicateSignature = $"{stack.ProjectId}:{stack.SignatureHash}";
            stack.TotalOccurrences = 1;
        }

        await _stackRepository.AddAsync(stacks, o => o.ImmediateConsistency());
        await _eventRepository.AddAsync(stacks.Select(s => _eventData.GenerateEvent(s.OrganizationId, s.ProjectId, s.Id)), o => o.ImmediateConsistency());

        // Act
        await FixDuplicateStacksAsync();

        // Assert
        var remainingStack = Assert.Single(await _stackRepository.GetByIdsAsync(stacks.Select(s => s.Id).ToArray()));
        Assert.Equal(12, remainingStack.TotalOccurrences);
        Assert.Equal(12, await _eventRepository.CountAsync(q => q.Stack(remainingStack.Id), o => o.ImmediateConsistency()));
    }

    [Fact]
    public async Task FixDuplicateStacks_SearchAfterTheMergeRejected_KeepsTheMerge()
    {
        // Arrange
        var (target, duplicate) = await AddDuplicateStacksAsync();
        int searches = 0;
        var job = await CreateJobAsync(path => Task.FromResult(path.EndsWith("/_search", StringComparison.Ordinal) && ++searches is 2));

        // Act
        await job.FixDuplicateStacks(new JobContext(TestCancellationToken));

        // Assert
        Assert.Equal(2, searches);
        var remainingStack = Assert.Single(await _stackRepository.GetByIdsAsync([target.Id, duplicate.Id]));
        Assert.Equal(target.Id, remainingStack.Id);
    }

    [Fact]
    public async Task FixDuplicateStacks_MoveTakesMinutes_RenewsTheLockUntilItCompletes()
    {
        // Arrange - Elasticsearch moves one event per second, while the clock of the job runs much faster
        var (target, duplicate) = await AddDuplicateStacksAsync(duplicateEvents: 3, targetEvents: 4);
        var lockProvider = GetService<ILockProvider>();
        var job = await CreateJobAsync(_ => Task.FromResult(false), moveOptions: SlowMove);
        await using var jobLock = await lockProvider.TryAcquireAsync(nameof(FixDuplicateStacks_MoveTakesMinutes_RenewsTheLockUntilItCompletes), TimeSpan.FromHours(2), TestCancellationToken);
        TimeProvider.Advance(TimeSpan.Zero);

        // Act
        var fixTask = job.FixDuplicateStacks(new JobContext(TestCancellationToken, jobLock));
        while (await Task.WhenAny(fixTask, Task.Delay(20, TestCancellationToken)) != fixTask)
            TimeProvider.Advance(TimeSpan.FromSeconds(5));

        await fixTask;

        // Assert - The first renewal is not part of the wait
        Assert.NotNull(jobLock);
        Assert.True(jobLock.RenewalCount > 1, $"Renewed {jobLock.RenewalCount} times");
        Assert.Null(await _stackRepository.GetByIdAsync(duplicate.Id));
        Assert.Equal(7, await _eventRepository.CountAsync(q => q.Stack(target.Id), o => o.ImmediateConsistency()));
    }

    [Fact]
    public async Task FixDuplicateStacks_MergeFails_MergesTheOthersAndRetries()
    {
        // Arrange
        var (_, duplicate) = await AddDuplicateStacksAsync();
        var otherStacks = await AddStacksAsync(signatureHash: "other");
        bool hasFailed = false;
        using var _ = _stackRepository.DocumentsSaving.AddHandler((_, args) =>
        {
            if (hasFailed || !args.Documents.Any(d => String.Equals(d.Value.SignatureHash, duplicate.SignatureHash, StringComparison.Ordinal)))
                return Task.CompletedTask;

            hasFailed = true;
            throw new InvalidOperationException("The stack cannot be saved");
        });

        // Act
        await FixDuplicateStacksAsync();

        // Assert
        Assert.True(hasFailed);
        Assert.Null(await _stackRepository.GetByIdAsync(duplicate.Id));
        Assert.Single(await _stackRepository.GetByIdsAsync(otherStacks.Select(s => s.Id).ToArray()));
    }

    [Theory]
    [InlineData(true, "")]
    [InlineData(false, PartialMove)]
    public async Task FixDuplicateStacks_MoveFails_KeepsTheEventsAndTheDuplicate(bool isRejected, string moveOptions)
    {
        // Arrange
        var (target, duplicate) = await AddDuplicateStacksAsync(duplicateEvents: 2, targetEvents: 3);
        var job = await CreateJobAsync(path => Task.FromResult(isRejected && IsMove(path)), moveOptions);

        // Act
        await FixDuplicateStacksAsync(job);

        // Assert
        var stacks = await _stackRepository.GetByIdsAsync([target.Id, duplicate.Id]);
        Assert.Equal([2, 3], stacks.Select(s => s.TotalOccurrences).Order());
        Assert.Equal(5, await _eventRepository.CountAsync(q => q.Stack([target.Id, duplicate.Id]), o => o.ImmediateConsistency()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FixDuplicateStacks_EventsChangeDuringTheMove_KeepsTheDuplicate(bool areMissing)
    {
        // Arrange - After the first event is moved, one arrives on the duplicate, or the events of the kept stack cannot be found anymore
        var (target, duplicate) = await AddDuplicateStacksAsync(duplicateEvents: 2, targetEvents: 3);
        bool hasChanged = false;
        var job = await CreateJobAsync(async path =>
        {
            if (!hasChanged && await _eventRepository.CountAsync(q => q.Stack(target.Id), o => o.ImmediateConsistency()) > 3)
            {
                hasChanged = true;
                if (areMissing)
                    await _eventRepository.RemoveAllAsync(q => q.Stack(target.Id), o => o.ImmediateConsistency());
                else
                    await _eventRepository.AddAsync(_eventData.GenerateEvent(duplicate.OrganizationId, duplicate.ProjectId, duplicate.Id), o => o.ImmediateConsistency());
            }

            return false;
        }, SlowMove);

        // Act
        await FixDuplicateStacksAsync(job);

        // Assert
        Assert.True(hasChanged);
        Assert.NotNull(await _stackRepository.GetByIdAsync(duplicate.Id));
    }

    [Fact]
    public async Task FixDuplicateStacks_OccurrencesArriveDuringTheMove_CountsThem()
    {
        // Arrange
        var (target, duplicate) = await AddDuplicateStacksAsync(duplicateEvents: 2, targetEvents: 3);
        var job = await CreateJobAsync(async path =>
        {
            if (IsMove(path))
            {
                foreach (var stack in new[] { target, duplicate })
                    await _stackRepository.IncrementEventCounterAsync(stack.OrganizationId, stack.ProjectId, stack.Id, stack.LastOccurrence, stack.LastOccurrence, 10);
            }

            return false;
        });

        // Act
        await FixDuplicateStacksAsync(job);

        // Assert
        Assert.Null(await _stackRepository.GetByIdAsync(duplicate.Id));
        var mergedStack = await _stackRepository.GetByIdAsync(target.Id);
        Assert.NotNull(mergedStack);
        Assert.Equal(25, mergedStack.TotalOccurrences);
    }

    [Fact]
    public async Task FixDuplicateStacks_MergeKeepsFailing_EndsAndKeepsTheDuplicate()
    {
        // Arrange
        var (target, duplicate) = await AddDuplicateStacksAsync();
        using var _ = _stackRepository.DocumentsSaving.AddHandler((_, _) => throw new InvalidOperationException("The stack cannot be saved"));

        // Act
        await FixDuplicateStacksAsync();

        // Assert
        Assert.Equal(2, (await _stackRepository.GetByIdsAsync([target.Id, duplicate.Id])).Count);
    }

    [Theory]
    [InlineData(PartialMove, false)]
    [InlineData("", true)]
    public async Task FixDuplicateStacks_PreviousRunFailed_CompletesTheMergeWithTheRightCount(string moveOptions, bool failSave)
    {
        // Arrange - A save fails when it contains the stack that is kept
        var (target, duplicate) = await AddDuplicateStacksAsync(duplicateEvents: 2, targetEvents: 3);
        var failedJob = await CreateJobAsync(_ => Task.FromResult(false), moveOptions);
        using (_stackRepository.DocumentsSaving.AddHandler((_, args) =>
        {
            if (failSave && args.Documents.Any(d => String.Equals(d.Value.Id, target.Id, StringComparison.Ordinal)))
                throw new InvalidOperationException("The stack cannot be saved");

            return Task.CompletedTask;
        }))
        {
            await FixDuplicateStacksAsync(failedJob);
        }

        await RefreshDataAsync();

        // Act
        await FixDuplicateStacksAsync();

        // Assert
        Assert.Null(await _stackRepository.GetByIdAsync(duplicate.Id));
        var mergedStack = await _stackRepository.GetByIdAsync(target.Id);
        Assert.NotNull(mergedStack);
        Assert.Equal(5, mergedStack.TotalOccurrences);
        Assert.Equal(5, await _eventRepository.CountAsync(q => q.Stack(target.Id), o => o.ImmediateConsistency()));
    }

    [Theory]
    [InlineData(false, 1, 0, 5, false)]
    [InlineData(false, 1, 1, 7, true)]
    [InlineData(false, 2, 1, 9, true)]
    [InlineData(true, 1, 0, 3, true)]
    [InlineData(true, 1, 1, 3, true)]
    public async Task FixDuplicateStacks_OneStackOfTheSaveIsRejected_MiscountsTheOccurrencesOfTheDuplicate(bool rejectTarget, int rejectedRuns, int otherRuns, int expectedOccurrences, bool isDuplicateDeleted)
    {
        // Arrange - This is an accepted limit. The right count is 5. Elasticsearch rejects a keyword of this length, but saves the other stack of the request
        var (target, duplicate) = await AddDuplicateStacksAsync(duplicateEvents: 2, targetEvents: 3);
        string rejectedId = rejectTarget ? target.Id : duplicate.Id;
        int remainingRejections = rejectedRuns;
        using var _ = _stackRepository.DocumentsSaving.AddHandler((_, args) =>
        {
            var rejectedStack = args.Documents.Select(d => d.Value).SingleOrDefault(s => String.Equals(s.Id, rejectedId, StringComparison.Ordinal));
            if (rejectedStack is not null && remainingRejections-- > 0)
                rejectedStack.DuplicateSignature = new string('a', 40000);

            return Task.CompletedTask;
        });

        // Act
        for (int run = 0; run < rejectedRuns + otherRuns; run++)
        {
            await FixDuplicateStacksAsync();
            await RefreshDataAsync();
        }

        // Assert
        var stacks = await _stackRepository.GetByIdsAsync([target.Id, duplicate.Id], o => o.IncludeSoftDeletes());
        var savedTarget = stacks.Single(s => String.Equals(s.Id, target.Id, StringComparison.Ordinal));
        var savedDuplicate = stacks.Single(s => String.Equals(s.Id, duplicate.Id, StringComparison.Ordinal));
        Assert.False(savedTarget.IsDeleted);
        Assert.Equal(expectedOccurrences, savedTarget.TotalOccurrences);
        Assert.Equal(isDuplicateDeleted, savedDuplicate.IsDeleted);
        Assert.Equal(2, savedDuplicate.TotalOccurrences);
        Assert.Equal(5, await _eventRepository.CountAsync(q => q.Stack(target.Id), o => o.ImmediateConsistency()));
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData(TestConstants.ProjectId + ":unknown")]
    public async Task FixDuplicateStacks_SignatureMatchesNoStacks_KeepsThemAndMergesTheOthers(string duplicateSignature)
    {
        // Arrange - The signatures are repaired during the first pass, because the job looks for duplicates until there are none
        var stacks = await AddStacksAsync(signatureHash: null, duplicateSignature);
        var (_, duplicate) = await AddDuplicateStacksAsync();
        using var _ = _stackRepository.DocumentsSaved.AddHandler(async (_, args) =>
        {
            if (!args.Documents.Any(d => String.Equals(d.Value.SignatureHash, duplicate.SignatureHash, StringComparison.Ordinal)))
                return;

            foreach (var stack in stacks)
                stack.DuplicateSignature = $"{stack.ProjectId}:{stack.SignatureHash}";

            await _stackRepository.SaveAsync(stacks, o => o.ImmediateConsistency());
        });

        // Act
        await FixDuplicateStacksAsync();

        // Assert
        Assert.Null(await _stackRepository.GetByIdAsync(duplicate.Id));
        Assert.Equal(2, (await _stackRepository.GetByIdsAsync(stacks.Select(s => s.Id).ToArray())).Count);
    }

    [Fact]
    public async Task RunAsync_AllOrphanTypes_CleansUpCorrectly()
    {
        // Arrange - Complex scenario: valid data, orphaned by stack, orphaned by project, orphaned by organization
        var organization1 = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId);
        await _organizationRepository.AddAsync(organization1, o => o.ImmediateConsistency());

        var project1 = _projectData.GenerateProject(id: TestConstants.ProjectId, organizationId: organization1.Id);
        await _projectRepository.AddAsync(project1, o => o.ImmediateConsistency());

        var validStack = _stackData.GenerateStack(id: TestConstants.StackId, organizationId: organization1.Id, projectId: project1.Id);
        await _stackRepository.AddAsync(validStack, o => o.ImmediateConsistency());

        // 100 valid events
        var validEvents = _eventData.GenerateEvents(100, organization1.Id, project1.Id, validStack.Id).ToList();

        // 25 orphaned by stack (stack doesn't exist)
        string fakeStack = ObjectId.GenerateNewId().ToString();
        var orphanedByStack = _eventData.GenerateEvents(25, organization1.Id, project1.Id, fakeStack).ToList();

        // 25 orphaned by project (project doesn't exist)
        string fakeProject = ObjectId.GenerateNewId().ToString();
        string fakeStack2 = ObjectId.GenerateNewId().ToString();
        var orphanedByProject = _eventData.GenerateEvents(25, organization1.Id, fakeProject, fakeStack2).ToList();

        // 25 orphaned by organization (organization doesn't exist)
        string fakeOrganizationId = ObjectId.GenerateNewId().ToString();
        string fakeProject2 = ObjectId.GenerateNewId().ToString();
        string fakeStack3 = ObjectId.GenerateNewId().ToString();
        var orphanedByOrganization = _eventData.GenerateEvents(25, fakeOrganizationId, fakeProject2, fakeStack3).ToList();

        await _eventRepository.AddAsync(validEvents.Concat(orphanedByStack).Concat(orphanedByProject).Concat(orphanedByOrganization), o => o.ImmediateConsistency());

        var totalBefore = await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency());
        Assert.Equal(175, totalBefore);

        // Act
        await _job.RunAsync(TestCancellationToken);

        // Assert - Only 100 valid events remain
        var totalAfter = await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency());
        Assert.Equal(100, totalAfter);
    }

    [Fact]
    public async Task RunAsync_NoOrphans_PreservesEverything()
    {
        // Arrange - Two complete tenants, no orphans anywhere
        var organization1 = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId);
        var organization2 = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId2);
        await _organizationRepository.AddAsync([organization1, organization2], o => o.ImmediateConsistency());

        var project1 = _projectData.GenerateProject(id: TestConstants.ProjectId, organizationId: organization1.Id);
        var project2 = _projectData.GenerateProject(generateId: true, organizationId: organization2.Id);
        await _projectRepository.AddAsync([project1, project2], o => o.ImmediateConsistency());

        var stack1 = _stackData.GenerateStack(id: TestConstants.StackId, organizationId: organization1.Id, projectId: project1.Id);
        var stack2 = _stackData.GenerateStack(generateId: true, organizationId: organization2.Id, projectId: project2.Id);
        await _stackRepository.AddAsync([stack1, stack2], o => o.ImmediateConsistency());

        var events1 = _eventData.GenerateEvents(200, organization1.Id, project1.Id, stack1.Id).ToList();
        var events2 = _eventData.GenerateEvents(200, organization2.Id, project2.Id, stack2.Id).ToList();
        await _eventRepository.AddAsync(events1.Concat(events2), o => o.ImmediateConsistency());

        // Act
        await _job.RunAsync(TestCancellationToken);

        // Assert - All 400 events preserved
        var totalAfter = await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency());
        Assert.Equal(400, totalAfter);
    }

    [Fact]
    public async Task RunAsync_EmptyDatabase_CompletesWithoutError()
    {
        // Arrange - nothing

        // Act & Assert - should not throw
        await _job.RunAsync(TestCancellationToken);

        var totalAfter = await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency());
        Assert.Equal(0, totalAfter);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public async Task RunAsync_SearchRejected_KeepsValidEvents(int rejectedSearch)
    {
        // Arrange - Each type of parent takes two searches, and the last one is for duplicate stacks
        await AddValidEventsAsync(3);
        int searches = 0;
        var job = await CreateJobAsync(path => Task.FromResult(path.EndsWith("/_search", StringComparison.Ordinal) && ++searches == rejectedSearch));

        // Act
        await job.RunAsync(TestCancellationToken);

        // Assert
        Assert.True(searches >= rejectedSearch, $"The job sent {searches} searches");
        Assert.Equal(3, await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency()));
    }

    [Theory]
    [InlineData(nameof(Stack), false)]
    [InlineData(nameof(Project), false)]
    [InlineData(nameof(Project), true)]
    [InlineData(nameof(Organization), false)]
    [InlineData(nameof(Organization), true)]
    public async Task RunAsync_OneParentGone_DeletesOnlyItsEvents(string parentType, bool isSoftDeleted)
    {
        // Arrange - The other two parents exist, so only the cleanup of this type can delete the events
        var stack = await AddValidEventsAsync(3);
        string parentId = ObjectId.GenerateNewId().ToString();
        if (isSoftDeleted)
            await AddSoftDeletedParentAsync(parentType, parentId, stack);

        var orphanedEvents = _eventData.GenerateEvents(2, stack.OrganizationId, stack.ProjectId, stack.Id).ToList();
        foreach (var orphanedEvent in orphanedEvents)
        {
            orphanedEvent.StackId = parentType is nameof(Stack) ? parentId : stack.Id;
            orphanedEvent.ProjectId = parentType is nameof(Project) ? parentId : stack.ProjectId;
            orphanedEvent.OrganizationId = parentType is nameof(Organization) ? parentId : stack.OrganizationId;
        }

        await _eventRepository.AddAsync(orphanedEvents, o => o.ImmediateConsistency());

        // Act
        var result = await _job.RunAsync(TestCancellationToken);

        // Assert
        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(3, await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency()));
        Assert.Empty(await _eventRepository.GetByIdsAsync(orphanedEvents.Select(e => e.Id).ToArray()));
    }

    [Fact]
    public async Task RunAsync_EmptyParentIds_DeletesOnlyTheirEvents()
    {
        // Arrange - An empty ID cannot be the ID of a parent
        var stack = await AddValidEventsAsync(3);
        PersistentEvent[] orphanedEvents =
        [
            _eventData.GenerateEvent(stack.OrganizationId, stack.ProjectId, stack.Id),
            _eventData.GenerateEvent(stack.OrganizationId, stack.ProjectId, stack.Id),
            _eventData.GenerateEvent(stack.OrganizationId, stack.ProjectId, stack.Id)
        ];
        orphanedEvents[0].StackId = String.Empty;
        orphanedEvents[1].ProjectId = String.Empty;
        orphanedEvents[2].OrganizationId = String.Empty;
        await _eventRepository.AddAsync(orphanedEvents, o => o.SkipValidation().ImmediateConsistency());

        // Act
        var result = await _job.RunAsync(TestCancellationToken);

        // Assert
        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(3, await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency()));
    }

    [Fact]
    public async Task CheckHealthAsync_NeverRun_ReturnsHealthy()
    {
        // Arrange - The registered job is shared with the other tests, which run it
        var serviceProvider = GetService<IServiceProvider>();
        var job = ActivatorUtilities.CreateInstance<CleanupOrphanedDataJob>(serviceProvider);

        // Act
        var result = await job.CheckHealthAsync(new HealthCheckContext(), TestCancellationToken);

        // Assert
        Assert.Equal(HealthStatus.Healthy, result.Status);
    }

    [Theory]
    [InlineData(65, HealthStatus.Healthy)]
    [InlineData(66, HealthStatus.Unhealthy)]
    public async Task CheckHealthAsync_AfterRun_DependsOnTheTimeSinceTheRun(int minutesSinceRun, HealthStatus expectedStatus)
    {
        // Arrange
        await AddValidEventsAsync(1);
        TimeProvider.Advance(TimeSpan.Zero);
        await _job.RunAsync(TestCancellationToken);
        TimeProvider.Advance(TimeSpan.FromMinutes(minutesSinceRun));

        // Act
        var result = await _job.CheckHealthAsync(new HealthCheckContext(), TestCancellationToken);

        // Assert
        Assert.Equal(expectedStatus, result.Status);
    }

    /// <summary>
    /// Creates a job that calls <paramref name="shouldRejectAsync"/> with the path of each request before Elasticsearch gets it.
    /// Elasticsearch gets <paramref name="moveOptions"/> with the request that moves events.
    /// </summary>
    private async Task<CleanupOrphanedDataJob> CreateJobAsync(Func<string, Task<bool>> shouldRejectAsync, string moveOptions = "")
    {
        var client = new HttpClient { BaseAddress = _elasticConfiguration.Client.ElasticsearchClientSettings.NodePool.Nodes.First().Uri };
        _disposables.Add(client);
        var proxy = WebApplication.CreateSlimBuilder().Build();
        proxy.Urls.Add("http://127.0.0.1:0");
        proxy.Run(async context =>
        {
            if (await shouldRejectAsync(context.Request.Path.Value!))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            string query = context.Request.QueryString.ToString();
            if (IsMove(context.Request.Path.Value!))
                query += moveOptions;

            using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), $"{context.Request.Path}{query}") { Content = new StreamContent(context.Request.Body) };
            foreach (var header in context.Request.Headers.Where(h => h.Key.StartsWith("Content-", StringComparison.OrdinalIgnoreCase)))
                request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
            request.Headers.TryAddWithoutValidation("Accept", context.Request.Headers.Accept.ToArray());

            using var response = await client.SendAsync(request, context.RequestAborted);
            context.Response.StatusCode = (int)response.StatusCode;
            context.Response.ContentType = response.Content.Headers.ContentType?.ToString();
            context.Response.Headers["X-Elastic-Product"] = "Elasticsearch";
            await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
        });
        _disposables.Add(proxy);
        await proxy.StartAsync(TestCancellationToken);

        var configuration = GetService<IConfiguration>();
        var workItemQueue = GetService<IQueue<WorkItemData>>();
        var cacheClient = GetService<ICacheClient>();
        var messageBus = GetService<IMessageBus>();
        var serviceProvider = GetService<IServiceProvider>();
        var serializer = GetService<ITextSerializer>();
        var lockProvider = GetService<ILockProvider>();
        var resiliencePolicyProvider = GetService<IResiliencePolicyProvider>();

        var appOptions = AppOptions.ReadFromConfiguration(configuration);
        appOptions.ElasticsearchOptions.ServerUrl = proxy.Urls.Single();
        var elasticConfiguration = new ExceptionlessElasticConfiguration(
            appOptions,
            workItemQueue,
            cacheClient,
            messageBus,
            serviceProvider,
            serializer,
            TimeProvider,
            resiliencePolicyProvider,
            Log);
        _disposables.Add(elasticConfiguration);

        return new CleanupOrphanedDataJob(
            elasticConfiguration,
            _stackRepository,
            _projectRepository,
            _organizationRepository,
            _eventRepository,
            cacheClient,
            lockProvider,
            TimeProvider,
            resiliencePolicyProvider,
            Log);
    }

    private static bool IsMove(string path) => path.EndsWith("/_update_by_query", StringComparison.Ordinal);

    // The time limit turns an endless retry of the same duplicate into a failure.
    private Task FixDuplicateStacksAsync(CleanupOrphanedDataJob? job = null) => (job ?? _job).FixDuplicateStacks(new JobContext(TestCancellationToken)).WaitAsync(TimeSpan.FromSeconds(30), TestCancellationToken);

    private async Task<Stack> AddValidEventsAsync(int count)
    {
        var organization = await _organizationRepository.AddAsync(_organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId), o => o.ImmediateConsistency());
        var project = await _projectRepository.AddAsync(_projectData.GenerateProject(id: TestConstants.ProjectId, organizationId: organization.Id), o => o.ImmediateConsistency());
        var stack = await _stackRepository.AddAsync(_stackData.GenerateStack(id: TestConstants.StackId, organizationId: organization.Id, projectId: project.Id, totalOccurrences: count), o => o.ImmediateConsistency());
        await _eventRepository.AddAsync(_eventData.GenerateEvents(count, organization.Id, project.Id, stack.Id), o => o.ImmediateConsistency());

        return stack;
    }

    private async Task AddSoftDeletedParentAsync(string parentType, string id, Stack stack)
    {
        switch (parentType)
        {
            case nameof(Project):
                var deletedProject = _projectData.GenerateProject(id: id, organizationId: stack.OrganizationId);
                deletedProject.IsDeleted = true;
                await _projectRepository.AddAsync(deletedProject, o => o.ImmediateConsistency());
                break;
            case nameof(Organization):
                var deletedOrganization = _organizationData.GenerateOrganization(_billingManager, _plans, id: id);
                deletedOrganization.IsDeleted = true;
                await _organizationRepository.AddAsync(deletedOrganization, o => o.ImmediateConsistency());
                break;
        }
    }

    /// <summary>Adds two stacks with the same signature. The one with the most events is the one that is kept.</summary>
    private async Task<(Stack Target, Stack Duplicate)> AddDuplicateStacksAsync(int duplicateEvents = 1, int targetEvents = 2)
    {
        var duplicate = await AddValidEventsAsync(duplicateEvents);
        var target = await _stackRepository.AddAsync(_stackData.GenerateStack(generateId: true, organizationId: duplicate.OrganizationId, projectId: duplicate.ProjectId, totalOccurrences: targetEvents, signatureHash: duplicate.SignatureHash), o => o.ImmediateConsistency());
        await _eventRepository.AddAsync(_eventData.GenerateEvents(targetEvents, target.OrganizationId, target.ProjectId, target.Id), o => o.ImmediateConsistency());

        return (target, duplicate);
    }

    private async Task<Stack[]> AddStacksAsync(string? signatureHash, string? duplicateSignature = null)
    {
        Stack[] stacks =
        [
            _stackData.GenerateStack(generateId: true, projectId: TestConstants.ProjectId, signatureHash: signatureHash),
            _stackData.GenerateStack(generateId: true, projectId: TestConstants.ProjectId, signatureHash: signatureHash)
        ];
        foreach (var stack in stacks)
            stack.DuplicateSignature = duplicateSignature ?? stack.DuplicateSignature;

        await _stackRepository.AddAsync(stacks, o => o.ImmediateConsistency());
        return stacks;
    }
}
