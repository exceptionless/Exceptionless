using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Queues.Models;
using Exceptionless.Core.Stacking;
using Exceptionless.DateTimeExtensions;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Foundatio.Jobs;
using Foundatio.Queues;
using Foundatio.Repositories;
using Xunit;
using DataDictionary = Exceptionless.Core.Models.DataDictionary;

namespace Exceptionless.Tests.Pipeline;

/// <summary>
/// What happens to existing stacks when a signature changes, because Exceptionless stacks better or someone changed the
/// project's rules: nobody has to do anything, and no one is told about problems they know.
/// </summary>
public sealed partial class EventPipelineTests
{
    private const string NullReferenceType = "System.NullReferenceException";
    private const string NullReferenceMessage = "Object reference not set to an instance of an object.";

    [Theory]
    [InlineData(StackStatus.Open)]
    [InlineData(StackStatus.Ignored)]
    [InlineData(StackStatus.Discarded)]
    public async Task RunAsync_LegacyStackThatIsOneProblem_KeepsItsStack(StackStatus status)
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateLegacyProject();
        var legacyStack = await AddLegacyStackAsync(organization, project, CreatePlaceOrderError(PlaceOrderBuild1), status);
        var queue = GetService<IQueue<EventNotification>>();
        long notifications = (await queue.GetQueueStatsAsync()).Enqueued;
        var first = CreatePlaceOrderError(PlaceOrderBuild1);
        var second = CreatePlaceOrderError(PlaceOrderBuild2);

        // Act
        var firstContext = await _pipeline.RunAsync(first, organization, project);
        await RefreshDataAsync();
        var secondContext = await _pipeline.RunAsync(second, organization, project);

