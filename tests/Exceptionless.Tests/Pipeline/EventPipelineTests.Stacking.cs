using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Queues.Models;
using Exceptionless.Core.Stacking;
using Exceptionless.DateTimeExtensions;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Foundatio.Queues;
using Foundatio.Repositories;
using Xunit;
using DataDictionary = Exceptionless.Core.Models.DataDictionary;

namespace Exceptionless.Tests.Pipeline;

/// <summary>
/// Platform stacking through the whole pipeline: parsing raw stack traces, stacking by the project's stacking version,
/// and starting new stacks after an upgrade.
/// </summary>
public sealed partial class EventPipelineTests
{
    private const string PlaceOrderBuild1 = "   at Acme.Orders.OrderService.<PlaceOrderAsync>d__5.MoveNext() in /src/Acme.Orders/OrderService.cs:line 42\n--- End of stack trace from previous location ---\n   at Acme.Web.Controllers.OrdersController.Create(CreateOrderRequest request) in /src/Acme.Web/Controllers/OrdersController.cs:line 31\n   at Microsoft.AspNetCore.Routing.EndpointMiddleware.Invoke(HttpContext httpContext)";
    private const string PlaceOrderBuild2 = "   at Acme.Orders.OrderService.<PlaceOrderAsync>d__9.MoveNext() in /app/src/Acme.Orders/OrderService.cs:line 57\n--- End of stack trace from previous location ---\n   at Acme.Web.Controllers.OrdersController.Create(CreateOrderRequest request) in /app/src/Acme.Web/Controllers/OrdersController.cs:line 36\n   at Microsoft.AspNetCore.Routing.EndpointMiddleware.Invoke(HttpContext httpContext)";
    private const string CancelOrder = "   at Acme.Orders.OrderService.CancelOrder(Int32 orderId) in /src/Acme.Orders/OrderService.cs:line 88\n   at Acme.Web.Controllers.OrdersController.Cancel(Int32 id) in /src/Acme.Web/Controllers/OrdersController.cs:line 52";

    [Fact]
    public async Task RunAsync_PlatformStacking_StacksTheSameBugFromDifferentBuildsTogether()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(StackingVersions.Platform);
        var events = new List<PersistentEvent>
        {
            CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", PlaceOrderBuild1),
            CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", PlaceOrderBuild2),
            CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", CancelOrder)
        };

        // Act
        var contexts = await _pipeline.RunAsync(events, organization, project);

        // Assert
        Assert.All(contexts, c => Assert.False(c.HasError, c.ErrorMessage));
        await RefreshDataAsync();
        Assert.Equal(events[0].StackId, events[1].StackId);
        Assert.NotEqual(events[0].StackId, events[2].StackId);

        var stack = await _stackRepository.GetByIdAsync(events[0].StackId);
        Assert.NotNull(stack);
        Assert.Equal("Acme.Orders.OrderService.PlaceOrderAsync", stack.SignatureInfo["Method"]);
        Assert.Equal("System.NullReferenceException", stack.SignatureInfo["ExceptionType"]);

