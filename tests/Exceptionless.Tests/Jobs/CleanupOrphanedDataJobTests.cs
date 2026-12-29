using Elastic.Clients.Elasticsearch;
using Exceptionless.Core;
using Exceptionless.Core.Billing;
using Exceptionless.Core.Jobs;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Repositories.Configuration;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Foundatio.Jobs;
using Foundatio.Lock;
using Foundatio.Messaging;
using Foundatio.Queues;
using Foundatio.Repositories;
using Foundatio.Repositories.Elasticsearch.Extensions;
using Foundatio.Repositories.Exceptions;
using Foundatio.Repositories.Utility;
using Foundatio.Resilience;
using Foundatio.Serializer;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;
using HealthStatus = Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus;

namespace Exceptionless.Tests.Jobs;

public class CleanupOrphanedDataJobTests : IntegrationTestsBase
{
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
        // Half of the stacks are missing, which is the largest share that does not stop the job.
        var organization = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId);
        await _organizationRepository.AddAsync(organization, o => o.ImmediateConsistency());

        var project = _projectData.GenerateProject(id: TestConstants.ProjectId, organizationId: organization.Id);
        await _projectRepository.AddAsync(project, o => o.ImmediateConsistency());

        var stacks = Enumerable.Range(0, 501).Select(_ => _stackData.GenerateStack(generateId: true, organizationId: organization.Id, projectId: project.Id)).ToList();
        await _stackRepository.AddAsync(stacks, o => o.ImmediateConsistency());

        // One valid event for each existing stack.
        await _eventRepository.AddAsync(stacks.Select(s => _eventData.GenerateEvent(organization.Id, project.Id, s.Id)), o => o.ImmediateConsistency());

        // Each orphan has a distinct missing stack ID.
        // An ID holds whole seconds, so one created in the same second as the index would count as older than it
        var orphanedEvents = _eventData.GenerateEvents(501, organization.Id, project.Id).ToList();
        orphanedEvents.ForEach(e => e.StackId = ObjectId.GenerateNewId(DateTime.UtcNow.AddHours(1)).ToString());
        await _eventRepository.AddAsync(orphanedEvents, o => o.ImmediateConsistency());

        var totalBefore = await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency());
        Assert.Equal(1002, totalBefore);

        // Act
        await _job.RunAsync(TestCancellationToken);

        // Assert - Only the valid events remain after all partitions.
        var totalAfter = await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency());
        Assert.Equal(501, totalAfter);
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
        var orphanedEvents = Enumerable.Range(0, 10)
            .SelectMany(_ => _eventData.GenerateEvents(10, organization1.Id, project1.Id, ObjectId.GenerateNewId().ToString())).ToList();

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

        // All events should now reference the surviving stack
        var allEvents = await _eventRepository.GetAllAsync();
        Assert.Equal(10, allEvents.Total);
        Assert.All(allEvents.Documents, e => Assert.Equal(activeStacks[0].Id, e.StackId));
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

    [Fact]
    public async Task FixDuplicateStacks_EventsCannotBeMoved_KeepsTheDuplicateAndStops()
    {
        // Arrange
        var (_, duplicate) = await AddDuplicateStacksAsync();
        string indexes = $"{_elasticConfiguration.Events.VersionedName}-*";
        await _elasticConfiguration.Client.Indices.PutSettingsAsync<PersistentEvent>(indexes, s => s.Settings(i => i.Blocks(b => b.Write(true))), TestCancellationToken);

        // Act
        try
        {
            await FixDuplicateStacksAsync();
        }
        finally
        {
            await _elasticConfiguration.Client.Indices.PutSettingsAsync<PersistentEvent>(indexes, s => s.Settings(i => i.Blocks(b => b.Write(false))), TestCancellationToken);
        }

        // Assert
        Assert.NotNull(await _stackRepository.GetByIdAsync(duplicate.Id));
        Assert.Equal(1, await _eventRepository.CountAsync(q => q.Stack(duplicate.Id), o => o.ImmediateConsistency()));
    }

    [Fact]
    public async Task FixDuplicateStacks_EventCountIncomplete_KeepsTheDuplicate()
    {
        // Arrange - An index that cannot be searched by stack fails its shard while the others find no event on the duplicate
        var (_, duplicate) = await AddDuplicateStacksAsync(duplicateEvents: 0);
        string brokenIndex = $"{_elasticConfiguration.Events.VersionedName}-broken";
        var client = _elasticConfiguration.Client;
        await client.Indices.CreateAsync(brokenIndex, c => c.Mappings(m => m.Properties<PersistentEvent>(p => p.Date(e => e.StackId))), TestCancellationToken);

        // Act
        try
        {
            await FixDuplicateStacksAsync();
        }
        finally
        {
            await client.Indices.DeleteAsync(brokenIndex, TestCancellationToken);
        }

        // Assert
        Assert.NotNull(await _stackRepository.GetByIdAsync(duplicate.Id));
    }

    [Fact]
    public async Task FixDuplicateStacks_MoveTakesMinutes_RenewsTheLockUntilItCompletes()
    {
        // Arrange - Elasticsearch moves one event per second, while the clock of the job runs much faster
        var (target, duplicate) = await AddDuplicateStacksAsync(duplicateEvents: 3, targetEvents: 4);
        var lockProvider = GetService<ILockProvider>();
        var job = await CreateJobAsync(_ => Task.FromResult(false), slowMove: true);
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
    public async Task FixDuplicateStacks_EventsKeepArriving_MovesThemAll()
    {
        // Arrange - One event arrives while the others are moved, one just before the duplicate is deleted
        var (target, duplicate) = await AddDuplicateStacksAsync(duplicateEvents: 2, targetEvents: 3);
        bool addedDuringMove = false;
        bool addedBeforeDelete = false;
        Task AddEventAsync() => _eventRepository.AddAsync(_eventData.GenerateEvent(duplicate.OrganizationId, duplicate.ProjectId, duplicate.Id));
        var job = await CreateJobAsync(async path =>
        {
            if (!addedDuringMove && path.StartsWith("/_tasks/", StringComparison.Ordinal))
            {
                addedDuringMove = true;
                await AddEventAsync();
            }

            return false;
        });
        using var _ = _stackRepository.DocumentsSaving.AddHandler(async (_, _) =>
        {
            if (!addedBeforeDelete)
            {
                addedBeforeDelete = true;
                await AddEventAsync();
            }
        });

        // Act
        await job.FixDuplicateStacks(new JobContext(TestCancellationToken));

        // Assert
        Assert.True(addedDuringMove && addedBeforeDelete);
        Assert.Null(await _stackRepository.GetByIdAsync(duplicate.Id));
        Assert.Equal(7, await _eventRepository.CountAsync(q => q.Stack(target.Id), o => o.ImmediateConsistency()));
    }

    [Fact]
    public async Task FixDuplicateStacks_SaveFailsAfterDeletingTheDuplicate_MovesItsRemainingEvents()
    {
        // Arrange - An event arrives just before the duplicate is deleted, and the save then fails as it would without a cache
        var (target, duplicate) = await AddDuplicateStacksAsync(duplicateEvents: 2, targetEvents: 3);
        using var _ = _stackRepository.DocumentsSaved.AddHandler(async (_, args) =>
        {
            if (!args.Documents.Any(d => String.Equals(d.Value.Id, duplicate.Id, StringComparison.Ordinal)))
                return;

            await _eventRepository.AddAsync(_eventData.GenerateEvent(duplicate.OrganizationId, duplicate.ProjectId, duplicate.Id));
            throw new InvalidOperationException("The cache is unavailable");
        });

        // Act
        await FixDuplicateStacksAsync();

        // Assert
        Assert.Null(await _stackRepository.GetByIdAsync(duplicate.Id));
        Assert.Equal(6, await _eventRepository.CountAsync(q => q.Stack(target.Id), o => o.ImmediateConsistency()));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task RunAsync_LastMoveFailedInEarlierRuns_KeepsTheEventsAndCompletesTheMerge(int failedRuns)
    {
        // Arrange - In each failed run, an event arrives just before the duplicate is deleted, and Elasticsearch rejects the move that follows
        var (target, duplicate) = await AddDuplicateStacksAsync();
        await SetOccurrencesAsync(target, 10);
        await SetOccurrencesAsync(duplicate, 3);
        int moves = 0;
        var failingJob = await CreateJobAsync(path => Task.FromResult(path.EndsWith("/_update_by_query", StringComparison.Ordinal) && ++moves % 2 is 0));
        using (_stackRepository.DocumentsSaving.AddHandler(async (_, args) =>
        {
            if (args.Documents.Any(d => String.Equals(d.Value.Id, duplicate.Id, StringComparison.Ordinal)))
                await _eventRepository.AddAsync(_eventData.GenerateEvent(duplicate.OrganizationId, duplicate.ProjectId, duplicate.Id));
        }))
        {
            for (int run = 0; run < failedRuns; run++)
                await failingJob.RunAsync(TestCancellationToken);
        }

        // Act
        await RunJobAsync();

        // Assert
        Assert.Equal(failedRuns * 2, moves);
        Assert.Equal(3 + failedRuns, await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency()));
        Assert.Equal(3 + failedRuns, await _eventRepository.CountAsync(q => q.Stack(target.Id), o => o.ImmediateConsistency()));
        Assert.Equal(13, (await _stackRepository.GetByIdAsync(target.Id))!.TotalOccurrences);
        Assert.Null(await _stackRepository.GetByIdAsync(duplicate.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_MergeInterruptedBeforeTheLastMove_MovesTheEventOnce(bool runCleanupDataFirst)
    {
        // Arrange - The state after a process exits between the delete of the duplicate and the last move
        var (target, duplicate) = await AddDuplicateStacksAsync();
        target.MergedOccurrences = new Dictionary<string, int> { [duplicate.Id] = 1 };
        await SetOccurrencesAsync(target, 3);
        duplicate.IsDeleted = true;
        await SetOccurrencesAsync(duplicate, 1);

        // The repository hides a stack for 30 seconds after its delete, which is over by the next run
        var cacheClient = GetService<ICacheClient>();
        await cacheClient.RemoveByPrefixAsync(nameof(Stack));
        var cleanupDataJob = GetService<CleanupDataJob>();
        IJob[] jobs = runCleanupDataFirst ? [cleanupDataJob, _job] : [_job, cleanupDataJob];

        // Act - The second run must keep the event and remove the duplicate, which has no events left
        foreach (var job in jobs.Concat([cleanupDataJob, _job]))
            await job.RunAsync(TestCancellationToken);

        // Assert
        Assert.Equal(3, await _eventRepository.CountAsync(q => q.Stack(target.Id), o => o.ImmediateConsistency()));
        Assert.Equal(3, await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency()));
        Assert.Equal(3, (await _stackRepository.GetByIdAsync(target.Id))!.TotalOccurrences);
        Assert.Null(await _stackRepository.GetByIdAsync(duplicate.Id, o => o.IncludeSoftDeletes()));
    }

    [Fact]
    public async Task RunAsync_MergedInSeveralSteps_MovesTheEventsAndCountsEachOccurrenceOnce()
    {
        // Arrange - The first duplicate was merged into the second one, and its last event was not moved
        var (target, second) = await AddDuplicateStacksAsync(duplicateEvents: 1, targetEvents: 3);
        var first = await _stackRepository.AddAsync(_stackData.GenerateStack(generateId: true, organizationId: target.OrganizationId, projectId: target.ProjectId, signatureHash: target.SignatureHash), o => o.ImmediateConsistency());
        await _eventRepository.AddAsync(_eventData.GenerateEvent(first.OrganizationId, first.ProjectId, first.Id), o => o.ImmediateConsistency());
        await SetOccurrencesAsync(target, 10);
        second.MergedOccurrences = new Dictionary<string, int> { [first.Id] = 3 };
        await SetOccurrencesAsync(second, 5);
        first.IsDeleted = true;
        await SetOccurrencesAsync(first, 3);
        await FixDuplicateStacksAsync();

        // Act
        await RunJobAsync();

        // Assert
        Assert.Equal(5, await _eventRepository.CountAsync(q => q.Stack(target.Id), o => o.ImmediateConsistency()));
        Assert.Equal(15, (await _stackRepository.GetByIdAsync(target.Id))!.TotalOccurrences);
        Assert.Null(await _stackRepository.GetByIdAsync(second.Id));
        Assert.Null(await _stackRepository.GetByIdAsync(first.Id));
    }

    [Theory]
    [InlineData(false, 0, 13)]
    [InlineData(false, 2, 15)]
    [InlineData(true, 0, 13)]
    public async Task FixDuplicateStacks_RetryAfterPartialSave_CountsEachOccurrenceOnce(bool rejectTarget, int occurrencesBeforeRetry, int expectedOccurrences)
    {
        // Arrange - Elasticsearch accepts one stack and rejects the other, because its signature is too long for a keyword
        var (target, duplicate) = await AddDuplicateStacksAsync();
        await SetOccurrencesAsync(target, 10);
        await SetOccurrencesAsync(duplicate, 3);
        string rejectedId = rejectTarget ? target.Id : duplicate.Id;
        using (_stackRepository.DocumentsSaving.AddHandler((_, args) =>
        {
            foreach (var document in args.Documents.Where(d => String.Equals(d.Value.Id, rejectedId, StringComparison.Ordinal)))
                document.Value.DuplicateSignature = new string('x', 40000);

            return Task.CompletedTask;
        }))
        {
            await FixDuplicateStacksAsync();
        }

        int occurrencesAfterPartialSave = (await _stackRepository.GetByIdAsync(target.Id))!.TotalOccurrences;
        bool duplicateKept = await _stackRepository.GetByIdAsync(duplicate.Id) is not null;
        if (occurrencesBeforeRetry > 0)
            await _stackRepository.IncrementEventCounterAsync(duplicate.OrganizationId, duplicate.ProjectId, duplicate.Id, DateTime.UtcNow, DateTime.UtcNow, occurrencesBeforeRetry);

        // Act
        await FixDuplicateStacksAsync();

        // Assert
        Assert.Equal(rejectTarget ? 10 : 13, occurrencesAfterPartialSave);
        Assert.True(duplicateKept);
        Assert.Equal(expectedOccurrences, (await _stackRepository.GetByIdAsync(target.Id))!.TotalOccurrences);
        Assert.Null(await _stackRepository.GetByIdAsync(duplicate.Id));
        Assert.Equal(3, await _eventRepository.CountAsync(q => q.Stack(target.Id), o => o.ImmediateConsistency()));
    }

    [Fact]
    public async Task FixDuplicateStacks_EarlierTargetBecomesTheDuplicate_CountsEachOccurrenceOnce()
    {
        // Arrange - The duplicate already got 3 occurrences of the target, but the target now has more events
        var (target, duplicate) = await AddDuplicateStacksAsync();
        await SetOccurrencesAsync(target, 3);
        duplicate.MergedOccurrences = new Dictionary<string, int> { [target.Id] = 3 };
        await SetOccurrencesAsync(duplicate, 13);

        // Act
        await FixDuplicateStacksAsync();

        // Assert
        Assert.Equal(13, (await _stackRepository.GetByIdAsync(target.Id))!.TotalOccurrences);
        Assert.Null(await _stackRepository.GetByIdAsync(duplicate.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FixDuplicateStacks_DeletedDuringMove_KeepsTheTargetUnlessAllWereDeleted(bool deleteAll)
    {
        // Arrange
        var (target, duplicate) = await AddDuplicateStacksAsync();
        var job = await CreateJobAsync(async path =>
        {
            if (path.StartsWith("/_tasks/", StringComparison.Ordinal))
                await _stackRepository.SoftDeleteAsync(deleteAll ? [target, duplicate] : [target]);

            return false;
        });

        // Act
        await job.FixDuplicateStacks(new JobContext(TestCancellationToken));

        // Assert
        Assert.Equal(deleteAll, await _stackRepository.GetByIdAsync(target.Id) is null);
        Assert.Null(await _stackRepository.GetByIdAsync(duplicate.Id));
        Assert.Equal(3, await _eventRepository.CountAsync(q => q.Stack(target.Id), o => o.ImmediateConsistency()));
    }

    [Fact]
    public async Task FixDuplicateStacks_TargetCannotBeSaved_KeepsTheDuplicate()
    {
        // Arrange
        var (target, duplicate) = await AddDuplicateStacksAsync();
        target.Tags.Add(new string('t', 256));
        await _stackRepository.SaveAsync(target, o => o.ImmediateConsistency().SkipValidation());

        // Act
        await FixDuplicateStacksAsync();

        // Assert
        Assert.NotNull(await _stackRepository.GetByIdAsync(duplicate.Id));
    }

    [Fact]
    public async Task FixDuplicateStacks_SearchRejected_FailsTheJob()
    {
        // Arrange
        await AddDuplicateStacksAsync();
        var job = await CreateJobAsync(path => Task.FromResult(String.Equals(path, $"/{_elasticConfiguration.Stacks.VersionedName}/_search", StringComparison.Ordinal)));

        // Act
        var exception = await Record.ExceptionAsync(async () => await job.RunAsync(TestCancellationToken));

        // Assert
        Assert.IsType<DocumentException>(exception);
        Assert.Contains("duplicate stacks", exception.Message);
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
    [InlineData(nameof(Stack))]
    [InlineData(nameof(Project))]
    [InlineData(nameof(Organization))]
    public async Task RunAsync_ParentIndexRecreatedEmpty_KeepsEveryEvent(string parentType)
    {
        // Arrange - The orphan of a missing stack must be kept too, because a stopped run deletes nothing
        await AddValidEventsAsync(5);
        await AddOrphanedEventsAsync(1);
        await RemoveAllParentsAsync(parentType);

        // Act
        var exception = await Record.ExceptionAsync(RunJobAsync);

        // Assert
        Assert.Equal(6, await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency()));
        Assert.IsType<DocumentException>(exception);
        Assert.Contains($"{parentType} index holds no documents", exception.Message);
    }

    [Theory]
    [InlineData(10, 1)]
    [InlineData(11, 12)]
    public async Task RunAsync_MostStacksMissing_StopsOnlyAboveTheLimit(int missingStacks, int expectedEvents)
    {
        // Arrange - New events create new stacks, so a stack index that was recreated empty soon holds documents again
        await AddValidEventsAsync(1);
        for (int i = 0; i < missingStacks; i++)
            await AddOrphanedEventsAsync(1);

        // Act
        var result = await _job.TryRunAsync(TestCancellationToken);

        // Assert
        Assert.Equal(expectedEvents, await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency()));
        bool stopped = expectedEvents > 1;
        Assert.Equal(!stopped, result.IsSuccess);
        Assert.Equal(stopped, result.Message?.Contains("11 of the 12 Stack documents") ?? false);
    }

    [Theory]
    [InlineData(0, 1440, 24)]
    [InlineData(1, 1440, 13)]
    [InlineData(0, 30, 24)]
    [InlineData(1, 30, 25)]
    public async Task RunAsync_AsManyNewStacksAsLostStacks_StopsUnlessAnOlderStackIsLeft(int olderStacks, int minutesBeforeIndex, int expectedEvents)
    {
        // Arrange - An older stack proves that the index was not recreated empty, unless it is so recent that clocks that differ could explain it
        await AddValidEventsAsync(0);
        await _stackRepository.RemoveAllAsync(o => o.ImmediateConsistency());
        var settings = await _elasticConfiguration.Client.Indices.GetSettingsAsync(r => r.Indices(_elasticConfiguration.Stacks.Name), TestCancellationToken);
        _logger.LogRequest(settings);
        var indexSettings = settings.Settings.Values.Single().Settings!;
        var beforeIndexUtc = (indexSettings.Index ?? indexSettings).CreationDate!.Value.UtcDateTime.AddMinutes(-minutesBeforeIndex);
        var stacks = Enumerable.Range(0, 12 + olderStacks)
            .Select(i => i < olderStacks ? ObjectId.GenerateNewId(beforeIndexUtc) : ObjectId.GenerateNewId())
            .Select(id => _stackData.GenerateStack(id: id.ToString(), organizationId: TestConstants.OrganizationId, projectId: TestConstants.ProjectId)).ToList();
        await _stackRepository.AddAsync(stacks, o => o.ImmediateConsistency());
        var stackIds = stacks.Select(s => s.Id).Concat(Enumerable.Range(0, 12).Select(_ => ObjectId.GenerateNewId(beforeIndexUtc).ToString()));
        await _eventRepository.AddAsync(stackIds.Select(id => _eventData.GenerateEvent(TestConstants.OrganizationId, TestConstants.ProjectId, id)), o => o.ImmediateConsistency());

        // Act
        var result = await _job.TryRunAsync(TestCancellationToken);

        // Assert
        Assert.Equal(expectedEvents, await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency()));
        Assert.Equal(expectedEvents is 13, result.IsSuccess);
    }

    [Theory]
    [InlineData(nameof(Organization), 1, false)]
    [InlineData(nameof(Organization), 10, false)]
    [InlineData(nameof(Organization), 10, true)]
    [InlineData(nameof(Project), 1, false)]
    [InlineData(nameof(Project), 10, false)]
    [InlineData(nameof(Project), 10, true)]
    public async Task RunAsync_FewOldParentsMissing_StopsUnlessAnOlderOneIsLeft(string parentType, int missingParents, bool olderParentLeft)
    {
        // Arrange - The parent that is left has one event, and each missing one has five
        var beforeIndexUtc = DateTime.UtcNow.AddDays(-1);
        string parentId = (olderParentLeft ? ObjectId.GenerateNewId(beforeIndexUtc) : ObjectId.GenerateNewId()).ToString();
        bool missingOrganizations = parentType is nameof(Organization);
        var organization = await _organizationRepository.AddAsync(_organizationData.GenerateOrganization(_billingManager, _plans, id: missingOrganizations ? parentId : ObjectId.GenerateNewId().ToString()), o => o.ImmediateConsistency());
        var project = await _projectRepository.AddAsync(_projectData.GenerateProject(id: missingOrganizations ? ObjectId.GenerateNewId().ToString() : parentId, organizationId: organization.Id), o => o.ImmediateConsistency());
        var stack = await _stackRepository.AddAsync(_stackData.GenerateStack(generateId: true, organizationId: organization.Id, projectId: project.Id), o => o.ImmediateConsistency());
        var events = _eventData.GenerateEvents(1, organization.Id, project.Id, stack.Id).ToList();
        for (int i = 0; i < missingParents; i++)
        {
            string organizationId = missingOrganizations ? ObjectId.GenerateNewId(beforeIndexUtc).ToString() : organization.Id;
            events.AddRange(_eventData.GenerateEvents(5, organizationId, ObjectId.GenerateNewId(beforeIndexUtc).ToString(), ObjectId.GenerateNewId(beforeIndexUtc).ToString()));
        }
        await _eventRepository.AddAsync(events, o => o.ImmediateConsistency());

        // Act
        var result = await _job.TryRunAsync(TestCancellationToken);

        // Assert
        Assert.Equal(olderParentLeft ? 1 : events.Count, await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency()));
        Assert.Equal(olderParentLeft, result.IsSuccess);
        Assert.Equal(!olderParentLeft, result.Message?.Contains($"{missingParents} {parentType} documents") ?? false);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_LargerParentRemoved_DeletesOnlyItsEvents(bool keepOrganization)
    {
        // Arrange - The removed organization or project had most of the stacks of this small install
        await AddValidEventsAsync(5);
        string organizationId = keepOrganization ? TestConstants.OrganizationId : ObjectId.GenerateNewId().ToString();
        string removedProjectId = ObjectId.GenerateNewId().ToString();
        var orphanedEvents = _eventData.GenerateEvents(20, organizationId).ToList();
        orphanedEvents.ForEach(e =>
        {
            e.ProjectId = keepOrganization ? removedProjectId : ObjectId.GenerateNewId().ToString();
            e.StackId = ObjectId.GenerateNewId().ToString();
        });
        await _eventRepository.AddAsync(orphanedEvents, o => o.ImmediateConsistency());

        // Act
        await RunJobAsync();

        // Assert
        var remaining = await _eventRepository.GetAllAsync(o => o.IncludeSoftDeletes().ImmediateConsistency().PageLimit(100));
        Assert.Equal(5, remaining.Total);
        Assert.All(remaining.Documents, e => Assert.Equal(TestConstants.ProjectId, e.ProjectId));
    }

    [Fact]
    public async Task RunAsync_MostStacksSoftDeleted_DeletesTheirEvents()
    {
        // Arrange - A user can delete most stacks at once, and the documents that say so are still in the index
        var stack = await AddValidEventsAsync(1);
        var deletedStacks = Enumerable.Range(0, 11).Select(_ => _stackData.GenerateStack(generateId: true, organizationId: stack.OrganizationId, projectId: stack.ProjectId)).ToList();
        deletedStacks.ForEach(s => s.IsDeleted = true);
        await _stackRepository.AddAsync(deletedStacks, o => o.ImmediateConsistency());
        await _eventRepository.AddAsync(deletedStacks.Select(s => _eventData.GenerateEvent(s.OrganizationId, s.ProjectId, s.Id)), o => o.ImmediateConsistency());

        // Act
        await RunJobAsync();

        // Assert
        Assert.Equal(1, await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency()));
    }

    [Fact]
    public async Task RunAsync_UnreadableParent_KeepsEvents()
    {
        // Arrange - A closed index makes every multi-get item an error inside a successful response
        await AddValidEventsAsync(5);
        string parentIndex = _elasticConfiguration.Stacks.VersionedName;
        await _elasticConfiguration.Client.Indices.CloseAsync(parentIndex, TestCancellationToken);

        // Act
        Exception? exception;
        try
        {
            exception = await Record.ExceptionAsync(RunJobAsync);
        }
        finally
        {
            await _elasticConfiguration.Client.Indices.OpenAsync(parentIndex, TestCancellationToken);
        }

        // Assert
        Assert.Equal(5, await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency()));
        Assert.IsType<DocumentException>(exception);
    }

    [Fact]
    public async Task RunAsync_OlderParentIndexClosed_KeepsEvents()
    {
        // Arrange - The older index may be the only one with the organization, but it cannot be asked
        await AddValidEventsAsync(0);
        await _eventRepository.AddAsync(_eventData.GenerateEvents(1, TestConstants.OrganizationId2, TestConstants.ProjectId, TestConstants.StackId), o => o.ImmediateConsistency());
        var client = _elasticConfiguration.Client;
        string olderIndex = $"{_elasticConfiguration.Organizations.Name}-v{_elasticConfiguration.Organizations.Version - 1}";
        await client.Indices.CreateAsync(olderIndex, TestCancellationToken);

        // Act
        Exception? exception;
        try
        {
            await client.Indices.CloseAsync(olderIndex, TestCancellationToken);
            exception = await Record.ExceptionAsync(RunJobAsync);
        }
        finally
        {
            await client.Indices.DeleteAsync(olderIndex, TestCancellationToken);
        }

        // Assert
        Assert.IsType<DocumentException>(exception);
        Assert.Contains(olderIndex, exception.Message);
        Assert.Equal(1, await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency()));
    }

    [Fact]
    public async Task DeleteOrphanedEventsByOrganization_OnlyInReindexErrorIndex_DeletesItsEvents()
    {
        // Arrange - A reindex stores a record of each document it could not copy, under the ID of that document
        await AddValidEventsAsync(0);

        // An ID holds whole seconds, so one created in the same second as the index would count as older than it
        string organizationId = ObjectId.GenerateNewId(DateTime.UtcNow.AddHours(1)).ToString();
        await _eventRepository.AddAsync(_eventData.GenerateEvents(3, organizationId, TestConstants.ProjectId, TestConstants.StackId), o => o.ImmediateConsistency());
        var client = _elasticConfiguration.Client;
        string errorIndex = $"{_elasticConfiguration.Organizations.VersionedName}-error";
        await client.IndexAsync(new { Status = 403 }, i => i.Index(errorIndex).Id(organizationId), TestCancellationToken);

        // Act
        try
        {
            await _job.DeleteOrphanedEventsAsync(new JobContext(TestCancellationToken));
        }
        finally
        {
            await client.Indices.DeleteAsync(errorIndex, TestCancellationToken);
        }

        // Assert
        Assert.Equal(0, await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteOrphanedEventsByOrganization_AddedDuringReindex_KeepsItsEvents(bool catchUpFails)
    {
        // Arrange - Only an outdated index is reindexed, so move the organizations back one version
        await AddValidEventsAsync(0);
        await _eventRepository.AddAsync(_eventData.GenerateEvents(1, ObjectId.GenerateNewId().ToString(), TestConstants.ProjectId, TestConstants.StackId), o => o.ImmediateConsistency());
        var client = _elasticConfiguration.Client;
        var index = _elasticConfiguration.Organizations;
        string outdatedIndex = $"{index.Name}-v{index.Version - 1}";
        await client.Indices.CreateAsync(outdatedIndex, TestCancellationToken);
        await client.Indices.UpdateAliasesAsync(a => a.Actions(
            r => r.Remove(d => d.Index(index.VersionedName).Alias(index.Name)),
            r => r.Add(d => d.Index(outdatedIndex).Alias(index.Name))), TestCancellationToken);

        // The reindexer copies the index, moves the alias (92%) and only then copies what was written during the first copy
        var organization = _organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId2);
        var deletedOrganization = _organizationData.GenerateOrganization(_billingManager, _plans, id: ObjectId.GenerateNewId().ToString());
        deletedOrganization.IsDeleted = true;
        long remainingDuringReindex = 0;
        async Task RunDuringReindexAsync(int progress, string? message)
        {
            if (progress is 91)
            {
                await _organizationRepository.AddAsync([organization, deletedOrganization], o => o.ImmediateConsistency());
                await _eventRepository.AddAsync(_eventData.GenerateEvents(5, organization.Id, TestConstants.ProjectId, TestConstants.StackId), o => o.ImmediateConsistency());
                await _eventRepository.AddAsync(_eventData.GenerateEvents(1, deletedOrganization.Id, TestConstants.ProjectId, TestConstants.StackId), o => o.ImmediateConsistency());
            }
            else if (progress is 92 && remainingDuringReindex is 0)
            {
                await _job.DeleteOrphanedEventsAsync(new JobContext(TestCancellationToken));
                remainingDuringReindex = await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency());
                if (catchUpFails)
                    await client.Indices.PutSettingsAsync(index.VersionedName, s => s.Settings(i => i.Blocks(b => b.Write(true))), TestCancellationToken);
            }
        }

        // Act
        bool outdatedIndexRemains;
        try
        {
            await index.ReindexAsync(RunDuringReindexAsync);
            outdatedIndexRemains = (await client.Indices.ExistsAsync(outdatedIndex, TestCancellationToken)).Exists;
            await _job.DeleteOrphanedEventsAsync(new JobContext(TestCancellationToken));
        }
        finally
        {
            await client.Indices.PutSettingsAsync(index.VersionedName, s => s.Settings(i => i.Blocks(b => b.Write(false))), TestCancellationToken);
            await client.Indices.DeleteAsync($"{outdatedIndex},{index.VersionedName}-error", d => d.IgnoreUnavailable(), TestCancellationToken);
        }

        // Assert
        Assert.Equal(catchUpFails, outdatedIndexRemains);
        Assert.Equal(5, remainingDuringReindex);
        Assert.Equal(5, await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency()));
    }

    [Fact]
    public async Task RunAsync_PartialCandidateSearch_FailsTheJob()
    {
        // Arrange - An event index with an unaggregatable ID field fails its shard while the others answer
        var stack = await AddValidEventsAsync(5);
        string brokenIndex = $"{_elasticConfiguration.Events.VersionedName}-broken";
        var client = _elasticConfiguration.Client;
        await client.Indices.CreateAsync(brokenIndex, c => c.Mappings(m => m.Properties<PersistentEvent>(p => p.Text(e => e.StackId))), TestCancellationToken);

        // Act
        Exception? exception;
        try
        {
            await client.IndexAsync(_eventData.GenerateEvent(stack.OrganizationId, stack.ProjectId, stack.Id), i => i.Index(brokenIndex).Refresh(Refresh.True), TestCancellationToken);
            exception = await Record.ExceptionAsync(RunJobAsync);
        }
        finally
        {
            await client.Indices.DeleteAsync(brokenIndex, TestCancellationToken);
        }

        // Assert
        Assert.IsType<DocumentException>(exception);
        Assert.Contains("shards failed", exception.Message);
    }

    [Theory]
    [InlineData("/_search")]
    [InlineData("/_mget")]
    [InlineData("/_resolve/")]
    [InlineData("/_delete_by_query")]
    public async Task RunAsync_RequestRejected_FailsTheJob(string rejectedPath)
    {
        // Arrange
        await AddValidEventsAsync(0);
        await AddOrphanedEventsAsync(3);
        var job = await CreateJobAsync(path => Task.FromResult(path.Contains(rejectedPath)));

        // Act
        var exception = await Record.ExceptionAsync(async () => await job.RunAsync(TestCancellationToken));

        // Assert
        Assert.IsType<DocumentException>(exception);
        Assert.Equal(3, await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency()));
    }

    [Fact]
    public async Task DeleteOrphanedEventsByStack_DeleteRejected_FailsTheJob()
    {
        // Arrange
        await AddValidEventsAsync(0);
        await AddOrphanedEventsAsync(3);
        string indexes = $"{_elasticConfiguration.Events.VersionedName}-*";
        await _elasticConfiguration.Client.Indices.PutSettingsAsync<PersistentEvent>(indexes, s => s.Settings(i => i.Blocks(b => b.Write(true))), TestCancellationToken);

        // Act
        Exception? exception;
        try
        {
            exception = await Record.ExceptionAsync(() => _job.DeleteOrphanedEventsAsync(new JobContext(TestCancellationToken)));
        }
        finally
        {
            await _elasticConfiguration.Client.Indices.PutSettingsAsync<PersistentEvent>(indexes, s => s.Settings(i => i.Blocks(b => b.Write(false))), TestCancellationToken);
        }

        // Assert
        Assert.IsType<DocumentException>(exception);
        Assert.Contains("failures", exception.Message);
    }

    [Fact]
    public async Task RunAsync_OnlyEmptyParentId_KeepsTheEvent()
    {
        // Arrange - An empty ID leaves nothing to look up
        var stack = await AddValidEventsAsync(0);
        var persistentEvent = _eventData.GenerateEvent(stack.OrganizationId, stack.ProjectId, stack.Id);
        persistentEvent.StackId = String.Empty;
        await _eventRepository.AddAsync(persistentEvent, o => o.ImmediateConsistency().SkipValidation());

        // Act
        await RunJobAsync();

        // Assert
        Assert.Equal(1, await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency()));
    }

    [Fact]
    public async Task DeleteOrphanedEventsByStack_SoftDeletedStack_DeletesItsEvents()
    {
        // Arrange
        var stack = await AddValidEventsAsync(5);
        stack.IsDeleted = true;
        await _stackRepository.SaveAsync(stack, o => o.ImmediateConsistency());

        // Act
        await _job.DeleteOrphanedEventsAsync(new JobContext(TestCancellationToken));

        // Assert
        Assert.Equal(0, await _eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency()));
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
        var exception = await Record.ExceptionAsync(async () => await job.RunAsync(TestCancellationToken));

        // Assert
        Assert.IsType<DocumentException>(exception);
        Assert.True(searches >= rejectedSearch, $"The job sent {searches} searches");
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
    /// With <paramref name="slowMove"/>, Elasticsearch moves one event per second.
    /// </summary>
    private async Task<CleanupOrphanedDataJob> CreateJobAsync(Func<string, Task<bool>> shouldRejectAsync, bool slowMove = false)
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

            var query = context.Request.QueryString;
            if (slowMove && context.Request.Path.Value!.EndsWith("/_update_by_query", StringComparison.Ordinal))
                query = query.Add("scroll_size", "1").Add("requests_per_second", "1");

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
            _organizationRepository,
            _projectRepository,
            _stackRepository,
            _eventRepository,
            cacheClient,
            lockProvider,
            TimeProvider,
            resiliencePolicyProvider,
            Log);
    }

    private async Task RemoveAllParentsAsync(string parentType)
    {
        switch (parentType)
        {
            case nameof(Stack):
                await _stackRepository.RemoveAllAsync(o => o.ImmediateConsistency());
                break;
            case nameof(Project):
                await _projectRepository.RemoveAllAsync(o => o.ImmediateConsistency());
                break;
            default:
                await _organizationRepository.RemoveAllAsync(o => o.ImmediateConsistency());
                break;
        }
    }

    private Task RunJobAsync() => _job.RunAsync(TestCancellationToken);

    // The time limit turns an endless retry of the same duplicate into a failure.
    private Task FixDuplicateStacksAsync() => _job.FixDuplicateStacks(new JobContext(TestCancellationToken)).WaitAsync(TimeSpan.FromSeconds(30), TestCancellationToken);

    private async Task<Stack> AddValidEventsAsync(int count)
    {
        var organization = await _organizationRepository.AddAsync(_organizationData.GenerateOrganization(_billingManager, _plans, id: TestConstants.OrganizationId), o => o.ImmediateConsistency());
        var project = await _projectRepository.AddAsync(_projectData.GenerateProject(id: TestConstants.ProjectId, organizationId: organization.Id), o => o.ImmediateConsistency());
        var stack = await _stackRepository.AddAsync(_stackData.GenerateStack(id: TestConstants.StackId, organizationId: organization.Id, projectId: project.Id), o => o.ImmediateConsistency());
        await _eventRepository.AddAsync(_eventData.GenerateEvents(count, organization.Id, project.Id, stack.Id), o => o.ImmediateConsistency());

        return stack;
    }

    /// <summary>Adds two stacks with the same signature. The one with the most events is the one that is kept.</summary>
    private async Task<(Stack Target, Stack Duplicate)> AddDuplicateStacksAsync(int duplicateEvents = 1, int targetEvents = 2)
    {
        var duplicate = await AddValidEventsAsync(duplicateEvents);
        var target = await _stackRepository.AddAsync(_stackData.GenerateStack(generateId: true, organizationId: duplicate.OrganizationId, projectId: duplicate.ProjectId, signatureHash: duplicate.SignatureHash), o => o.ImmediateConsistency());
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

    private Task SetOccurrencesAsync(Stack stack, int count)
    {
        stack.TotalOccurrences = count;
        return _stackRepository.SaveAsync(stack, o => o.ImmediateConsistency());
    }

    private async Task<PersistentEvent[]> AddOrphanedEventsAsync(int count)
    {
        var events = _eventData.GenerateEvents(count, TestConstants.OrganizationId, TestConstants.ProjectId, ObjectId.GenerateNewId().ToString()).ToArray();
        await _eventRepository.AddAsync(events, o => o.ImmediateConsistency());

        return events;
    }
}
