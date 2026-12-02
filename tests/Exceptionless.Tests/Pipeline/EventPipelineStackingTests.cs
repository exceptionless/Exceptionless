using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Stacking;
using Foundatio.Repositories;
using Xunit;
using DataDictionary = Exceptionless.Core.Models.DataDictionary;

namespace Exceptionless.Tests.Pipeline;

/// <summary>
/// Platform stacking through the whole pipeline: parsing raw stack traces, stacking by the project's stacking version,
/// and moving stacks to their new signature after an upgrade.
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
    public async Task RunAsync_DuringUpgradeTransition_MovesTheLegacyStackToTheNewSignature()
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
        legacyStack.References.Add("https://github.com/acme/shop/issues/42");
        await _stackRepository.SaveAsync(legacyStack, o => o.ImmediateConsistency());
        string legacyHash = legacyStack.SignatureHash;

        project.StackingVersion = StackingVersions.Platform;
        project.PreviousStackingVersion = StackingVersions.Legacy;
        project.StackingVersionChangedUtc = TimeProvider.GetUtcNow().UtcDateTime;
        var upgradedEvent = CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", PlaceOrderBuild1);
        var laterBuildEvent = CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", PlaceOrderBuild2);

        // Act
        await _pipeline.RunAsync(upgradedEvent, organization, project);
        await RefreshDataAsync();
        await _pipeline.RunAsync(laterBuildEvent, organization, project);
        await RefreshDataAsync();

        // Assert
        Assert.Equal(legacyStack.Id, upgradedEvent.StackId);
        Assert.Equal(legacyStack.Id, laterBuildEvent.StackId);
        var movedStack = await _stackRepository.GetByIdAsync(legacyStack.Id);
        Assert.NotNull(movedStack);
        Assert.NotEqual(legacyHash, movedStack.SignatureHash);
        Assert.Equal("Acme.Orders.OrderService.PlaceOrderAsync", movedStack.SignatureInfo["Method"]);
        Assert.Equal($"{project.Id}:{movedStack.SignatureHash}", movedStack.DuplicateSignature);
        Assert.Equal(StackStatus.Ignored, movedStack.Status);
        Assert.Contains("https://github.com/acme/shop/issues/42", movedStack.References);
        Assert.Null(await _stackRepository.GetStackBySignatureHashAsync(project.Id, legacyHash));
    }

    [Fact]
    public async Task RunAsync_AfterUpgradeTransitionEnds_CreatesNewStacks()
    {
        // Arrange
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var project = CreateProject(stackingVersion: null);
        var legacyEvent = CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", CancelOrder);
        await _pipeline.RunAsync(legacyEvent, organization, project);
        await RefreshDataAsync();

        project.StackingVersion = StackingVersions.Platform;
        project.PreviousStackingVersion = StackingVersions.Legacy;
        project.StackingVersionChangedUtc = TimeProvider.GetUtcNow().UtcDateTime - StackingVersions.TransitionPeriod - TimeSpan.FromDays(1);
        var upgradedEvent = CreateRawError("System.NullReferenceException", "Object reference not set to an instance of an object.", CancelOrder);

        // Act
        await _pipeline.RunAsync(upgradedEvent, organization, project);

        // Assert
        Assert.NotEqual(legacyEvent.StackId, upgradedEvent.StackId);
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
