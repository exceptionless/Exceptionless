using Elastic.Clients.Elasticsearch;
using Exceptionless.Core.Billing;
using Exceptionless.Core.Jobs;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Repositories.Configuration;
using Exceptionless.Tests.Utility;
using Foundatio.Repositories;
using Xunit;

namespace Exceptionless.Tests.Jobs;

// TEMPORARY: evidence for a follow-up, never committed.
public class TempProbeDuplicateStackLossTests(ITestOutputHelper output, AppWebHostFactory factory) : IntegrationTestsBase(output, factory)
{
    [Fact]
    public async Task DuplicateMerge_EventUpdateFails_KeepsEvents()
    {
        var job = GetService<CleanupOrphanedDataJob>();
        var configuration = GetService<ExceptionlessElasticConfiguration>();
        var events = GetService<IEventRepository>();
        var stacks = GetService<IStackRepository>();
        var organization = await GetService<IOrganizationRepository>().AddAsync(GetService<OrganizationData>().GenerateOrganization(GetService<BillingManager>(), GetService<BillingPlans>(), id: TestConstants.OrganizationId), o => o.ImmediateConsistency());
        var project = await GetService<IProjectRepository>().AddAsync(GetService<ProjectData>().GenerateProject(id: TestConstants.ProjectId, organizationId: organization.Id), o => o.ImmediateConsistency());
        var stack1 = GetService<StackData>().GenerateStack(generateId: true, organizationId: organization.Id, projectId: project.Id, signatureHash: "probe");
        var stack2 = GetService<StackData>().GenerateStack(generateId: true, organizationId: organization.Id, projectId: project.Id, signatureHash: "probe");
        await stacks.AddAsync([stack1, stack2], o => o.ImmediateConsistency());
        await events.AddAsync(GetService<EventData>().GenerateEvents(5, organization.Id, project.Id, stack1.Id).Concat(GetService<EventData>().GenerateEvents(3, organization.Id, project.Id, stack2.Id)), o => o.ImmediateConsistency());

        string indexes = $"{configuration.Events.VersionedName}-*";
        await configuration.Client.Indices.PutSettingsAsync<PersistentEvent>(indexes, s => s.Settings(i => i.Blocks(b => b.Write(true))), TestCancellationToken);
        bool firstRunSucceeded;
        try
        {
            firstRunSucceeded = (await job.RunAsync(TestCancellationToken)).IsSuccess;
        }
        finally
        {
            await configuration.Client.Indices.PutSettingsAsync<PersistentEvent>(indexes, s => s.Settings(i => i.Blocks(b => b.Write(false))), TestCancellationToken);
        }

        long afterFirst = await events.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency());
        await job.RunAsync(TestCancellationToken);
        long afterSecond = await events.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency());

        Assert.Equal("first run succeeded: False, events after first: 8, after second: 8", $"first run succeeded: {firstRunSucceeded}, events after first: {afterFirst}, after second: {afterSecond}");
    }
}
