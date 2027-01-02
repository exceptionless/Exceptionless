using System.Collections.Concurrent;
using Exceptionless.Core.Billing;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Jobs;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Models.WorkItems;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Exceptionless.Core.Utility;
using Exceptionless.DateTimeExtensions;
using Exceptionless.Tests.Extensions;
using Exceptionless.Tests.Utility;
using Exceptionless.Web.Models;
using Foundatio.AsyncEx;
using Foundatio.Caching;
using Foundatio.Jobs;
using Foundatio.Messaging;
using Foundatio.Queues;
using Foundatio.Repositories;
using Foundatio.Repositories.Models;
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
    private readonly IQueue<WorkItemData> _workItemQueue;
    private readonly WorkItemJob _workItemJob;
    private readonly CleanupDataJob _cleanupJob;
    private readonly ICacheClient _cache;

    public StackGroupingEndpointTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _pipeline = GetService<EventPipeline>();
        _stackRepository = GetService<IStackRepository>();
        _eventRepository = GetService<IEventRepository>();
        _projectRepository = GetService<IProjectRepository>();
        _organizationRepository = GetService<IOrganizationRepository>();
        _workItemQueue = GetService<IQueue<WorkItemData>>();
        _workItemJob = GetService<WorkItemJob>();
        _cleanupJob = GetService<CleanupDataJob>();
        _cache = GetService<ICacheClient>();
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
    public async Task MergeAsync_EventsHaveMoved_TellsOpenPagesToReadStacksAndEventsAgain()
    {
        // Arrange
        var target = await AddStackAsync("Acme.Orders.Place");
        var source = await AddStackAsync("Acme.Carts.Checkout");
        await RunWorkItemsAsync();
        var messageBus = GetService<IMessageBus>();
        var eventsWhenTold = new ConcurrentDictionary<string, long>();
        var told = new AsyncCountdownEvent(2);
        await messageBus.SubscribeAsync<EntityChanged>(async message =>
        {
            if (message.Type is nameof(Stack) or nameof(PersistentEvent) && eventsWhenTold.TryAdd(message.Type, await CountEventsAsync(target.Id)))
                told.Signal();
        }, TestCancellationToken);

        // Act
        await MergeAsync(target.Id, [source.Id]);
        await RunWorkItemsAsync();
        await told.WaitAsync(TestCancellationToken);

        // Assert
        Assert.Equal(2, eventsWhenTold[nameof(Stack)]);
        Assert.Equal(2, eventsWhenTold[nameof(PersistentEvent)]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetEvent_LinkToAMergedStack_StillOpens(bool eventsHaveMoved)
    {
        // Arrange
        var target = await AddStackAsync("Acme.Orders.Place");
        var linked = await RunAsync(CreateError("Acme.Orders.Retry"));
        await RefreshDataAsync();
        await MergeAsync(target.Id, [linked.Stack!.Id]);
        if (eventsHaveMoved)
            await RunWorkItemsAsync();

        // Act
        var events = new List<PersistentEvent?>();
        foreach (string stackId in new[] { linked.Stack.Id, target.Id })
        {
            events.Add(await SendRequestAsAsync<PersistentEvent>(r => r
                .AsTestOrganizationUser()
                .AppendPaths("events", linked.Event.Id)
                .QueryString("expected_stack_id", stackId)
                .StatusCodeShouldBeOk()));
        }

        // Assert
        Assert.All(events, e => Assert.Equal(eventsHaveMoved ? target.Id : linked.Stack.Id, e?.StackId));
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
        Assert.Equal(target.LastOccurrence, remaining!.LastOccurrence, TimeSpan.FromMilliseconds(1));
        Assert.DoesNotContain(source.SignatureHash, remaining.SignatureAliases ?? []);
    }

    [Fact]
    public async Task MergeAsync_SeveralStacks_MovesTheirEventsInOneStepAndKeepsThemApart()
    {
        // Arrange
        var target = await AddStackAsync("Acme.Orders.Place");
        var checkout = await AddStackAsync("Acme.Carts.Checkout", "Acme.Carts.Checkout");
        var send = await AddStackAsync("Acme.Invoices.Send");
        long movesBefore = (await _workItemQueue.GetQueueStatsAsync()).Enqueued;

        // Act
        await MergeAsync(target.Id, [checkout.Id, send.Id]);
        long moves = (await _workItemQueue.GetQueueStatsAsync()).Enqueued - movesBefore;
        await RunWorkItemsAsync();
        long eventsWhileMerged = await CountEventsAsync(target.Id);
        await SeparateAsync(target.Id, checkout.Id);
        await RunWorkItemsAsync();

        // Assert
        Assert.Equal(1, moves);
        Assert.Equal(4, eventsWhileMerged);
        Assert.Equal(2, await CountEventsAsync(target.Id));
        Assert.Equal(2, await CountEventsAsync(checkout.Id));
        Assert.Equal(1, await CountFirstEventsAsync(target.Id));
        Assert.Equal(1, await CountFirstEventsAsync(checkout.Id));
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
        string? rules = await GetRulesAsync();
        await SeparateAsync(alice.Id, bob.Id);
        var project = await _projectRepository.GetByIdAsync(TestConstants.ProjectId, o => o.Cache(false));
        var restored = await _stackRepository.GetByIdAsync(alice.Id, o => o.Cache(false));
        var bobAgain = await RunAsync(CreateLog("User bob signed in"));

        // Assert
        Assert.NotEqual(alice.Id, bob.Id);
        Assert.Equal(alice.Id, carol.Stack?.Id);
        Assert.NotEqual(alice.Id, locked.Stack?.Id);
        Assert.EndsWith("message:\"User * signed in\" -> group user-signed-in", rules);
        Assert.Equal("User * signed in", renamed?.Title);
        Assert.Null(project?.StackingRules);
        Assert.Equal(bob.Id, bobAgain.Stack?.Id);
        Assert.Equal(alice.Title, restored?.Title);
        Assert.Equal(alice.SignatureInfo.OrderBy(i => i.Key), restored?.SignatureInfo.OrderBy(i => i.Key));

        // No error gets another signature, so the few old settings that are kept aren't spent on this.
        Assert.Null(project?.PreviousStackingSettings);
    }

    [Fact]
    public async Task SeparateAsync_OneOfSeveralLogMessages_KeepsGroupingTheOthers()
    {
        // Arrange
        var alice = (await RunAsync(CreateLog("User alice signed in"))).Stack!;
        var bob = (await RunAsync(CreateLog("User bob signed in"))).Stack!;
        var carol = (await RunAsync(CreateLog("User carol signed in"))).Stack!;
        await MergeAsync(alice.Id, [bob.Id, carol.Id], "User * signed in");

        // Act
        await SeparateAsync(alice.Id, bob.Id);
        string? rules = await GetRulesAsync();
        var bobAgain = await RunAsync(CreateLog("User bob signed in"));
        var dave = await RunAsync(CreateLog("User dave signed in"));
        await MergeAsync(alice.Id, [bob.Id]);
        var bobMerged = await RunAsync(CreateLog("User bob signed in"));
        await SeparateAsync(alice.Id, bob.Id);
        string? rulesAgain = await GetRulesAsync();
        await SeparateAsync(alice.Id, carol.Id);

        // Assert
        Assert.Equal($"{StackMergeService.SeparateRuleComment}\nsource:Acme.Auth level:\"\" message:\"User bob signed in\" -> group user-bob-signed-in\n{StackMergeService.RuleComment}\nsource:Acme.Auth level:\"\" message:\"User * signed in\" -> group user-signed-in", rules);
        Assert.Equal(bob.Id, bobAgain.Stack?.Id);
        Assert.Equal(alice.Id, dave.Stack?.Id);
        Assert.Equal("User * signed in", dave.Stack?.Title);
        Assert.Equal(alice.Id, bobMerged.Stack?.Id);
        Assert.Equal(rules, rulesAgain);
        Assert.Null(await GetRulesAsync());
        Assert.Equal(alice.Title, (await _stackRepository.GetByIdAsync(alice.Id, o => o.Cache(false)))?.Title);
    }

    [Fact]
    public async Task MergeAsync_PatternThatIsAlreadyGrouped_ReusesItsRuleAndLeavesItWhenUndone()
    {
        // Arrange
        var erin = (await RunAsync(CreateLog("User erin signed in"))).Stack!;
        var alice = (await RunAsync(CreateLog("User alice signed in"))).Stack!;
        var bob = (await RunAsync(CreateLog("User bob signed in"))).Stack!;
        var carol = (await RunAsync(CreateLog("User carol signed in"))).Stack!;
        await MergeAsync(alice.Id, [bob.Id, carol.Id], "User * signed in");
        string? before = await GetRulesAsync();

        // Act
        await MergeAsync(alice.Id, [erin.Id], "User * signed in");
        string? merged = await GetRulesAsync();
        await SeparateAsync(alice.Id, erin.Id);

        // Assert
        Assert.Equal(before, merged);
        Assert.EndsWith(before!, await GetRulesAsync());
        Assert.Equal(alice.Id, (await RunAsync(CreateLog("User dave signed in"))).Stack?.Id);
        Assert.Equal(erin.Id, (await RunAsync(CreateLog("User erin signed in"))).Stack?.Id);
    }

    [Fact]
    public async Task MergeAsync_PatternOfARuleThatWasRemoved_DoesNotSendMessagesToItsOldStack()
    {
        // Arrange
        var alice = (await RunAsync(CreateLog("User alice signed in"))).Stack!;
        var bob = (await RunAsync(CreateLog("User bob signed in"))).Stack!;
        await MergeAsync(alice.Id, [bob.Id], "User * signed in");
        var project = (await _projectRepository.GetByIdAsync(TestConstants.ProjectId, o => o.Cache(false)))!;
        await _projectRepository.SetStackingSettingsAsync(project, "not a rule");
        var carol = (await RunAsync(CreateLog("User carol signed in"))).Stack!;
        var dave = (await RunAsync(CreateLog("User dave signed in"))).Stack!;

        // Act
        await MergeAsync(carol.Id, [dave.Id], "User * signed in");
        var erin = await RunAsync(CreateLog("User erin signed in"));

        // Assert
        Assert.EndsWith("-> group user-signed-in-2", await GetRulesAsync());
        Assert.Equal(carol.Id, erin.Stack?.Id);
    }

    [Fact]
    public async Task SeparateAsync_MergedTheOtherWayAfterAnUndo_RemovesTheRuleAgain()
    {
        // Arrange
        var alice = (await RunAsync(CreateLog("User alice signed in"))).Stack!;
        var bob = (await RunAsync(CreateLog("User bob signed in"))).Stack!;
        await MergeAsync(alice.Id, [bob.Id], "User * signed in");
        await SeparateAsync(alice.Id, bob.Id);
        await MergeAsync(bob.Id, [alice.Id], "User * signed in");

        // Act
        await SeparateAsync(bob.Id, alice.Id);

        // Assert
        Assert.Null(await GetRulesAsync());
        Assert.Equal(alice.Id, (await RunAsync(CreateLog("User alice signed in"))).Stack?.Id);
        Assert.Equal(bob.Id, (await RunAsync(CreateLog("User bob signed in"))).Stack?.Id);
    }

    [Fact]
    public async Task SeparateAsync_LongMessagesThatDifferAtTheEnd_KeepsGroupingTheOthers()
    {
        // Arrange
        const string message = "Payment provider returned an unexpected error for tenant";
        var first = (await RunAsync(CreateLog($"{message} north"))).Stack!;
        var second = (await RunAsync(CreateLog($"{message} south"))).Stack!;
        var third = (await RunAsync(CreateLog($"{message} west"))).Stack!;
        await MergeAsync(first.Id, [second.Id, third.Id], $"{message} *");

        // Act
        await SeparateAsync(first.Id, second.Id);

        // Assert
        Assert.Equal(second.Id, (await RunAsync(CreateLog($"{message} south"))).Stack?.Id);
        Assert.Equal(first.Id, (await RunAsync(CreateLog($"{message} east"))).Stack?.Id);
    }

    [Fact]
    public async Task SeparateAsync_MergedWithARuleSomeoneWrote_LeavesThatRule()
    {
        // Arrange
        const string rule = "source:Acme.Auth message:\"User * signed in\" -> group sign-ins";
        var alice = (await RunAsync(CreateLog("User alice signed in"))).Stack!;
        var bob = (await RunAsync(CreateLog("User bob signed in"))).Stack!;
        var project = (await _projectRepository.GetByIdAsync(TestConstants.ProjectId, o => o.Cache(false)))!;
        await _projectRepository.SetStackingSettingsAsync(project, rule);
        await MergeAsync(alice.Id, [bob.Id], "User * signed in");

        // Act
        await SeparateAsync(alice.Id, bob.Id);

        // Assert
        Assert.EndsWith($"-> group user-bob-signed-in\n{rule}", await GetRulesAsync());
        Assert.Equal(alice.Id, (await RunAsync(CreateLog("User carol signed in"))).Stack?.Id);
        Assert.Equal(bob.Id, (await RunAsync(CreateLog("User bob signed in"))).Stack?.Id);
    }

    [Fact]
    public async Task SeparateAsync_LongAfterTheMerge_OtherMessagesKeepTheStatusOfTheStackTheyWereIn()
    {
        // Arrange
        var alice = (await RunAsync(CreateLog("User alice signed in"))).Stack!;
        var bob = (await RunAsync(CreateLog("User bob signed in"))).Stack!;
        await MergeAsync(alice.Id, [bob.Id], "User * signed in");
        alice.SetStatus(StackStatus.Ignored);
        await _stackRepository.UpdateStateAsync([alice]);
        TimeProvider.Advance(TimeSpan.FromHours(2));
        var carol = await RunAsync(CreateLog("User carol signed in"));

        // Act
        await SeparateAsync(alice.Id, bob.Id);
        var carolAgain = await RunAsync(CreateLog("User carol signed in"));

        // Assert
        Assert.Equal(alice.Id, carol.Stack?.Id);
        Assert.NotEqual(alice.Id, carolAgain.Stack?.Id);
        Assert.Equal(StackStatus.Ignored, carolAgain.Stack?.Status);
    }

    [Fact]
    public async Task SeparateAsync_MessageTheKeptStackAlsoHas_IsNotTakenFromIt()
    {
        // Arrange
        var warning = CreateLog("Job import finished today");
        warning.Data = new DataDictionary { [Event.KnownDataKeys.Level] = "Warn" };
        var info = (await RunAsync(CreateLog("Job import finished today"))).Stack!;
        var warn = (await RunAsync(warning)).Stack!;
        var export = (await RunAsync(CreateLog("Job export finished today"))).Stack!;
        await MergeAsync(info.Id, [warn.Id, export.Id], "Job * finished today");

        // Act
        await SeparateAsync(info.Id, warn.Id);

        // Assert
        Assert.NotEqual(info.Id, warn.Id);
        Assert.Equal(info.Id, (await RunAsync(CreateLog("Job import finished today"))).Stack?.Id);
        Assert.Equal(info.Id, (await RunAsync(CreateLog("Job cleanup finished today"))).Stack?.Id);
    }

    [Fact]
    public async Task MergeAsync_RepeatedMerge_CountsTheEventsOnce()
    {
        // Arrange
        var target = await AddStackAsync("Acme.Orders.Place");
        var source = await AddStackAsync("Acme.Carts.Checkout");
        await MergeAsync(target.Id, [source.Id]);

        // Act
        var merged = await MergeAsync(target.Id, [source.Id]);
        await RunWorkItemsAsync();

        // Assert
        Assert.Equal(2, merged?.TotalOccurrences);
        Assert.Equal(2, await CountEventsAsync(target.Id));
    }

    [Fact]
    public async Task MergeAsync_PatternOfAnotherStack_SaysWhy()
    {
        // Arrange
        var alice = (await RunAsync(CreateLog("User alice signed in"))).Stack!;
        var bob = (await RunAsync(CreateLog("User bob signed in"))).Stack!;
        var carol = (await RunAsync(CreateLog("User carol signed in"))).Stack!;
        var dave = (await RunAsync(CreateLog("User dave signed in"))).Stack!;
        await MergeAsync(alice.Id, [bob.Id], "User * signed in");

        // Act
        var problem = await SendRequestAsAsync<ValidationProblemDetails>(r => r.Post().AsTestOrganizationUser().AppendPath($"stacks/{carol.Id}/merge")
            .Content(new MergeStacksRequest { StackIds = [dave.Id], MessagePattern = "User * signed in" }).StatusCodeShouldBeUnprocessableEntity());

        // Assert
        Assert.Contains("already go to another stack", Assert.Single(problem!.Errors["message_pattern"]));
    }

    [Fact]
    public async Task GetStackGroupingAsync_StackThatStoppedLongAgo_SuggestsTheOneThatStillHappens()
    {
        // Arrange
        var stopped = await AddStackAsync("Acme.Orders.Place");
        var ongoing = await AddStackAsync("Acme.Carts.Checkout");
        stopped.FirstOccurrence = stopped.FirstOccurrence.SubtractDays(60);
        stopped.LastOccurrence = stopped.LastOccurrence.SubtractDays(45);
        ongoing.FirstOccurrence = ongoing.FirstOccurrence.SubtractDays(50);
        await _stackRepository.SaveAsync([stopped, ongoing], o => o.ImmediateConsistency());

        // Act
        var grouping = await GetGroupingAsync(stopped.Id);

        // Assert
        Assert.Equal(ongoing.Id, Assert.Single(grouping.Duplicates).Id);
    }

    [Fact]
    public async Task MergeAsync_EventsCountedWhileMerging_AreNotLost()
    {
        // Arrange
        var target = await AddStackAsync("Acme.Orders.Place");
        var source = await AddStackAsync("Acme.Carts.Checkout");
        var utcNow = TimeProvider.GetUtcNow().UtcDateTime.AddMinutes(1);
        await _stackRepository.IncrementEventCounterAsync(source.OrganizationId, source.ProjectId, source.Id, utcNow, utcNow, 5);

        // Act
        await _stackRepository.MergeAsync(target, [source], []);

        // Assert
        var merged = await _stackRepository.GetByIdAsync(target.Id, o => o.Cache(false));
        Assert.Equal(7, merged?.TotalOccurrences);
        Assert.Equal(utcNow, merged?.LastOccurrence);
    }

    [Fact]
    public async Task RemoveAllByProjectIdAsync_MergedStacks_AreRemovedToo()
    {
        // Arrange
        var target = await AddStackAsync("Acme.Orders.Place");
        var source = await AddStackAsync("Acme.Carts.Checkout");
        await MergeAsync(target.Id, [source.Id]);

        // Act
        await _stackRepository.RemoveAllByProjectIdAsync(target.OrganizationId, target.ProjectId);

        // Assert
        Assert.Null(await _stackRepository.GetByIdAsync(source.Id, o => o.Cache(false).IncludeSoftDeletes()));
    }

    [Theory]
    [InlineData(StackStatus.Open, false, null, true)]
    [InlineData(StackStatus.Open, true, null, false)]
    [InlineData(StackStatus.Discarded, false, null, false)]
    [InlineData(StackStatus.Discarded, false, "Warn", true)]
    public async Task LearnLogMessages_OneMessageStandsOut_LearnsOnlyWhenItDoesNotMatter(StackStatus status, bool isCritical, string? level, bool expected)
    {
        // Arrange
        string[] names = ["anna", "bob", "carlos", "dewei", "emma", "farid", "grace", "hiro"];
        foreach (string name in names)
            await RunAsync(CreateLog($"User {name} signed in"));

        // One message was decided about long ago, or has another level.
        var other = CreateLog("User ines signed in");
        if (level is not null)
            other.Data = new DataDictionary { [Event.KnownDataKeys.Level] = level };

        var stack = (await RunAsync(other)).Stack!;
        stack.SetStatus(status);
        stack.OccurrencesAreCritical = isCritical;
        stack.LastOccurrence = level is null ? stack.LastOccurrence.SubtractDays(60) : stack.LastOccurrence;
        await _stackRepository.SaveAsync(stack, o => o.ImmediateConsistency());
        await _workItemQueue.EnqueueAsync(new LearnLogMessagesWorkItem { OrganizationId = stack.OrganizationId, ProjectId = stack.ProjectId });

        // Act
        await RunWorkItemsAsync();

        // Assert
        Assert.Equal(expected, await GetRulesAsync() is not null);
        Assert.Equal(StackStatus.Open, (await RunAsync(CreateLog("User jonas signed in"))).Stack?.Status);
    }

    [Theory]
    [InlineData("split vip")]
    [InlineData("group vip")]
    public async Task LearnLogMessages_MessageARuleKeepsApart_StaysApart(string action)
    {
        // Arrange
        var project = await _projectRepository.GetByIdAsync(TestConstants.ProjectId, o => o.Cache(false));
        await _projectRepository.SetStackingSettingsAsync(project!, $"message:\"User ines signed in\" -> {action}", rememberPrevious: false);
        string[] names = ["anna", "bob", "carlos", "dewei", "emma", "farid", "grace", "hiro"];
        foreach (string name in names)
            await RunAsync(CreateLog($"User {name} signed in"));

        var vip = (await RunAsync(CreateLog("User ines signed in"))).Stack!;
        await _workItemQueue.EnqueueAsync(new LearnLogMessagesWorkItem { OrganizationId = vip.OrganizationId, ProjectId = vip.ProjectId });

        // Act
        await RunWorkItemsAsync();

        // Assert
        Assert.Contains("message:\"User * signed in\"", await GetRulesAsync());
        Assert.Equal(vip.Id, (await RunAsync(CreateLog("User ines signed in"))).Stack?.Id);
        Assert.NotEqual(vip.Id, (await RunAsync(CreateLog("User jonas signed in"))).Stack?.Id);
    }

    [Theory]
    [InlineData("Acme.Auth")]
    [InlineData(null)]
    public async Task LearnLogMessages_MessagesArriveAllAtOnce_FindsTheirStacks(string? source)
    {
        // Arrange
        string[] names = ["anna", "bob", "carlos", "dewei", "emma", "farid", "grace", "hiro", "ines", "jonas"];
        var organization = await _organizationRepository.GetByIdAsync(TestConstants.OrganizationId, o => o.Cache(false));
        var project = await _projectRepository.GetByIdAsync(TestConstants.ProjectId, o => o.Cache(false));
        var events = names.Select(n => CreateLog($"User {n} signed in")).ToList();
        events.ForEach(e => e.Source = source);
        await _pipeline.RunAsync(events, organization!, project!);
        var other = CreateLog("User kim signed in");
        other.Source = "Acme.Mail";

        // Act
        await RunWorkItemsAsync();

        // Assert
        string? rules = await GetRulesAsync();
        Assert.StartsWith(StackMergeService.LearnedRuleComment, rules);
        Assert.Contains($"source:{source ?? "\"\""} level:\"\" message:\"User * signed in\"", rules);
        Assert.True((await RunAsync(other)).IsNew);
    }

    [Fact]
    public async Task LearnLogMessages_SeveralSourcesAtOnce_LearnsThemTogetherAndKeepsThemApart()
    {
        // Arrange
        string[] names = ["anna", "bob", "carlos", "dewei", "emma", "farid", "grace", "hiro", "ines", "jonas"];
        string[] sources = ["Acme.Auth", "Acme.Mail", "Acme.Shop"];
        var organization = await _organizationRepository.GetByIdAsync(TestConstants.OrganizationId, o => o.Cache(false));
        var project = await _projectRepository.GetByIdAsync(TestConstants.ProjectId, o => o.Cache(false));
        var events = sources.SelectMany(source => names.Select(name =>
        {
            var ev = CreateLog($"User {name} signed in");
            ev.Source = source;
            return ev;
        })).ToList();
        await _pipeline.RunAsync(events, organization!, project!);
        var workItemQueue = (InMemoryQueue<WorkItemData>)_workItemQueue;
        int queued = workItemQueue.GetEntries().Count(e => e.Value.Type.Contains(nameof(LearnLogMessagesWorkItem), StringComparison.Ordinal));

        // Act
        await RunWorkItemsAsync();

        // Assert
        Assert.Equal(1, queued);
        string? rules = await GetRulesAsync();
        Assert.All(sources, source => Assert.Contains($"source:{source} level:\"\" message:\"User * signed in\"", rules));
        var stacks = await _stackRepository.FindAsync(q => q.Project(TestConstants.ProjectId).FieldEquals(s => s.Type, Stack.KnownTypes.Log));
        Assert.Equal(sources, stacks.Documents.Select(s => s.SignatureInfo.GetString("Source")).Order());
        Assert.All(stacks.Documents, s => Assert.Equal(names.Length, s.TotalOccurrences));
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
        await SendRequestAsync(r => r.Delete().AsFreeOrganizationUser().AppendPath($"stacks/{first.Id}/not-duplicates/{second.Id}").StatusCodeShouldBeNotFound());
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
        // Groups found while the stacks are marked as different leave them out.
        await _cache.RemoveAsync(StackDuplicateService.GetGroupsCacheKey(first.OrganizationId, null));
        var dismissed = await GetGroupsAsync();
        var dismissedGrouping = await GetGroupingAsync(second.Id);
        var otherDismissedGrouping = await GetGroupingAsync(first.Id);
        // The other stack remembers the decision, and taking it back works from either one.
        await SendRequestAsync(r => r.Delete().AsTestOrganizationUser().AppendPath($"stacks/{second.Id}/not-duplicates/{first.Id}").StatusCodeShouldBeOk());
        var suggestedAgain = await GetGroupsAsync();

        // Assert
        var group = Assert.Single(groups);
        Assert.Equal(first.Id, group.Stack.Id);
        var duplicate = Assert.Single(group.Duplicates);
        Assert.Equal(second.Id, duplicate.Id);
        Assert.Equal(["Same exception type: PaymentException", "Same message"], duplicate.Reasons);
        Assert.Equal(first.Id, Assert.Single(grouping.Duplicates).Id);
        Assert.Equal("PaymentException errors in Acme.Carts.Checkout.", grouping.Explanation);
        Assert.Empty(dismissed);
        Assert.Empty(dismissedGrouping.Duplicates);
        Assert.Empty(grouping.NotDuplicates);
        Assert.Equal(first.Id, Assert.Single(dismissedGrouping.NotDuplicates).Id);
        Assert.Equal(second.Id, Assert.Single(otherDismissedGrouping.NotDuplicates).Id);
        Assert.Equal(first.Id, Assert.Single(suggestedAgain).Stack.Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MergeAsync_StackSomeoneSaidIsDifferentFromAnother_KeepsThemApart(bool decidedOnMergedStack)
    {
        // Arrange
        var target = await AddStackAsync("Acme.Orders.Place");
        var source = await AddStackAsync("Acme.Carts.Checkout");
        var other = await AddStackAsync("Acme.Invoices.Send");
        var (decided, different) = decidedOnMergedStack ? (source, other) : (other, source);
        await _stackRepository.AddNotDuplicatesAsync(decided, [different.Id]);

        // Act
        await MergeAsync(target.Id, [source.Id]);

        // Assert
        var merged = await _stackRepository.GetByIdAsync(target.Id, o => o.Cache(false));
        Assert.NotNull(merged);
        Assert.True(merged.IsNotDuplicateOf(other));
        Assert.False(merged.IsNotDuplicateOf(source));
    }

    [Theory]
    [InlineData(StackStatus.Open, true)]
    [InlineData(StackStatus.Ignored, false)]
    public async Task MergeStacksWorkItem_StackSomeoneDecidedAbout_IsLeftAlone(StackStatus status, bool expected)
    {
        // Arrange
        var target = await AddStackAsync("Acme.Orders.Place");
        var source = await AddStackAsync("Acme.Carts.Checkout");
        source.SetStatus(status);
        await _stackRepository.UpdateStateAsync([source]);
        await _workItemQueue.EnqueueAsync(new MergeStacksWorkItem { OrganizationId = source.OrganizationId, ProjectId = source.ProjectId, TargetStackId = target.Id, SourceStackId = source.Id });

        // Act
        await RunWorkItemsAsync();

        // Assert
        var stack = await _stackRepository.GetByIdAsync(source.Id, o => o.Cache(false).IncludeSoftDeletes());
        Assert.Equal(expected, String.Equals(stack?.MergedIntoStackId, target.Id, StringComparison.Ordinal));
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
        await RunWorkItemsAsync();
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
    public async Task CleanupAsync_StackSeparatedBeforeItsLateEventsMove_KeepsItsEvents()
    {
        // Arrange
        var target = await AddStackAsync("Acme.Orders.Place");
        var source = await AddStackAsync("Acme.Carts.Checkout");
        await MergeAsync(target.Id, [source.Id]);
        await RunWorkItemsAsync();
        var late = CreateError("Acme.Carts.Checkout");
        late.StackId = source.Id;
        await _eventRepository.AddAsync(late, o => o.ImmediateConsistency());
        await _cleanupJob.RunAsync(TestCancellationToken);

        // Act
        await SeparateAsync(target.Id, source.Id);
        await RunWorkItemsAsync();

        // Assert
        Assert.Equal(1, await CountEventsAsync(target.Id));
        Assert.Equal(2, await CountEventsAsync(source.Id));
    }

    [Fact]
    public async Task SeparateAsync_StackThatCameAlongWithAnother_StaysSeparateWhenThatOneComesBack()
    {
        // Arrange
        var target = await AddStackAsync("Acme.Orders.Place");
        var middle = await AddStackAsync("Acme.Carts.Checkout");
        var first = await AddStackAsync("Acme.Payments.Charge");
        await MergeAsync(middle.Id, [first.Id]);
        await MergeAsync(target.Id, [middle.Id]);
        await RunWorkItemsAsync();
        await SeparateAsync(target.Id, first.Id);

        // Act
        await SeparateAsync(target.Id, middle.Id);
        await RunWorkItemsAsync();

        // Assert
        foreach (var stack in new[] { target, middle, first })
        {
            Assert.Equal(1, (await _stackRepository.GetByIdAsync(stack.Id, o => o.Cache(false)))?.TotalOccurrences);
            Assert.Equal(1, await CountEventsAsync(stack.Id));
        }

        Assert.Equal(first.Id, (await RunAsync(CreateError("Acme.Payments.Charge"))).Stack?.Id);
    }

    [Fact]
    public async Task SeparateAsync_FormerStackMergedBeforeTheEventsMoved_FindsThemThere()
    {
        // Arrange
        var target = await AddStackAsync("Acme.Orders.Place");
        var middle = await AddStackAsync("Acme.Carts.Checkout");
        var first = await AddStackAsync("Acme.Payments.Charge");
        var mergedUtc = TimeProvider.GetUtcNow().UtcDateTime;
        await MergeAsync(middle.Id, [first.Id]);
        await RunWorkItemsAsync();
        await SeparateAsync(middle.Id, first.Id);

        // The events of the other merge move first.
        await _workItemQueue.DeleteQueueAsync();
        await MergeAsync(target.Id, [middle.Id]);
        await RunWorkItemsAsync();
        await _workItemQueue.EnqueueAsync(new MoveStackEventsWorkItem { OrganizationId = first.OrganizationId, ProjectId = first.ProjectId, StackIds = [first.Id], TargetStackId = middle.Id, SeparatedFromMergeUtc = mergedUtc });

        // Act
        await RunWorkItemsAsync();

        // Assert
        Assert.Equal(1, await CountEventsAsync(first.Id));
        Assert.Equal(2, await CountEventsAsync(target.Id));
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

    private Task SeparateAsync(string targetId, string stackId)
        => SendRequestAsync(r => r.Post().AsTestOrganizationUser().AppendPath($"stacks/{targetId}/separate").Content(new SeparateStackRequest { StackId = stackId }).StatusCodeShouldBeOk());

    private async Task<string?> GetRulesAsync()
        => (await _projectRepository.GetByIdAsync(TestConstants.ProjectId, o => o.Cache(false)))?.StackingRules;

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
