using Exceptionless.Core.Billing;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Jobs;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Utility;
using Exceptionless.DateTimeExtensions;
using Exceptionless.Tests.Extensions;
using Exceptionless.Tests.Utility;
using Exceptionless.Web.Models;
using Foundatio.Jobs;
using Foundatio.Repositories;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Exceptionless.Tests.Api.Endpoints;

/// <summary>Merging, separating and suggesting stacks, with events that go through the whole pipeline.</summary>
public sealed class StackGroupingEndpointTests : IntegrationTestsBase
{
    private readonly EventPipeline _pipeline;
    private readonly IStackRepository _stackRepository;
    private readonly IEventRepository _eventRepository;
    private readonly IProjectRepository _projectRepository;
    private readonly IOrganizationRepository _organizationRepository;
    private readonly WorkItemJob _workItemJob;
    private readonly CleanupDataJob _cleanupJob;

    public StackGroupingEndpointTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _pipeline = GetService<EventPipeline>();
        _stackRepository = GetService<IStackRepository>();
        _eventRepository = GetService<IEventRepository>();
        _projectRepository = GetService<IProjectRepository>();
        _organizationRepository = GetService<IOrganizationRepository>();
        _workItemJob = GetService<WorkItemJob>();
        _cleanupJob = GetService<CleanupDataJob>();
    }

    protected override async Task ResetDataAsync()
    {
        await base.ResetDataAsync();
        var sampleData = GetService<SampleDataService>();
        await sampleData.CreateDataAsync();
    }

    [Fact]
    public async Task MergeAsync_TwoStacks_MovesEventsAndSendsFutureOnesToTheTarget()
    {
        // Arrange
        var target = await AddStackAsync("Acme.Orders.Place", "Acme.Orders.Place");
        var source = await AddStackAsync("Acme.Carts.Checkout");

        // Act
        var merged = await MergeAsync(target.Id, [source.Id]);
        var next = await RunAsync(CreateError("Acme.Carts.Checkout"));
        await RunWorkItemsAsync();

        // Assert
        Assert.Equal(target.Id, merged?.Id);
        Assert.Equal(3, merged?.TotalOccurrences);
        Assert.Equal(target.Id, next.Stack?.Id);
        Assert.False(next.IsNew);
        Assert.Equal(4, await CountEventsAsync(target.Id));
        Assert.Equal(0, await CountEventsAsync(source.Id));
        Assert.Equal(1, await CountFirstEventsAsync(target.Id));
        var link = await SendRequestAsAsync<Stack>(r => r.AsTestOrganizationUser().AppendPath($"stacks/{source.Id}").StatusCodeShouldBeOk());
        Assert.Equal(target.Id, link?.Id);
        var events = await SendRequestAsAsync<List<PersistentEvent>>(r => r.AsTestOrganizationUser().AppendPath($"stacks/{source.Id}/events").StatusCodeShouldBeOk());
        Assert.Equal(4, events?.Count);
        Assert.All(events!, e => Assert.Equal(target.Id, e.StackId));
    }

    [Fact]
    public async Task SeparateAsync_MergedStack_ComesBackWithItsStatusAndEvents()
    {
        // Arrange
        var target = await AddStackAsync("Acme.Orders.Place");
        var source = await AddStackAsync("Acme.Carts.Checkout", "Acme.Carts.Checkout");
        source.SetStatus(StackStatus.Ignored);
        await _stackRepository.UpdateStateAsync([source]);
        await MergeAsync(target.Id, [source.Id]);
        await RunWorkItemsAsync();
        await RunAsync(CreateError("Acme.Carts.Checkout"));

        // Act
        var separated = await SendRequestAsAsync<Stack>(r => r.Post().AsTestOrganizationUser().AppendPath($"stacks/{target.Id}/separate").Content(new SeparateStackRequest { StackId = source.Id }).StatusCodeShouldBeOk());
        await RunWorkItemsAsync();
        var next = await RunAsync(CreateError("Acme.Carts.Checkout"));
        var grouping = await GetGroupingAsync(target.Id);

        // Assert
        Assert.Equal(source.Id, separated?.Id);
        Assert.Equal(StackStatus.Ignored, separated?.Status);
        Assert.Equal(source.Id, next.Stack?.Id);
        Assert.Equal(1, await CountEventsAsync(target.Id));
        Assert.Equal(4, await CountEventsAsync(source.Id));
        Assert.Equal(1, await CountFirstEventsAsync(source.Id));
        Assert.Empty(grouping.MergedStacks);
        Assert.DoesNotContain(grouping.Duplicates, d => String.Equals(d.Id, source.Id, StringComparison.Ordinal));
        var remaining = await _stackRepository.GetByIdAsync(target.Id, o => o.Cache(false));
        Assert.Equal(1, remaining?.TotalOccurrences);
        Assert.DoesNotContain(source.SignatureHash, remaining!.SignatureAliases ?? []);
    }

    [Fact]
    public async Task MergeAsync_StackThatOthersWereMergedInto_TakesThemAlongAndGivesThemBack()
    {
        // Arrange
        var first = await AddStackAsync("Acme.Orders.Place");
        var second = await AddStackAsync("Acme.Carts.Checkout");
        var third = await AddStackAsync("Acme.Invoices.Send");
        await MergeAsync(second.Id, [third.Id]);
        await MergeAsync(first.Id, [second.Id]);
        await RunWorkItemsAsync();
        var whileMerged = await GetGroupingAsync(first.Id);

        // Act
        await SendRequestAsync(r => r.Post().AsTestOrganizationUser().AppendPath($"stacks/{first.Id}/separate").Content(new SeparateStackRequest { StackId = second.Id }).StatusCodeShouldBeOk());
        await RunWorkItemsAsync();

        // Assert
        Assert.Equal([second.Id, third.Id], whileMerged.MergedStacks.Select(s => s.Id).Order());
        Assert.Equal(1, await CountEventsAsync(first.Id));
        Assert.Equal(2, await CountEventsAsync(second.Id));
        Assert.Equal(third.Id, Assert.Single((await GetGroupingAsync(second.Id)).MergedStacks).Id);
        Assert.Empty((await GetGroupingAsync(first.Id)).MergedStacks);
    }

    [Fact]
    public async Task MergeAsync_LogMessagesWithAPattern_AlsoGroupsFutureMessagesUntilTheyAreSeparated()
    {
        // Arrange
        var alice = (await RunAsync(CreateLog("User alice signed in"))).Stack!;
        var bob = (await RunAsync(CreateLog("User bob signed in"))).Stack!;

        // Act
        await MergeAsync(alice.Id, [bob.Id], "User * signed in");
        var carol = await RunAsync(CreateLog("User carol signed in"));
        var locked = await RunAsync(CreateLog("User carol locked out"));
        var renamed = await _stackRepository.GetByIdAsync(alice.Id, o => o.Cache(false));
        string? rules = (await _projectRepository.GetByIdAsync(TestConstants.ProjectId, o => o.Cache(false)))?.StackingRules;
        await SendRequestAsync(r => r.Post().AsTestOrganizationUser().AppendPath($"stacks/{alice.Id}/separate").Content(new SeparateStackRequest { StackId = bob.Id }).StatusCodeShouldBeOk());
        var project = await _projectRepository.GetByIdAsync(TestConstants.ProjectId, o => o.Cache(false));
        var bobAgain = await RunAsync(CreateLog("User bob signed in"));

        // Assert
        Assert.NotEqual(alice.Id, bob.Id);
        Assert.Equal(alice.Id, carol.Stack?.Id);
        Assert.NotEqual(alice.Id, locked.Stack?.Id);
        Assert.EndsWith("message:\"User * signed in\" -> group user-signed-in", rules);
        Assert.Equal("User * signed in", renamed?.Title);
        Assert.Null(project?.StackingRules);
        Assert.Equal(bob.Id, bobAgain.Stack?.Id);
    }

    [Theory]
    [InlineData("*", "at least two words")]
    [InlineData("Order * shipped", "doesn't match every stack")]
    public async Task MergeAsync_PatternThatDoesNotFit_ChangesNothing(string pattern, string expectedError)
    {
        // Arrange
        var alice = (await RunAsync(CreateLog("User alice signed in"))).Stack!;
        var bob = (await RunAsync(CreateLog("User bob signed in"))).Stack!;

        // Act
        var problem = await SendRequestAsAsync<ValidationProblemDetails>(r => r.Post().AsTestOrganizationUser().AppendPath($"stacks/{alice.Id}/merge")
            .Content(new MergeStacksRequest { StackIds = [bob.Id], MessagePattern = pattern }).StatusCodeShouldBeUnprocessableEntity());

        // Assert
        Assert.Contains(expectedError, Assert.Single(problem!.Errors["message_pattern"]));
        Assert.NotNull(await _stackRepository.GetByIdAsync(bob.Id, o => o.Cache(false)));
    }

    [Fact]
    public async Task MergeAsync_StacksThatCannotBeMerged_SaysWhy()
    {
        // Arrange
        var error = await AddStackAsync("Acme.Orders.Place");
        var log = (await RunAsync(CreateLog("User alice signed in"))).Stack!;

        // Act
        var itself = await MergeWithErrorAsync(error.Id, error.Id);
        var otherType = await MergeWithErrorAsync(error.Id, log.Id);
        var missing = await MergeWithErrorAsync(error.Id, TestConstants.InvalidStackId);

        // Assert
        Assert.Contains("at least two", itself);
        Assert.Contains("same type", otherType);
        Assert.Contains("no longer exists", missing);
    }

    [Fact]
    public async Task MergeAsync_StackOfAnotherOrganization_IsNotFound()
    {
        // Arrange
        var first = await AddStackAsync("Acme.Orders.Place");
        var second = await AddStackAsync("Acme.Carts.Checkout");

        // Act & Assert
        foreach (string action in new[] { "merge", "not-duplicates" })
            await SendRequestAsync(r => r.Post().AsFreeOrganizationUser().AppendPath($"stacks/{first.Id}/{action}").Content(new MergeStacksRequest { StackIds = [second.Id] }).StatusCodeShouldBeNotFound());
        await SendRequestAsync(r => r.AsFreeOrganizationUser().AppendPath($"stacks/{first.Id}/grouping").StatusCodeShouldBeNotFound());
        await SendRequestAsync(r => r.AsFreeOrganizationUser().AppendPath($"organizations/{first.OrganizationId}/duplicate-stacks").StatusCodeShouldBeNotFound());
    }

    [Fact]
    public async Task GetDuplicateStacksAsync_OneFailureInTwoPlaces_IsSuggestedUntilSomeoneDecides()
    {
        // Arrange
        var first = await AddStackAsync("Acme.Orders.Place", "Acme.Orders.Place");
        var second = await AddStackAsync("Acme.Carts.Checkout");

        // Act
        var groups = await GetGroupsAsync();
        var grouping = await GetGroupingAsync(second.Id);
        await SendRequestAsync(r => r.Post().AsTestOrganizationUser().AppendPath($"stacks/{first.Id}/not-duplicates").Content(new NotDuplicateStacksRequest { StackIds = [second.Id] }).StatusCodeShouldBeOk());
        var dismissed = await GetGroupsAsync();
        var dismissedGrouping = await GetGroupingAsync(second.Id);

        // Assert
        var group = Assert.Single(groups);
        Assert.Equal(first.Id, group.Stack.Id);
        var duplicate = Assert.Single(group.Duplicates);
        Assert.Equal(second.Id, duplicate.Id);
        Assert.Equal(["Same exception type", "Same message"], duplicate.Reasons);
        Assert.Equal(first.Id, Assert.Single(grouping.Duplicates).Id);
        Assert.Equal("PaymentException errors in Acme.Carts.Checkout.", grouping.Explanation);
        Assert.Empty(dismissed);
        Assert.Empty(dismissedGrouping.Duplicates);
    }

    [Fact]
    public async Task CleanupAsync_LateAndDeletedStacks_MovesLateEventsAndRemovesMergedStacksWithTheirTarget()
    {
        // Arrange
        var target = await AddStackAsync("Acme.Orders.Place");
        var source = await AddStackAsync("Acme.Carts.Checkout");
        await MergeAsync(target.Id, [source.Id]);
        await RunWorkItemsAsync();

        // An event that was being processed while the stacks were merged.
        var late = CreateError("Acme.Carts.Checkout");
        late.StackId = source.Id;
        await _eventRepository.AddAsync(late, o => o.ImmediateConsistency());

        // Act
        await _cleanupJob.RunAsync(TestCancellationToken);
        await RefreshDataAsync();
        long moved = await CountEventsAsync(target.Id);
        var kept = await _stackRepository.GetByIdAsync(source.Id, o => o.Cache(false).IncludeSoftDeletes());
        await _stackRepository.SoftDeleteAsync([(await _stackRepository.GetByIdAsync(target.Id))!]);
        await _cleanupJob.RunAsync(TestCancellationToken);
        await RefreshDataAsync();

        // Assert
        Assert.Equal(3, moved);
        Assert.NotNull(kept);
        Assert.Null(await _stackRepository.GetByIdAsync(source.Id, o => o.Cache(false).IncludeSoftDeletes()));
        Assert.Null(await _stackRepository.GetByIdAsync(target.Id, o => o.Cache(false).IncludeSoftDeletes()));
    }

    [Fact]
    public async Task IncrementEventCounterAsync_ForAStackThatWasMerged_CountsForTheTarget()
    {
        // Arrange
        var target = await AddStackAsync("Acme.Orders.Place");
        var source = await AddStackAsync("Acme.Carts.Checkout");
        await MergeAsync(target.Id, [source.Id]);
        var utcNow = TimeProvider.GetUtcNow().UtcDateTime;

        // Act
        await _stackRepository.IncrementEventCounterAsync(source.OrganizationId, source.ProjectId, source.Id, utcNow, utcNow, 5);

        // Assert
        Assert.Equal(7, (await _stackRepository.GetByIdAsync(target.Id, o => o.Cache(false)))?.TotalOccurrences);
        Assert.Equal(1, (await _stackRepository.GetByIdAsync(source.Id, o => o.Cache(false).IncludeSoftDeletes()))?.TotalOccurrences);
    }

    private async Task<Stack> AddStackAsync(params string[] methods)
    {
        Stack? stack = null;
        foreach (string method in methods)
        {
            var context = await RunAsync(CreateError(method));
            Assert.Equal(stack?.Id ?? context.Stack!.Id, context.Stack!.Id);
            stack = context.Stack;
        }

        return (await _stackRepository.GetByIdAsync(stack!.Id, o => o.Cache(false)))!;
    }

    private async Task<EventContext> RunAsync(PersistentEvent ev)
    {
        var organization = await _organizationRepository.GetByIdAsync(TestConstants.OrganizationId, o => o.Cache(false));
        var project = await _projectRepository.GetByIdAsync(TestConstants.ProjectId, o => o.Cache(false));
        var context = await _pipeline.RunAsync(ev, organization!, project!);
        Assert.False(context.HasError, context.ErrorMessage);
        if (!context.IsNew)
            await _stackRepository.IncrementEventCounterAsync(ev.OrganizationId, ev.ProjectId, ev.StackId, ev.Date.UtcDateTime, ev.Date.UtcDateTime, 1);

        await RefreshDataAsync();
        return context;
    }

    private PersistentEvent CreateError(string method)
    {
        int separator = method.LastIndexOf('.');
        int typeSeparator = method.LastIndexOf('.', separator - 1);
        return new PersistentEvent
        {
            OrganizationId = TestConstants.OrganizationId,
            ProjectId = TestConstants.ProjectId,
            Type = Event.KnownTypes.Error,
            Date = TimeProvider.GetUtcNow(),
            Data = new DataDictionary
            {
                [Event.KnownDataKeys.Error] = new Error
                {
                    Type = "Acme.PaymentException",
                    Message = "The payment provider is not answering",
                    StackTrace = [new StackFrame { DeclaringNamespace = method[..typeSeparator], DeclaringType = method[(typeSeparator + 1)..separator], Name = method[(separator + 1)..] }]
                }
            }
        };
    }

    private PersistentEvent CreateLog(string message) => new()
    {
        OrganizationId = TestConstants.OrganizationId,
        ProjectId = TestConstants.ProjectId,
        Type = Event.KnownTypes.Log,
        Source = "Acme.Auth",
        Message = message,
        Date = TimeProvider.GetUtcNow()
    };

    private Task<Stack?> MergeAsync(string targetId, IReadOnlyList<string> stackIds, string? messagePattern = null)
        => SendRequestAsAsync<Stack>(r => r.Post().AsTestOrganizationUser().AppendPath($"stacks/{targetId}/merge").Content(new MergeStacksRequest { StackIds = stackIds, MessagePattern = messagePattern }).StatusCodeShouldBeOk());

    private async Task<string> MergeWithErrorAsync(string targetId, string stackId)
    {
        var problem = await SendRequestAsAsync<ValidationProblemDetails>(r => r.Post().AsTestOrganizationUser().AppendPath($"stacks/{targetId}/merge").Content(new MergeStacksRequest { StackIds = [stackId] }).StatusCodeShouldBeUnprocessableEntity());
        return Assert.Single(problem!.Errors["stack_ids"]);
    }

    private async Task<StackGrouping> GetGroupingAsync(string stackId)
        => (await SendRequestAsAsync<StackGrouping>(r => r.AsTestOrganizationUser().AppendPath($"stacks/{stackId}/grouping").StatusCodeShouldBeOk()))!;

    private async Task<IReadOnlyList<DuplicateStackGroup>> GetGroupsAsync()
        => (await SendRequestAsAsync<List<DuplicateStackGroup>>(r => r.AsTestOrganizationUser().AppendPath($"organizations/{TestConstants.OrganizationId}/duplicate-stacks").StatusCodeShouldBeOk()))!;

    private async Task RunWorkItemsAsync()
    {
        await _workItemJob.RunUntilEmptyAsync(TestCancellationToken);
        await RefreshDataAsync();
    }

    private async Task<long> CountEventsAsync(string stackId)
    {
        await RefreshDataAsync();
        return (await _eventRepository.FindAsync(q => q.FieldEquals(e => e.StackId, stackId))).Total;
    }

    private async Task<long> CountFirstEventsAsync(string stackId)
        => (await _eventRepository.FindAsync(q => q.FieldEquals(e => e.StackId, stackId).FieldEquals(e => e.IsFirstOccurrence, true))).Total;
}