        // Assert
        Assert.False(firstContext.IsNew);
        Assert.False(secondContext.IsNew);
        Assert.Equal(legacyStack.Id, firstContext.Stack?.Id);
        Assert.Equal(legacyStack.Id, secondContext.Stack?.Id);
        Assert.Equal(status is StackStatus.Discarded, secondContext.IsDiscarded);
        Assert.Equal(notifications, (await queue.GetQueueStatsAsync()).Enqueued);
        var stack = await _stackRepository.GetByIdAsync(legacyStack.Id, o => o.Cache(false));
        Assert.Equal(legacyStack.SignatureHash, stack?.SignatureHash);
        Assert.Equal(firstContext.SignatureHash, Assert.Single(stack!.SignatureAliases!));
        Assert.Equal(status, stack?.Status);
    }

    [Fact]
    public async Task RunAsync_LegacySimpleErrorStack_KeepsItsStack()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateLegacyProject();
        var legacyStack = await AddLegacyStackAsync(organization, project, CreateSimpleError());

        // Act
        var context = await _pipeline.RunAsync(CreateSimpleError(), organization, project);

        // Assert
        Assert.False(context.IsNew);
        Assert.Equal(legacyStack.Id, context.Stack?.Id);
    }

    [Fact]
    public async Task RunAsync_LegacyStackWithMoreThanOneProblem_StartsAStackThatTakesOverWhatPeopleDecided()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateLegacyProject();
        var legacyStack = await AddLegacyStackAsync(organization, project, CreatePlaceOrderError(PlaceOrderBuild1), StackStatus.Ignored, stack =>
        {
            stack.OccurrencesAreCritical = true;
            stack.References.Add("https://tracker.example.com/ORD-42");
        });

        // The old stack mostly got another error.
        await MoveToStackAsync(organization, project, legacyStack, [CreatePlaceOrderError(CancelOrder), CreatePlaceOrderError(CancelOrder)]);
        var queue = GetService<IQueue<EventNotification>>();
        long notifications = (await queue.GetQueueStatsAsync()).Enqueued;

        // Act
        var context = await _pipeline.RunAsync(CreatePlaceOrderError(PlaceOrderBuild1), organization, project);

        // Assert
        Assert.True(context.IsNew);
        Assert.NotEqual(legacyStack.Id, context.Stack?.Id);
        Assert.Equal(notifications, (await queue.GetQueueStatsAsync()).Enqueued);
        var stack = await _stackRepository.GetByIdAsync(context.Stack!.Id);
        Assert.Equal(StackStatus.Ignored, stack?.Status);
        Assert.True(stack?.OccurrencesAreCritical);
        Assert.Contains("https://tracker.example.com/ORD-42", stack!.References);
        Assert.Equal(legacyStack.Id, stack.PreviousStackId);
        Assert.Null((await _stackRepository.GetByIdAsync(legacyStack.Id, o => o.Cache(false)))?.SignatureAliases);
    }

    [Fact]
    public async Task RunAsync_StackSplitFromALegacyStack_KeepsItsErrorsAfterItsStatusChanges()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateLegacyProject();
        var legacyStack = await AddLegacyStackAsync(organization, project, CreatePlaceOrderError(PlaceOrderBuild1));
        await MoveToStackAsync(organization, project, legacyStack, [CreatePlaceOrderError(CancelOrder), CreatePlaceOrderError(CancelOrder)]);
        var split = await _pipeline.RunAsync(CreatePlaceOrderError(PlaceOrderBuild1), organization, project);
        await RefreshDataAsync();
        var stack = await _stackRepository.GetByIdAsync(split.Stack!.Id);
        Assert.NotNull(stack);
        stack.SetStatus(StackStatus.Ignored);
        await _stackRepository.UpdateStateAsync([stack]);

        // Act
        var context = await _pipeline.RunAsync(CreatePlaceOrderError(PlaceOrderBuild1), organization, project);

        // Assert
        Assert.Equal(split.Stack.Id, context.Stack?.Id);
        Assert.NotEqual(legacyStack.Id, context.Stack?.Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAsync_LegacyStacksOfOneProblemWithDifferentStatuses_KeepTheirOwnErrors(bool discardedRecursFirst)
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateLegacyProject();
        var discarded = await AddLegacyStackAsync(organization, project, CreatePlaceOrderError(PlaceOrderBuild1), StackStatus.Discarded);
        var open = await AddLegacyStackAsync(organization, project, CreatePlaceOrderError(PlaceOrderBuild2));
        string[] traces = discardedRecursFirst ? [PlaceOrderBuild1, PlaceOrderBuild2, PlaceOrderBuild1] : [PlaceOrderBuild2, PlaceOrderBuild1, PlaceOrderBuild2];
        var contexts = new List<Exceptionless.Core.Plugins.EventProcessor.EventContext>();

        // Act
        foreach (string trace in traces)
        {
            contexts.Add(await _pipeline.RunAsync(CreatePlaceOrderError(trace), organization, project));
            await RefreshDataAsync();
        }

        // Assert
        Assert.All(contexts.Zip(traces), c => Assert.Equal(String.Equals(c.Second, PlaceOrderBuild1, StringComparison.Ordinal) ? discarded.Id : open.Id, c.First.Stack?.Id));
        Assert.All(contexts.Zip(traces), c => Assert.Equal(String.Equals(c.Second, PlaceOrderBuild1, StringComparison.Ordinal), c.First.IsDiscarded));
    }

    [Theory]
    [InlineData(StackStatus.Fixed)]
    [InlineData(StackStatus.Snoozed)]
    public async Task RunAsync_LegacyStacksOfOneProblemFixedOrSnoozedDifferently_KeepTheirOwnErrors(StackStatus status)
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateLegacyProject();
        var utcNow = TimeProvider.GetUtcNow().UtcDateTime;
        var first = await AddLegacyStackAsync(organization, project, CreatePlaceOrderError(PlaceOrderBuild1), status, stack => Decide(stack, "2.0.0", utcNow.AddDays(1)));
        var second = await AddLegacyStackAsync(organization, project, CreatePlaceOrderError(PlaceOrderBuild2), status, stack => Decide(stack, "3.0.0", utcNow.AddDays(2)));
        await _pipeline.RunAsync(CreatePlaceOrderError(PlaceOrderBuild1), organization, project);
        await RefreshDataAsync();

        // Act
        var context = await _pipeline.RunAsync(CreatePlaceOrderError(PlaceOrderBuild2), organization, project);
        var workItemJob = GetService<WorkItemJob>();
        await workItemJob.RunUntilEmptyAsync(TestCancellationToken);

        // Assert
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(second.Id, context.Stack?.Id);
        Assert.NotNull(await _stackRepository.GetByIdAsync(second.Id, o => o.Cache(false)));

        void Decide(Stack stack, string version, DateTime snoozeUntilUtc)
        {
            if (status is StackStatus.Fixed)
            {
                stack.DateFixed = utcNow;
                stack.FixedInVersion = version;
            }
            else
            {
                stack.SnoozeUntilUtc = snoozeUntilUtc;
            }
        }
    }

    [Fact]
    public async Task RunAsync_LegacyStacksOfOneProblemWithTheSameStatus_AreMerged()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateLegacyProject();
        var first = await AddLegacyStackAsync(organization, project, CreatePlaceOrderError(PlaceOrderBuild1));
        var second = await AddLegacyStackAsync(organization, project, CreatePlaceOrderError(PlaceOrderBuild2));
        await _pipeline.RunAsync(CreatePlaceOrderError(PlaceOrderBuild1), organization, project);
        await RefreshDataAsync();

        // Act
        var context = await _pipeline.RunAsync(CreatePlaceOrderError(PlaceOrderBuild2), organization, project);
        var workItemJob = GetService<WorkItemJob>();
        await workItemJob.RunUntilEmptyAsync(TestCancellationToken);
        await RefreshDataAsync();

        // Assert
        Assert.Equal(first.Id, context.Stack?.Id);
        Assert.Null(await _stackRepository.GetByIdAsync(second.Id, o => o.Cache(false)));
        var stack = await _stackRepository.GetByIdAsync(first.Id, o => o.Cache(false));
        Assert.Contains(second.SignatureHash, stack!.SignatureAliases!);
        Assert.Equal(4, (await _eventRepository.FindAsync(q => q.FieldEquals(e => e.StackId, first.Id))).Total);
        Assert.Equal(0, (await _eventRepository.FindAsync(q => q.FieldEquals(e => e.StackId, second.Id))).Total);
    }

    [Fact]
    public async Task RunAsync_LegacyStackOnlySeenInAnEnvironmentThatDoesNotNotify_IsReportedOnce()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateLegacyProject();
        project.Environments = [new ProjectEnvironment { Name = "dev", Notify = false }, new ProjectEnvironment { Name = "production", Notify = true }];
        await AddLegacyStackAsync(organization, project, CreatePlaceOrderError(PlaceOrderBuild1), change: stack => stack.IsNewNotificationPending = true);
        var queue = GetService<IQueue<EventNotification>>();
        long before = (await queue.GetQueueStatsAsync()).Enqueued;
        var first = CreatePlaceOrderError(PlaceOrderBuild1);
        first.Environment = "production";
        var second = CreatePlaceOrderError(PlaceOrderBuild1);
        second.Environment = "production";

        // Act
        await _pipeline.RunAsync(first, organization, project);
        long afterFirst = (await queue.GetQueueStatsAsync()).Enqueued;
        await RefreshDataAsync();
        await _pipeline.RunAsync(second, organization, project);
        long afterSecond = (await queue.GetQueueStatsAsync()).Enqueued;

        // Assert
        Assert.Equal(1, afterFirst - before);
        Assert.Equal(afterFirst, afterSecond);
    }

    [Fact]
    public async Task RunAsync_ErrorWhoseRuleChanged_KeepsItsStackUntilTheOldSettingsExpire()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        var before = await _pipeline.RunAsync(CreatePlaceOrderError(PlaceOrderBuild1), organization, project);
        var cancelBefore = await _pipeline.RunAsync(CreatePlaceOrderError(CancelOrder), organization, project);
        await RefreshDataAsync();
        project.PreviousStackingSettings = PreviousStackingSettings.Add(null, StackSignatureCalculator.GetSettings(organization, project), TimeProvider.GetUtcNow().UtcDateTime);
        project.StackingRules = "function:*PlaceOrder*,*CancelOrder* -> library";

        // Act
        var after = await _pipeline.RunAsync(CreatePlaceOrderError(PlaceOrderBuild1), organization, project);
        TimeProvider.Advance(PreviousStackingSettings.Lifetime.Add(TimeSpan.FromDays(1)));
        var cancelAfter = await _pipeline.RunAsync(CreatePlaceOrderError(CancelOrder), organization, project);

        // Assert
        Assert.NotEqual(before.SignatureHash, after.SignatureHash);
        Assert.Equal(before.Stack!.Id, after.Stack?.Id);
        Assert.NotEqual(cancelBefore.Stack!.Id, cancelAfter.Stack?.Id);
    }

    [Fact]
    public async Task RunAsync_LogMessagesOfALegacySourceStack_StayIgnoredAndAreOnlyNewsLater()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateLegacyProject();
        project.NotificationSettings[TestConstants.UserId] = new NotificationSettings { ReportNewEvents = true };
        var noisy = await AddLegacyStackAsync(organization, project, CreateLog("Acme.Noisy", "Info", "Tick 1"), StackStatus.Ignored);
        var orders = await AddLegacyStackAsync(organization, project, CreateLog("Acme.Orders", "Info", "Order 1 placed"));
        await AddLegacyStackAsync(organization, project, CreateLog("Acme.Payments", "Info", "Payment 1 received"), change: stack => stack.LastOccurrence = stack.LastOccurrence.SubtractDays(2));
        var queue = GetService<IQueue<EventNotification>>();
        long before = (await queue.GetQueueStatsAsync()).Enqueued;

        // Act
        var ignored = await _pipeline.RunAsync(CreateLog("Acme.Noisy", "Info", "Tick 2"), organization, project);
        var known = await _pipeline.RunAsync(CreateLog("Acme.Orders", "Info", "Order 2 placed"), organization, project);
        long afterKnown = (await queue.GetQueueStatsAsync()).Enqueued;
        var later = await _pipeline.RunAsync(CreateLog("Acme.Payments", "Error", "Payment declined"), organization, project);
        long afterLater = (await queue.GetQueueStatsAsync()).Enqueued;

        // Assert
        Assert.Equal(StackStatus.Ignored, ignored.Stack?.Status);
        Assert.Equal(noisy.Id, ignored.Stack?.PreviousStackId);
        Assert.NotEqual(orders.Id, known.Stack?.Id);
        Assert.Equal(StackStatus.Open, known.Stack?.Status);
        Assert.Equal(before, afterKnown);
        Assert.Null(later.PreviousStack);
        Assert.Equal(1, afterLater - afterKnown);
    }

    private Project CreateLegacyProject()
    {
        var project = _projectData.GenerateSampleProject();
        project.StackingVersion = null;
        project.NotificationSettings[TestConstants.UserId] = new NotificationSettings { ReportNewErrors = true };
        return project;
    }

    private PersistentEvent CreatePlaceOrderError(string trace) => CreateRawError(NullReferenceType, NullReferenceMessage, trace);

    private PersistentEvent CreateSimpleError()
    {
        var ev = GenerateEvent(type: Event.KnownTypes.Error);
        ev.Message = null;
        ev.Data = new DataDictionary
        {
            [Event.KnownDataKeys.SimpleError] = new SimpleError { Type = NullReferenceType, Message = NullReferenceMessage, StackTrace = PlaceOrderBuild1 }
        };

        return ev;
    }

    /// <summary>Saves the event in a stack that has the signature it had before platform-aware stacking.</summary>
    private async Task<Stack> AddLegacyStackAsync(Organization organization, Project project, PersistentEvent ev, StackStatus status = StackStatus.Open, Action<Stack>? change = null)
    {
        var calculator = GetService<StackSignatureCalculator>();
        var cache = GetService<ICacheClient>();
        string hash = ev.IsError()
            ? calculator.GetLegacyErrorSignatureHashes(ev, organization, project, TimeProvider.GetUtcNow().UtcDateTime).Single()
            : new[] { ev.Type!, ev.Source! }.ToSHA1();

        // A project without legacy stacks gives each event a stack of its own here.
        var source = _projectData.GenerateSampleProject();
        source.StackingRules = $"type:* -> split {hash}";
        var context = await _pipeline.RunAsync(ev, organization, source);
        Assert.True(context.IsNew);
        await RefreshDataAsync();

        var stack = await _stackRepository.GetByIdAsync(context.Stack!.Id);
        Assert.NotNull(stack);
        stack.SignatureHash = hash;
        stack.SetStatus(status);
        change?.Invoke(stack);
        await _stackRepository.SaveAsync(stack, o => o.ImmediateConsistency());
        await cache.RemoveAllAsync();
        return stack;
    }

    private async Task MoveToStackAsync(Organization organization, Project project, Stack stack, IReadOnlyCollection<PersistentEvent> events)
    {
        foreach (var ev in events)
            ev.StackId = stack.Id;

        var contexts = await _pipeline.RunAsync(events, organization, project);
        Assert.All(contexts, c => Assert.Equal(stack.Id, c.Event.StackId));
        await RefreshDataAsync();
    }
}
