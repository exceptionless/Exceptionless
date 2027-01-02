using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Pipeline;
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
/// Stacking through the whole pipeline: parsing raw stack traces and stacking by the signatures of errors, logs and 404s.
/// </summary>
public sealed partial class EventPipelineTests
{
    private const string PlaceOrderBuild1 = "   at Acme.Orders.OrderService.<PlaceOrderAsync>d__5.MoveNext() in /src/Acme.Orders/OrderService.cs:line 42\n--- End of stack trace from previous location ---\n   at Acme.Web.Controllers.OrdersController.Create(CreateOrderRequest request) in /src/Acme.Web/Controllers/OrdersController.cs:line 31\n   at Microsoft.AspNetCore.Routing.EndpointMiddleware.Invoke(HttpContext httpContext)";
    private const string PlaceOrderBuild2 = "   at Acme.Orders.OrderService.<PlaceOrderAsync>d__9.MoveNext() in /app/src/Acme.Orders/OrderService.cs:line 57\n--- End of stack trace from previous location ---\n   at Acme.Web.Controllers.OrdersController.Create(CreateOrderRequest request) in /app/src/Acme.Web/Controllers/OrdersController.cs:line 36\n   at Microsoft.AspNetCore.Routing.EndpointMiddleware.Invoke(HttpContext httpContext)";
    private const string CancelOrder = "   at Acme.Orders.OrderService.CancelOrder(Int32 orderId) in /src/Acme.Orders/OrderService.cs:line 88\n   at Acme.Web.Controllers.OrdersController.Cancel(Int32 id) in /src/Acme.Web/Controllers/OrdersController.cs:line 52";

    [Fact]
    public async Task RunAsync_StacksTheSameBugFromDifferentBuildsTogether()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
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
    public async Task RunAsync_ConvertsSimpleErrorsToParsedErrors()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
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
    public async Task RunAsync_WithMessageInSignature_KeepsTheRealMessageInTheTarget()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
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
    public async Task RunAsync_LogsWhoseLevelAndMessageReadTheSameTogether_StackApart()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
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
        var project = _projectData.GenerateSampleProject();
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAsync_LogSourceWithTooManyMessageStacks_KeepsUsingTheMessageStacksItHas(bool isSearchable)
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        var first = CreateLog("Acme.Search", "Info", "Search for apples");
        await _pipeline.RunAsync(first, organization, project);
        if (isSearchable)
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
        var project = _projectData.GenerateSampleProject();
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
        Assert.Equal(context.Stack!.SignatureHash, calculator.GetErrorSignatureHash(context.Event, StackSignatureCalculator.GetSettings(organization, project)));
        Assert.Equal("javascript", calculator.GetPlatform(context.Event));
    }

    [Fact]
    public async Task RunAsync_RuleAddedForALogSourceWithTooManyMessageStacks_StacksByMessageAgain()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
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

    [Fact]
    public async Task RunAsync_StacksLogsBySourceLevelAndMessagePattern()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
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
    public async Task RunAsync_ProjectRulesGroupLogMessages()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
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
    public async Task RunAsync_LogSourceThatLogsNames_LearnsToPutItsMessagesInOneStack()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        await _projectRepository.SaveAsync(project, o => o.ImmediateConsistency());
        string[] names = ["anna", "bob", "carlos", "dewei", "emma", "farid", "grace", "hiro", "ines"];
        var events = names.Select(n => CreateLog("Acme.Auth", "Info", $"Customer {n} signed in")).Append(CreateLog("Acme.Auth", "Info", "Signing keys were rotated")).ToList();
        await _pipeline.RunAsync(events, organization, project);
        await RefreshDataAsync();
        var workItemJob = GetService<WorkItemJob>();

        // Act
        var learning = workItemJob.RunUntilEmptyAsync(TestCancellationToken);
        while (!learning.IsCompleted && String.IsNullOrEmpty((await _projectRepository.GetByIdAsync(project.Id, o => o.Cache(false)))!.StackingRules))
            await Task.Delay(20, TestCancellationToken);

        // Another batch loaded the project before it had the rule.
        var meanwhile = CreateLog("Acme.Auth", "Info", "Customer kim signed in");
        await _pipeline.RunAsync(meanwhile, organization, project);
        string meanwhileStackId = meanwhile.StackId;
        await RefreshDataAsync();
        await learning;
        await RefreshDataAsync();
        project = await _projectRepository.GetByIdAsync(project.Id, o => o.Cache(false));
        var later = new List<PersistentEvent> { CreateLog("Acme.Auth", "Info", "Customer jonas signed in"), CreateLog("Acme.Mail", "Info", "Customer jonas signed in"), CreateLog("Acme.Auth", "Error", "Customer jonas signed in") };
        await _pipeline.RunAsync(later, organization, project!);

        // Assert
        await RefreshDataAsync();
        Assert.EndsWith("\nsource:Acme.Auth level:info message:\"Customer * signed in\" -> group customer-signed-in", project!.StackingRules);
        var stack = await _stackRepository.GetByIdAsync(later[0].StackId, o => o.Cache(false));
        Assert.Equal("Customer * signed in", stack?.Title);
        Assert.Equal("Customer * signed in", stack?.SignatureInfo["Message"]);
        Assert.Contains(stack!.Id, events.Select(e => e.StackId));
        var stored = await _eventRepository.GetByIdsAsync(events.Select(e => e.Id).ToArray(), o => o.Cache(false));
        Assert.Equal(names.Length, stored.Count(e => String.Equals(e.StackId, stack.Id, StringComparison.Ordinal)));
        Assert.NotEqual(later[0].StackId, later[1].StackId);
        Assert.NotEqual(later[0].StackId, later[2].StackId);
        Assert.NotEqual(stack.Id, meanwhileStackId);
        Assert.Equal(stack.Id, (await _eventRepository.GetByIdAsync(meanwhile.Id, o => o.Cache(false)))?.StackId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAsync_LogSourceSomeoneDecidedAbout_IsLeftAlone(bool isRuleTurnedOff)
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
        project.StackingRules = isRuleTurnedOff ? "# message:\"Customer * signed in\" -> group customer-signed-in" : null;
        await _projectRepository.SaveAsync(project, o => o.ImmediateConsistency());
        var events = Enumerable.Range(0, 10).Select(i => CreateLog("Acme.Auth", "Info", $"Customer {(char)('a' + i)}nna signed in")).ToList();
        await _pipeline.RunAsync(events, organization, project);
        if (!isRuleTurnedOff)
        {
            var ignored = await _stackRepository.GetByIdAsync(events[0].StackId);
            ignored!.Status = StackStatus.Ignored;
            await _stackRepository.SaveAsync(ignored);
        }

        await RefreshDataAsync();
        var workItemJob = GetService<WorkItemJob>();

        // Act
        await workItemJob.RunUntilEmptyAsync(TestCancellationToken);

        // Assert
        var saved = await _projectRepository.GetByIdAsync(project.Id, o => o.Cache(false));
        Assert.Equal(project.StackingRules, saved!.StackingRules);
    }

    [Fact]
    public async Task RunAsync_StacksNotFoundPathsWithoutIds()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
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
    public async Task RunAsync_TitlesWrapperStacksWithTheWrappedError()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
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
    public async Task RunAsync_ManualStackingStillWins()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = _projectData.GenerateSampleProject();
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
