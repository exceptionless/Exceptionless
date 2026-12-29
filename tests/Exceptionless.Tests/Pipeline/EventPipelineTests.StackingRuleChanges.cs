using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Queues.Models;
using Exceptionless.Core.Stacking;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Foundatio.Queues;
using Foundatio.Repositories;
using Xunit;
using DataDictionary = Exceptionless.Core.Models.DataDictionary;

namespace Exceptionless.Tests.Pipeline;

/// <summary>
/// What happens to the status of a project's stacks when its stacking rules change and known errors start new stacks.
/// </summary>
public sealed partial class EventPipelineTests
{
    private const string NullReference = "Object reference not set to an instance of an object.";
    private const string SplitRule = "type:System.NullReferenceException -> split nulls";
    private const string GroupRule = "type:System.NullReferenceException -> group nulls";

    [Theory]
    [InlineData(StackStatus.Discarded)]
    [InlineData(StackStatus.Ignored)]
    [InlineData(StackStatus.Snoozed)]
    [InlineData(StackStatus.Fixed)]
    [InlineData(StackStatus.Open)]
    public async Task RunAsync_AfterRuleChange_NewStackKeepsWhatPeopleDecided(StackStatus status)
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(StackingVersions.Platform);
        project.NotificationSettings[TestConstants.UserId] = new NotificationSettings { ReportNewErrors = true };
        var old = await CreateStackAsync(organization, project, PlaceOrderBuild1, status);
        ChangeRules(project, SplitRule);
        var queue = GetService<IQueue<EventNotification>>();
        long enqueuedBefore = (await queue.GetQueueStatsAsync()).Enqueued;

        // Act
        var context = await _pipeline.RunAsync(CreateRawError("System.NullReferenceException", NullReference, PlaceOrderBuild1), organization, project);