        var stored = await _eventRepository.GetByIdAsync(events[0].Id);
        var error = stored?.GetError(_serializer, _logger);
        Assert.NotNull(error);
        Assert.Equal("dotnet", error.Platform);
        Assert.Equal(PlaceOrderBuild1, error.RawStackTrace);
        Assert.NotNull(error.StackTrace);
        Assert.Equal(3, error.StackTrace.Count);
        Assert.True(error.StackTrace[0].IsSignatureTarget);
        Assert.Equal("OrderService+<PlaceOrderAsync>d__5", error.StackTrace[0].DeclaringType);
        Assert.Equal(42, error.StackTrace[0].LineNumber);
        var targetInfo = error.Data?.GetValue<SettingsDictionary>(Error.KnownDataKeys.TargetInfo, _serializer);
        Assert.Equal("Acme.Orders.OrderService.PlaceOrderAsync", targetInfo?["Method"]);
    }

    [Fact]
    public async Task RunAsync_PlatformStacking_ConvertsSimpleErrorsToParsedErrors()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(StackingVersions.Platform);
        var ev = GenerateEvent(type: Event.KnownTypes.Error);
        ev.Data = new DataDictionary
        {
            [Event.KnownDataKeys.SimpleError] = new SimpleError
            {
                Type = "TypeError",
                Message = "Cannot read properties of undefined (reading 'id')",
                StackTrace = "TypeError: Cannot read properties of undefined (reading 'id')\n    at submitOrder (https://shop.example.com/src/cart/checkout.ts:42:31)\n    at HTMLButtonElement.onClick (https://shop.example.com/src/cart/CartPage.tsx:88:7)"
            }
        };

        // Act
        var context = await _pipeline.RunAsync(ev, organization, project);

        // Assert
        Assert.False(context.HasError, context.ErrorMessage);
        await RefreshDataAsync();
        var stored = await _eventRepository.GetByIdAsync(ev.Id);
        Assert.NotNull(stored);
        Assert.Null(stored.GetSimpleError(_serializer, _logger));
        var error = stored.GetError(_serializer, _logger);
        Assert.NotNull(error);
        Assert.Equal("javascript", error.Platform);
        Assert.Equal(2, error.StackTrace?.Count);
        Assert.Equal("Cannot read properties of undefined (reading 'id')", stored.Message);

        var stack = await _stackRepository.GetByIdAsync(ev.StackId);
        Assert.Equal("src/cart/checkout.ts:submitOrder", stack?.SignatureInfo["Method"]);
    }

    [Fact]
    public async Task RunAsync_PlatformStackingWithMessageInSignature_KeepsTheRealMessageInTheTarget()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(StackingVersions.Platform);
        var ev = GenerateEvent(type: Event.KnownTypes.Error);
        ev.Data = new DataDictionary
        {
            [Event.KnownDataKeys.SimpleError] = new SimpleError
            {
                Type = "OrderSyncException",
                Message = "Order 48213 failed to sync",
                StackTrace = "Error: Order 48213 failed to sync\n    at sync.ts:42:13"
            }
        };

        // Act
        var context = await _pipeline.RunAsync(ev, organization, project);

        // Assert
        Assert.False(context.HasError, context.ErrorMessage);
        await RefreshDataAsync();
        var stack = await _stackRepository.GetByIdAsync(ev.StackId);
        Assert.Equal("Order <n> failed to sync", stack?.SignatureInfo["Message"]);

        var stored = await _eventRepository.GetByIdAsync(ev.Id);
        var targetInfo = stored?.GetError(_serializer, _logger)?.Data?.GetValue<SettingsDictionary>(Error.KnownDataKeys.TargetInfo, _serializer);
        Assert.Equal("Order 48213 failed to sync", targetInfo?["Message"]);
    }

    [Fact]
    public async Task RunAsync_LegacyProject_KeepsLegacyStackingForRawAndSimpleErrors()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(stackingVersion: null);
        var raw = CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", CancelOrder);
        var simple = GenerateEvent(type: Event.KnownTypes.Error);
        simple.Data = new DataDictionary
        {
            [Event.KnownDataKeys.SimpleError] = new SimpleError { Type = "TypeError", Message = "x is undefined", StackTrace = "at run (https://app.example.com/app.js:1:2)" }
        };

        // Act
        var contexts = await _pipeline.RunAsync([raw, simple], organization, project);

        // Assert
        Assert.All(contexts, c => Assert.False(c.HasError, c.ErrorMessage));
        await RefreshDataAsync();
        var rawStack = await _stackRepository.GetByIdAsync(raw.StackId);
        Assert.Equal("Acme.Orders.OrderService.CancelOrder(Int32 orderId)", rawStack?.SignatureInfo["Method"]);
        Assert.Equal(LegacyStackSignature.ComputeHash(rawStack!.SignatureInfo), rawStack.SignatureHash);

        var simpleStack = await _stackRepository.GetByIdAsync(simple.StackId);
        Assert.Equal("at run (https://app.example.com/app.js:1:2)".ToSHA1(), simpleStack?.SignatureInfo["StackTrace"]);
        var storedSimple = await _eventRepository.GetByIdAsync(simple.Id);
        Assert.NotNull(storedSimple?.GetSimpleError(_serializer, _logger));
    }

    [Fact]
    public async Task RunAsync_AfterVersionChange_StartsANewStackThatKeepsTheOldStacksStatus()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(stackingVersion: null);
        var legacyEvent = CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", PlaceOrderBuild1);
        await _pipeline.RunAsync(legacyEvent, organization, project);
        await RefreshDataAsync();
        var legacyStack = await _stackRepository.GetByIdAsync(legacyEvent.StackId);
        Assert.NotNull(legacyStack);
        legacyStack.Status = StackStatus.Ignored;
        legacyStack.OccurrencesAreCritical = true;
        legacyStack.References.Add("https://tracker.example.com/ORD-42");
        await _stackRepository.SaveAsync(legacyStack, o => o.ImmediateConsistency());
        string legacyHash = legacyStack.SignatureHash;

        project.StackingVersion = StackingVersions.Platform;
        project.StackingVersionChangedUtc = TimeProvider.GetUtcNow().UtcDateTime;
        var upgradedEvent = CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", PlaceOrderBuild1);

        // Act
        var context = await _pipeline.RunAsync(upgradedEvent, organization, project);

        // Assert
        Assert.True(context.IsNew);
        Assert.NotEqual(legacyStack.Id, upgradedEvent.StackId);
        var unchanged = await _stackRepository.GetByIdAsync(legacyStack.Id);
        Assert.NotNull(unchanged);
        Assert.Equal(legacyHash, unchanged.SignatureHash);
        Assert.Equal(StackStatus.Ignored, unchanged.Status);
        var continued = await _stackRepository.GetByIdAsync(upgradedEvent.StackId);
        Assert.NotNull(continued);
        Assert.Equal(StackStatus.Ignored, continued.Status);
        Assert.True(continued.OccurrencesAreCritical);
        Assert.Contains("https://tracker.example.com/ORD-42", continued.References);
        Assert.Equal(legacyStack.Id, context.PreviousStack?.Id);
    }

    [Fact]
    public async Task RunAsync_AfterVersionChange_ReportsAnErrorOnlySeenInAnEnvironmentThatDoesNotNotify()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(stackingVersion: null);
        project.Environments = [new ProjectEnvironment { Name = "dev", Notify = false }, new ProjectEnvironment { Name = "production", Notify = true }];
        project.NotificationSettings[TestConstants.UserId] = new NotificationSettings { ReportNewErrors = true };
        var legacyEvent = CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", PlaceOrderBuild1);
        legacyEvent.Environment = "dev";
        await _pipeline.RunAsync(legacyEvent, organization, project);
        await RefreshDataAsync();
        project.StackingVersion = StackingVersions.Platform;
        project.StackingVersionChangedUtc = TimeProvider.GetUtcNow().UtcDateTime.SubtractDays(3);
        var queue = GetService<IQueue<EventNotification>>();
        long before = (await queue.GetQueueStatsAsync()).Enqueued;
        var first = CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", PlaceOrderBuild1);
        first.Environment = "production";
        var second = CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", PlaceOrderBuild1);
        second.Environment = "production";

        // Act
        var firstContext = await _pipeline.RunAsync(first, organization, project);
        long afterFirst = (await queue.GetQueueStatsAsync()).Enqueued;
        await RefreshDataAsync();
        await _pipeline.RunAsync(second, organization, project);
        long afterSecond = (await queue.GetQueueStatsAsync()).Enqueued;

        // Assert
        Assert.NotNull(firstContext.PreviousStack);
        Assert.Equal(1, afterFirst - before);
        Assert.Equal(afterFirst, afterSecond);
    }

    [Fact]
    public async Task RunAsync_AfterVersionChange_DiscardsErrorsWhoseOldStackWasDiscarded()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(stackingVersion: null);
        var legacyEvent = CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", PlaceOrderBuild1);
        await _pipeline.RunAsync(legacyEvent, organization, project);
        await RefreshDataAsync();
        var legacyStack = await _stackRepository.GetByIdAsync(legacyEvent.StackId);
        Assert.NotNull(legacyStack);
        legacyStack.Status = StackStatus.Discarded;
        await _stackRepository.SaveAsync(legacyStack, o => o.ImmediateConsistency());

        project.StackingVersion = StackingVersions.Platform;
        project.StackingVersionChangedUtc = TimeProvider.GetUtcNow().UtcDateTime.SubtractDays(3);
        project.NotificationSettings[TestConstants.UserId] = new NotificationSettings { ReportNewErrors = true };
        var queue = GetService<IQueue<EventNotification>>();
        long before = (await queue.GetQueueStatsAsync()).Enqueued;
        var upgradedEvent = CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", PlaceOrderBuild1);

        // Act
        var context = await _pipeline.RunAsync(upgradedEvent, organization, project);

        // Assert
        Assert.True(context.IsDiscarded);
        Assert.Equal(0, (await queue.GetQueueStatsAsync()).Enqueued - before);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAsync_AfterVersionChangeCombinesADiscardedAndAnOpenStack_KeepsTheOpenOnesErrors(bool discardedRecursFirst)
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(stackingVersion: null);
        var discarded = CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", PlaceOrderBuild1);
        var open = CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", PlaceOrderBuild2);
        await _pipeline.RunAsync([discarded, open], organization, project);
        await RefreshDataAsync();
        Assert.NotEqual(discarded.StackId, open.StackId);
        var legacyStack = await _stackRepository.GetByIdAsync(discarded.StackId);
        Assert.NotNull(legacyStack);
        legacyStack.SetStatus(StackStatus.Discarded);
        await _stackRepository.SaveAsync(legacyStack, o => o.ImmediateConsistency());
        project.StackingVersion = StackingVersions.Platform;
        project.StackingVersionChangedUtc = TimeProvider.GetUtcNow().UtcDateTime;
        string[] traces = discardedRecursFirst ? [PlaceOrderBuild1, PlaceOrderBuild2] : [PlaceOrderBuild2, PlaceOrderBuild1];

        // Act
        var first = await _pipeline.RunAsync(CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", traces[0]), organization, project);
        await RefreshDataAsync();
        var second = await _pipeline.RunAsync(CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", traces[1]), organization, project);
        await RefreshDataAsync();

        // Assert
        Assert.Equal(discardedRecursFirst, first.IsDiscarded);
        Assert.False(second.IsDiscarded);
        Assert.Equal(first.Stack?.Id, second.Stack?.Id);
        var combined = await _stackRepository.GetByIdAsync(second.Stack!.Id);
        Assert.Equal(StackStatus.Open, combined?.Status);
        Assert.Null(combined?.PreviousStackId);
        Assert.NotNull(await _eventRepository.GetByIdAsync(second.Event.Id));
    }

    [Fact]
    public async Task RunAsync_CombinedStackReopenedByAnotherWorker_KeepsTheOpenOnesErrors()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(stackingVersion: null);
        var discarded = CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", PlaceOrderBuild1);
        var open = CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", PlaceOrderBuild2);
        await _pipeline.RunAsync([discarded, open], organization, project);
        await RefreshDataAsync();
        var legacyStack = await _stackRepository.GetByIdAsync(discarded.StackId);
        Assert.NotNull(legacyStack);
        legacyStack.SetStatus(StackStatus.Discarded);
        await _stackRepository.SaveAsync(legacyStack, o => o.ImmediateConsistency());
        project.StackingVersion = StackingVersions.Platform;
        project.StackingVersionChangedUtc = TimeProvider.GetUtcNow().UtcDateTime;
        var first = await _pipeline.RunAsync(CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", PlaceOrderBuild1), organization, project);
        await RefreshDataAsync();

        // Another worker reopens the stack, but this one's search still returns the discarded copy.
        var stale = await _stackRepository.GetStackBySignatureHashAsync(project.Id, first.SignatureHash!);
        Assert.Equal(StackStatus.Discarded, stale?.Status);
        Assert.True(await _stackRepository.ReopenAsync(stale!));
        var cached = await _stackRepository.GetStackBySignatureHashAsync(project.Id, first.SignatureHash!);
        Assert.Equal(StackStatus.Discarded, cached?.Status);

        // Act
        var second = await _pipeline.RunAsync(CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", PlaceOrderBuild2), organization, project);

        // Assert
        Assert.Equal(first.Stack?.Id, second.Stack?.Id);
        Assert.False(second.IsDiscarded);
        Assert.Equal(StackStatus.Open, second.Stack?.Status);
    }

    [Fact]
    public async Task RunAsync_CombinedStackDiscardedAfterTheVersionChange_StaysDiscarded()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(stackingVersion: null);
        var ignored = CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", PlaceOrderBuild1);
        var open = CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", PlaceOrderBuild2);
        await _pipeline.RunAsync([ignored, open], organization, project);
        await RefreshDataAsync();
        var legacyStack = await _stackRepository.GetByIdAsync(ignored.StackId);
        Assert.NotNull(legacyStack);
        legacyStack.SetStatus(StackStatus.Ignored);
        await _stackRepository.SaveAsync(legacyStack, o => o.ImmediateConsistency());
        project.StackingVersion = StackingVersions.Platform;
        project.StackingVersionChangedUtc = TimeProvider.GetUtcNow().UtcDateTime;
        var first = await _pipeline.RunAsync(CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", PlaceOrderBuild1), organization, project);
        await RefreshDataAsync();
        var combined = await _stackRepository.GetByIdAsync(first.Stack!.Id);
        Assert.NotNull(combined);
        Assert.Equal(legacyStack.Id, combined.PreviousStackId);
        combined.SetStatus(StackStatus.Discarded);
        await _stackRepository.UpdateStateAsync([combined]);

        // Act
        var second = await _pipeline.RunAsync(CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", PlaceOrderBuild2), organization, project);

        // Assert
        Assert.Equal(combined.Id, second.Stack?.Id);
        Assert.True(second.IsDiscarded);
    }

    [Fact]
    public async Task RunAsync_LogsWhoseLevelAndMessageReadTheSameTogether_StackApart()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(StackingVersions.Platform);
        var withLevel = CreateLog("Acme.Search", "info", "Service unavailable");
        var withoutLevel = CreateLog("Acme.Search", null, "infoService unavailable");

        // Act
        var contexts = await _pipeline.RunAsync([withLevel, withoutLevel], organization, project);

        // Assert
        Assert.All(contexts, c => Assert.False(c.HasError, c.ErrorMessage));
        Assert.NotEqual(withLevel.StackId, withoutLevel.StackId);
    }

    [Fact]
    public async Task RunAsync_LogSourceWithTooManyMessageStacks_StacksNewMessagesBySource()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(StackingVersions.Platform);
        var last = CreateLog("Acme.Search", "Info", "Search for apples");
        var cache = GetService<ICacheClient>();
        await cache.SetAsync(AssignToStackAction.GetLogMessageStacksKey(project, last.Source), AssignToStackAction.MaximumLogMessageStacks - 1L);
        var events = new List<PersistentEvent>
        {
            last,
            CreateLog("Acme.Search", "Info", "Search for pears"),
            CreateLog("Acme.Search", "Warn", "Search for plums"),
            CreateLog("Acme.Search", "Info", "Search for apples"),
            CreateLog("Acme.Billing", "Info", "Search for pears")
        };

        // Act
        var contexts = await _pipeline.RunAsync(events, organization, project);

        // Assert
        Assert.All(contexts, c => Assert.False(c.HasError, c.ErrorMessage));
        await RefreshDataAsync();
        Assert.Equal(events[0].StackId, events[3].StackId);
        Assert.Equal(events[1].StackId, events[2].StackId);
        Assert.Equal(3, events.Select(e => e.StackId).Distinct().Count());
        var sourceStack = await _stackRepository.GetByIdAsync(events[1].StackId);
        Assert.Equal("Acme.Search", sourceStack?.Title);
        Assert.Equal(["Type", "Source"], sourceStack?.SignatureInfo.Keys);
    }

    [Fact]
    public async Task RunAsync_LogSourceWithTooManyMessageStacks_KeepsUsingTheMessageStacksItHas()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(StackingVersions.Platform);
        var first = CreateLog("Acme.Search", "Info", "Search for apples");
        await _pipeline.RunAsync(first, organization, project);
        await RefreshDataAsync();
        var cache = GetService<ICacheClient>();
        await cache.SetAsync(AssignToStackAction.GetLogMessageStacksKey(project, first.Source), (long)AssignToStackAction.MaximumLogMessageStacks);
        var again = CreateLog("Acme.Search", "Info", "Search for apples");
        var pears = CreateLog("Acme.Search", "Info", "Search for pears");
        var plums = CreateLog("Acme.Search", "Info", "Search for plums");

        // Act
        var contexts = await _pipeline.RunAsync([again, pears, plums], organization, project);

        // Assert
        Assert.All(contexts, c => Assert.False(c.HasError, c.ErrorMessage));
        Assert.Equal(first.StackId, again.StackId);
        Assert.NotEqual(first.StackId, pears.StackId);
        Assert.Equal(pears.StackId, plums.StackId);
    }

    [Fact]
    public async Task RunAsync_TraceFromAnotherPlatformThanTheHint_RestacksTheSavedEventTheSameWay()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(StackingVersions.Platform);
        var ev = CreateRawError("TypeError", "Cannot read properties of null (reading 'id')", """
            TypeError: Cannot read properties of null (reading 'id')
                at loadCart (https://app.example.com/main.dart.js:4821:19)
                at submitOrder (https://app.example.com/main.dart.js:5120:7)
                at main (https://app.example.com/main.dart.js:9001:3)
            """);
        ((Error)ev.Data![Event.KnownDataKeys.Error]!).Platform = "elixir";
        var calculator = GetService<StackSignatureCalculator>();

        // Act
        var context = await _pipeline.RunAsync(ev, organization, project);

        // Assert
        Assert.False(context.HasError, context.ErrorMessage);
        Assert.Equal(context.Stack!.SignatureHash, calculator.GetErrorSignatureHash(context.Event, StackingVersions.Platform, StackSignatureCalculator.GetSettings(organization, project)));
        Assert.Equal("javascript", calculator.GetPlatform(context.Event));
    }

    [Fact]
    public async Task RunAsync_RuleAddedForALogSourceWithTooManyMessageStacks_StacksByMessageAgain()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(StackingVersions.Platform);
        var cache = GetService<ICacheClient>();
        await cache.SetAsync(AssignToStackAction.GetLogMessageStacksKey(project, "Acme.Search"), (long)AssignToStackAction.MaximumLogMessageStacks);
        var before = CreateLog("Acme.Search", "Info", "Search for apples");
        await _pipeline.RunAsync(before, organization, project);
        project.StackingRules = "-> parameterize \"Search for *\"";
        var apples = CreateLog("Acme.Search", "Info", "Search for apples");
        var pears = CreateLog("Acme.Search", "Info", "Search for pears");

        // Act
        var contexts = await _pipeline.RunAsync([apples, pears], organization, project);

        // Assert
        Assert.All(contexts, c => Assert.False(c.HasError, c.ErrorMessage));
        Assert.NotEqual(before.StackId, apples.StackId);
        Assert.Equal(apples.StackId, pears.StackId);
        Assert.Contains("Message", contexts.First().Stack!.SignatureInfo.Keys);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(25, true)]
    public async Task RunAsync_NewStackAfterVersionChange_NotifiesOnlyAfterTheHold(int hoursSinceChange, bool expectNotification)
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        Assert.True(organization.HasPremiumFeatures);
        var project = CreateProject(StackingVersions.Platform);
        project.StackingVersionChangedUtc = TimeProvider.GetUtcNow().UtcDateTime.SubtractHours(hoursSinceChange);
        project.NotificationSettings[TestConstants.UserId] = new NotificationSettings { ReportNewErrors = true };
        var queue = GetService<IQueue<EventNotification>>();
        long before = (await queue.GetQueueStatsAsync()).Enqueued;
        var ev = CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", CancelOrder);

        // Act
        var context = await _pipeline.RunAsync(ev, organization, project);

        // Assert
        Assert.True(context.IsNew);
        long enqueued = (await queue.GetQueueStatsAsync()).Enqueued - before;
        Assert.Equal(expectNotification ? 1 : 0, enqueued);
    }

    [Fact]
    public async Task RunAsync_NewLogStackDuringTheHold_IsNotReportedAsNew()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(StackingVersions.Platform);
        project.StackingVersionChangedUtc = TimeProvider.GetUtcNow().UtcDateTime.SubtractHours(1);
        project.NotificationSettings[TestConstants.UserId] = new NotificationSettings { ReportNewEvents = true };
        var queue = GetService<IQueue<EventNotification>>();
        long before = (await queue.GetQueueStatsAsync()).Enqueued;
        var ev = CreateLog("Acme.Orders.OrderService", "Info", "Order placed");

        // Act
        var context = await _pipeline.RunAsync(ev, organization, project);

        // Assert
        Assert.True(context.IsNew);
        long enqueued = (await queue.GetQueueStatsAsync()).Enqueued - before;
        Assert.Equal(0, enqueued);
    }

    [Fact]
    public async Task RunAsync_PlatformStacking_StacksLogsBySourceLevelAndMessagePattern()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(StackingVersions.Platform);
        var events = new List<PersistentEvent>
        {
            CreateLog("Acme.Orders.OrderService", "Info", "Order 1234 placed for acme@example.com"),
            CreateLog("Acme.Orders.OrderService", "Information", "Order 5678 placed for bob@example.com"),
            CreateLog("Acme.Orders.OrderService", "Warn", "Order 9012 placed for acme@example.com"),
            CreateLog("Acme.Orders.OrderService", "Info", "Payment declined"),
            CreateLog("Acme.Billing.InvoiceService", "Info", "Order 3456 placed for acme@example.com"),
            CreateLog(null, null, "Cache warmed in 1532ms"),
            CreateLog(null, null, "Cache warmed in 87ms")
        };

        // Act
        var contexts = await _pipeline.RunAsync(events, organization, project);

        // Assert
        Assert.All(contexts, c => Assert.False(c.HasError, c.ErrorMessage));
        await RefreshDataAsync();
        Assert.Equal(events[0].StackId, events[1].StackId);
        Assert.Equal(4, events.Take(5).Select(e => e.StackId).Distinct().Count());
        Assert.Equal(events[5].StackId, events[6].StackId);

        var stack = await _stackRepository.GetByIdAsync(events[0].StackId);
        Assert.NotNull(stack);
        Assert.Equal("Order 1234 placed for acme@example.com", stack.Title);
        Assert.Equal("Acme.Orders.OrderService", stack.SignatureInfo["Source"]);
        Assert.Equal("info", stack.SignatureInfo["Level"]);
        Assert.Equal("Order <n> placed for <email>", stack.SignatureInfo["Message"]);
    }

    [Fact]
    public async Task RunAsync_PlatformStacking_ProjectRulesGroupLogMessages()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(StackingVersions.Platform);
        project.StackingRules = "-> parameterize \"tenant *\"\nmessage:\"Retrying*\" -> group retries";
        var events = new List<PersistentEvent>
        {
            CreateLog("Acme.Jobs", "Info", "Quota exceeded for tenant acme-west"),
            CreateLog("Acme.Jobs", "Info", "Quota exceeded for tenant globex"),
            CreateLog("Acme.Jobs", "Warn", "Retrying the export"),
            CreateLog("Acme.Mail", "Info", "Retrying delivery")
        };

        // Act
        await _pipeline.RunAsync(events, organization, project);

        // Assert
        Assert.Equal(events[0].StackId, events[1].StackId);
        Assert.Equal(events[2].StackId, events[3].StackId);
        Assert.NotEqual(events[0].StackId, events[2].StackId);
    }

    [Fact]
    public async Task RunAsync_LegacyProject_StacksLogsBySource()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(stackingVersion: null);
        var first = CreateLog("Acme.Orders.OrderService", "Info", "Order placed");
        var second = CreateLog("Acme.Orders.OrderService", "Error", "Payment declined");

        // Act
        await _pipeline.RunAsync([first, second], organization, project);

        // Assert
        Assert.Equal(first.StackId, second.StackId);
        var stack = await _stackRepository.GetByIdAsync(first.StackId);
        Assert.Equal("Acme.Orders.OrderService", stack?.Title);
    }

    [Fact]
    public async Task RunAsync_PlatformStacking_StacksNotFoundPathsWithoutIds()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(StackingVersions.Platform);
        var events = new List<PersistentEvent>
        {
            CreateNotFound("GET /products/1234"),
            CreateNotFound("GET /products/5678"),
            CreateNotFound("GET /assets/index-BdSh3kQ9.js"),
            CreateNotFound("GET /assets/index-Cq3x9Lm1.js"),
            CreateNotFound("GET /wp-login.php")
        };

        // Act
        await _pipeline.RunAsync(events, organization, project);

        // Assert
        Assert.Equal(events[0].StackId, events[1].StackId);
        Assert.Equal(events[2].StackId, events[3].StackId);
        Assert.Equal(3, events.Select(e => e.StackId).Distinct().Count());
        var stack = await _stackRepository.GetByIdAsync(events[0].StackId);
        Assert.Equal("GET /products/<n>", stack?.Title);
        Assert.Equal("GET /products/<n>", stack?.SignatureInfo["Source"]);
    }

    [Fact]
    public async Task RunAsync_AfterVersionChange_LogsKeepAnIgnoredSourceIgnoredButStartNewStacksOtherwise()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(stackingVersion: null);
        var noisy = CreateLog("Acme.Noisy", "Info", "Tick 1");
        var orders = CreateLog("Acme.Orders", "Info", "Order 1 placed");
        await _pipeline.RunAsync([noisy, orders], organization, project);
        await RefreshDataAsync();
        var noisyStack = await _stackRepository.GetByIdAsync(noisy.StackId);
        Assert.NotNull(noisyStack);
        noisyStack.Status = StackStatus.Ignored;
        await _stackRepository.SaveAsync(noisyStack, o => o.ImmediateConsistency());

        project.StackingVersion = StackingVersions.Platform;
        project.StackingVersionChangedUtc = TimeProvider.GetUtcNow().UtcDateTime.SubtractDays(3);
        var noisyAfter = CreateLog("Acme.Noisy", "Info", "Tick 2");
        var ordersAfter = CreateLog("Acme.Orders", "Info", "Order 2 placed");

        // Act
        var contexts = (await _pipeline.RunAsync([noisyAfter, ordersAfter], organization, project)).ToList();

        // Assert
        Assert.NotEqual(noisy.StackId, noisyAfter.StackId);
        Assert.Equal(StackStatus.Ignored, contexts[0].Stack?.Status);
        Assert.Equal(noisyStack.Id, contexts[0].PreviousStack?.Id);
        Assert.NotEqual(orders.StackId, ordersAfter.StackId);
        Assert.Null(contexts[1].PreviousStack);
        Assert.Equal(StackStatus.Open, contexts[1].Stack?.Status);
    }

    [Fact]
    public async Task RunAsync_PlatformStacking_TitlesWrapperStacksWithTheWrappedError()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(StackingVersions.Platform);
        var ev = GenerateEvent(type: Event.KnownTypes.Error);
        ev.Message = null;
        ev.Data = new DataDictionary
        {
            [Event.KnownDataKeys.Error] = new Error
            {
                Type = "Microsoft.EntityFrameworkCore.DbUpdateException",
                Message = "An error occurred while saving the entity changes. See the inner exception for details.",
                RawStackTrace = "   at Microsoft.EntityFrameworkCore.DbContext.SaveChangesAsync(Boolean acceptAllChangesOnSuccess, CancellationToken cancellationToken)\n   at Acme.Users.UserService.RegisterAsync(RegisterRequest request) in /src/Acme.Users/UserService.cs:line 58",
                StackTrace = [],
                Inner = new InnerError { Type = "Microsoft.Data.SqlClient.SqlException", Message = "Violation of UNIQUE KEY constraint 'UQ_Users_Email'.", StackTrace = [] }
            }
        };

        // Act
        var context = await _pipeline.RunAsync(ev, organization, project);

        // Assert
        Assert.False(context.HasError, context.ErrorMessage);
        Assert.Equal("Violation of UNIQUE KEY constraint 'UQ_Users_Email'.", context.Stack?.Title);
        Assert.Equal("Microsoft.Data.SqlClient.SqlException", context.Stack?.SignatureInfo["ExceptionType"]);
        Assert.Equal("An error occurred while saving the entity changes. See the inner exception for details.", ev.Message);
    }

    [Fact]
    public async Task RunAsync_PlatformStacking_ManualStackingStillWins()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(StackingVersions.Platform);
        var first = CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", PlaceOrderBuild1);
        var second = CreateRawError("System.InvalidOperationException", "Something else", CancelOrder);
        first.SetManualStackingKey("checkout");
        second.SetManualStackingKey("checkout");

        // Act
        await _pipeline.RunAsync([first, second], organization, project);

        // Assert
        Assert.Equal(first.StackId, second.StackId);
        var stack = await _stackRepository.GetByIdAsync(first.StackId);
        Assert.Equal("checkout", stack?.SignatureInfo["ManualStackingKey"]);
    }

    private Project CreateProject(int? stackingVersion)
    {
        var project = _projectData.GenerateSampleProject();
        project.StackingVersion = stackingVersion;
        return project;
    }

    private PersistentEvent CreateLog(string? source, string? level, string message)
    {
        var ev = GenerateEvent(type: Event.KnownTypes.Log);
        ev.Source = source;
        ev.Message = message;
        ev.Data = new DataDictionary();
        if (level is not null)
            ev.Data[Event.KnownDataKeys.Level] = level;

        return ev;
    }

    private PersistentEvent CreateNotFound(string source)
    {
        var ev = GenerateEvent(type: Event.KnownTypes.NotFound);
        ev.Source = source;
        ev.Message = null;
        ev.Data = new DataDictionary();
        return ev;
    }

    private PersistentEvent CreateRawError(string type, string message, string rawStackTrace)
    {
        var ev = GenerateEvent(type: Event.KnownTypes.Error);
        ev.Message = null;
        ev.Data = new DataDictionary
        {
            [Event.KnownDataKeys.Error] = new Error { Type = type, Message = message, RawStackTrace = rawStackTrace, StackTrace = [] }
        };

        return ev;
    }
}