        // Assert
        Assert.False(context.HasError, context.ErrorMessage);
        Assert.True(context.IsNew);
        // The event has no version, so it's from before the fix and is discarded like on the old stack.
        Assert.Equal(status is StackStatus.Discarded or StackStatus.Fixed, context.IsDiscarded);
        Assert.Equal(old.Id, context.PreviousStack?.Id);
        Assert.Equal(enqueuedBefore, (await queue.GetQueueStatsAsync()).Enqueued);
        await RefreshDataAsync();
        var stack = await _stackRepository.GetByIdAsync(context.Stack!.Id);
        Assert.NotNull(stack);
        Assert.NotEqual(old.Id, stack.Id);
        Assert.Equal(status, stack.Status);
        Assert.Equal(old.SnoozeUntilUtc, stack.SnoozeUntilUtc);
        Assert.Equal(old.DateFixed, stack.DateFixed);
        Assert.Equal(old.FixedInVersion, stack.FixedInVersion);
        Assert.True(stack.OccurrencesAreCritical);
        Assert.Equal("Known problem", stack.Description);
        Assert.Contains("https://tracker.example.com/ORD-42", stack.References);
    }

    [Theory]
    [InlineData("simple")]
    [InlineData("frames")]
    [InlineData("log")]
    public async Task RunAsync_AfterRuleChange_FindsThePreviousStackOfEachKindOfEvent(string kind)
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(StackingVersions.Platform);
        var first = CreateEvent();
        await _pipeline.RunAsync(first, organization, project);
        await DiscardAsync(first.StackId);
        ChangeRules(project, "message:\"*failed*\" -> group failures");

        // Act
        var context = await _pipeline.RunAsync(CreateEvent(), organization, project);

        // Assert
        Assert.False(context.HasError, context.ErrorMessage);
        Assert.True(context.IsNew);
        Assert.True(context.IsDiscarded);
        Assert.Equal(first.StackId, context.PreviousStack?.Id);

        PersistentEvent CreateEvent()
        {
            if (String.Equals(kind, "log", StringComparison.Ordinal))
                return CreateLog("Acme.Orders", "Error", "Order 1 failed to sync");

            var ev = GenerateEvent(type: Event.KnownTypes.Error);
            ev.Data = String.Equals(kind, "simple", StringComparison.Ordinal)
                ? new DataDictionary { [Event.KnownDataKeys.SimpleError] = new SimpleError { Type = "System.TimeoutException", Message = "Order 1 failed to sync", StackTrace = CancelOrder } }
                : new DataDictionary
                {
                    [Event.KnownDataKeys.Error] = new Error
                    {
                        Type = "System.TimeoutException",
                        Message = "Order 1 failed to sync",
                        StackTrace = [new StackFrame { DeclaringNamespace = "Acme.Orders", DeclaringType = "OrderService", Name = "Sync" }]
                    }
                };
            return ev;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAsync_RuleChangeCombinesADiscardedAndAnOpenStack_KeepsTheOpenOnesErrors(bool discardedRecursFirst)
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(StackingVersions.Platform);
        await CreateStackAsync(organization, project, PlaceOrderBuild1, StackStatus.Discarded);
        await CreateStackAsync(organization, project, CancelOrder, StackStatus.Open);
        ChangeRules(project, GroupRule);
        string[] traces = discardedRecursFirst ? [PlaceOrderBuild1, CancelOrder] : [CancelOrder, PlaceOrderBuild1];

        // Act
        var first = await _pipeline.RunAsync(CreateRawError("System.NullReferenceException", NullReference, traces[0]), organization, project);
        await RefreshDataAsync();
        var second = await _pipeline.RunAsync(CreateRawError("System.NullReferenceException", NullReference, traces[1]), organization, project);
        await RefreshDataAsync();

        // Assert
        Assert.Equal(discardedRecursFirst, first.IsDiscarded);
        Assert.False(second.IsDiscarded);
        Assert.Equal(first.Stack!.Id, second.Stack!.Id);
        Assert.Equal(StackStatus.Open, (await _stackRepository.GetByIdAsync(second.Stack.Id))?.Status);
    }

    [Fact]
    public async Task RunAsync_AfterTwoRuleChanges_FindsTheStackFromBeforeBoth()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(StackingVersions.Platform);
        var old = await CreateStackAsync(organization, project, PlaceOrderBuild1, StackStatus.Discarded);
        ChangeRules(project, SplitRule);
        TimeProvider.Advance(TimeSpan.FromHours(1));
        ChangeRules(project, GroupRule);

        // Act
        var context = await _pipeline.RunAsync(CreateRawError("System.NullReferenceException", NullReference, PlaceOrderBuild1), organization, project);

        // Assert
        Assert.True(context.IsDiscarded);
        Assert.Equal(old.Id, context.PreviousStack?.Id);
    }

    [Fact]
    public async Task RunAsync_RuleChangedLongerAgoThanTheRetentionPeriod_StartsAnOpenStack()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(StackingVersions.Platform);
        await CreateStackAsync(organization, project, PlaceOrderBuild1, StackStatus.Discarded);
        ChangeRules(project, SplitRule);
        var expired = Assert.Single(project.PreviousStackingSettings!) with { ReplacedUtc = TimeProvider.GetUtcNow().UtcDateTime - PreviousStackingSettingsExtensions.RetentionPeriod };
        project.PreviousStackingSettings = [expired];

        // Act
        var context = await _pipeline.RunAsync(CreateRawError("System.NullReferenceException", NullReference, PlaceOrderBuild1), organization, project);

        // Assert
        Assert.False(context.IsDiscarded);
        Assert.Null(context.PreviousStack);
        Assert.Equal(StackStatus.Open, context.Stack?.Status);
    }

    [Fact]
    public async Task RunAsync_NewErrorAfterARuleChange_IsStillReportedAsNew()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(StackingVersions.Platform);
        project.NotificationSettings[TestConstants.UserId] = new NotificationSettings { ReportNewErrors = true };
        ChangeRules(project, SplitRule);
        var queue = GetService<IQueue<EventNotification>>();
        long enqueuedBefore = (await queue.GetQueueStatsAsync()).Enqueued;

        // Act
        var context = await _pipeline.RunAsync(CreateRawError("System.NullReferenceException", NullReference, PlaceOrderBuild1), organization, project);

        // Assert
        Assert.Null(context.PreviousStack);
        Assert.Equal(1, (await queue.GetQueueStatsAsync()).Enqueued - enqueuedBefore);
    }

    [Fact]
    public async Task RunAsync_UserNamespacesChange_NewStackKeepsTheStatus()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(StackingVersions.Platform);
        project.Data ??= new DataDictionary();
        var old = await CreateStackAsync(organization, project, PlaceOrderBuild1, StackStatus.Discarded);
        var previous = project.GetStackingSettings(TimeProvider.GetUtcNow().UtcDateTime);
        project.Data[StackSignatureCalculator.UserNamespacesKey] = "Acme.Web";
        project.KeepPreviousStackingSettings(previous);

        // Act
        var context = await _pipeline.RunAsync(CreateRawError("System.NullReferenceException", NullReference, PlaceOrderBuild1), organization, project);

        // Assert
        Assert.True(context.IsNew);
        Assert.True(context.IsDiscarded);
        Assert.Equal(old.Id, context.PreviousStack?.Id);
    }

    [Fact]
    public async Task RunAsync_LogSourceAtTheLimitAfterARuleChange_DoesNotContinueTheStackOfOneMessage()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(StackingVersions.Platform);
        var first = CreateLog("Acme.Orders", "Error", "Order 1 failed to sync");
        await _pipeline.RunAsync(first, organization, project);
        await DiscardAsync(first.StackId);
        ChangeRules(project, "-> parameterize \"failed to *\"");
        var cache = GetService<ICacheClient>();
        await cache.SetAsync(AssignToStackAction.GetLogMessageStacksKey(project, "Acme.Orders"), (long)AssignToStackAction.MaximumLogMessageStacks);

        // Act
        var context = await _pipeline.RunAsync(CreateLog("Acme.Orders", "Error", "Order 1 failed to sync"), organization, project);

        // Assert
        Assert.True(context.IsNew);
        Assert.False(context.IsDiscarded);
        Assert.Null(context.PreviousStack);
    }

    private async Task<Stack> CreateStackAsync(Organization organization, Project project, string stackTrace, StackStatus status)
    {
        var ev = CreateRawError("System.NullReferenceException", NullReference, stackTrace);
        await _pipeline.RunAsync(ev, organization, project);
        await RefreshDataAsync();
        var stack = await _stackRepository.GetByIdAsync(ev.StackId);
        Assert.NotNull(stack);
        var utcNow = TimeProvider.GetUtcNow().UtcDateTime;
        stack.Status = status;
        stack.SnoozeUntilUtc = status is StackStatus.Snoozed ? utcNow.AddDays(1) : null;
        stack.DateFixed = status is StackStatus.Fixed ? utcNow : null;
        stack.FixedInVersion = status is StackStatus.Fixed ? "2.0.0" : null;
        stack.OccurrencesAreCritical = true;
        stack.Description = "Known problem";
        stack.References.Add("https://tracker.example.com/ORD-42");
        return await _stackRepository.SaveAsync(stack, o => o.ImmediateConsistency());
    }

    private async Task DiscardAsync(string stackId)
    {
        await RefreshDataAsync();
        var stack = await _stackRepository.GetByIdAsync(stackId);
        Assert.NotNull(stack);
        stack.Status = StackStatus.Discarded;
        await _stackRepository.SaveAsync(stack, o => o.ImmediateConsistency());
    }

    private void ChangeRules(Project project, string rules)
    {
        var previous = project.GetStackingSettings(TimeProvider.GetUtcNow().UtcDateTime);
        project.StackingRules = rules;
        project.KeepPreviousStackingSettings(previous);
    }
}
