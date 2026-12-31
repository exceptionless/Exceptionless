using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Tests.Utility;
using Foundatio.Serializer;
using Xunit;
using DataDictionary = Exceptionless.Core.Models.DataDictionary;

namespace Exceptionless.Tests.Plugins;

/// <summary>
/// Pins the signature that every existing project groups its errors by. A signature that changes sends known errors to
/// new stacks, which lose their status, so only update an expected value for a change that is meant to do that.
/// Runs every event plugin instead of a specific one, so the tests stay valid when the stacking code moves.
/// </summary>
public sealed class LegacyStackSignatureTests : TestWithServices
{
    private readonly EventPluginManager _plugins;
    private readonly ITextSerializer _serializer;

    public LegacyStackSignatureTests(ITestOutputHelper output) : base(output)
    {
        _plugins = GetService<EventPluginManager>();
        _serializer = GetService<ITextSerializer>();
    }

    public static TheoryData<string, string> ErrorSignatures => new()
    {
        { "FirstUserFrame", "ExceptionType=System.InvalidOperationException;Method=Acme.Orders.OrderService.PlaceOrder()" },
        { "OnlySystemFrames", "ExceptionType=System.InvalidOperationException;Method=System.Data.SqlCommand.Execute()" },
        { "EmptyNamespace", "ExceptionType=TypeError;Method=submitOrder()" },
        { "GenericsAndParameters", "ExceptionType=System.InvalidOperationException;Method=Acme.Orders.OrderService.Cache.Find[TKey,TValue](System.String key, <UnknownType> filter)" },
        { "DefaultCommonMethod", "ExceptionType=System.InvalidOperationException;Method=Acme.Orders.OrderService.PlaceOrder()" },
        { "InnerWithUserFrame", "ExceptionType=System.TimeoutException;Method=Acme.Data.Repository.Load()" },
        { "InnerWithoutUserFrame", "ExceptionType=System.InvalidOperationException;Method=Acme.Orders.OrderService.PlaceOrder()" },
        { "InnerWithoutFrames", "ExceptionType=System.InvalidOperationException;Method=Acme.Orders.OrderService.PlaceOrder()" },
        { "TargetMethodOnly", "ExceptionType=System.TimeoutException;Method=System.Net.Socket.Connect()" },
        { "TypeOnly", "ExceptionType=System.InvalidOperationException" },
        { "NumberAndErrorCode", "ExceptionType=System.Data.SqlException;Method=Acme.Orders.OrderService.PlaceOrder();Number=1205;ErrorCode=-2146232060" },
        { "EmptyExtraProperties", "ExceptionType=System.Data.SqlException;Method=Acme.Orders.OrderService.PlaceOrder()" },
        { "SourceMappedFrameWithoutName", "ExceptionType=TypeError;Method=src/cart.ts:12:4" },
        { "SourceMappedFrameWithoutColumn", "ExceptionType=TypeError;Method=src/cart.ts:12" },
        { "FrameWithoutName", "ExceptionType=TypeError;Method=submitOrder()" },
        { "AngularUnhandledRejection", "ExceptionType=Error;Source=unhandledRejection" },
        { "AngularUnhandledRejectionWithType", "ExceptionType=HttpError" },
        { "SimpleError", "ExceptionType=TypeError;StackTrace=7b0b1f7b40b498bc3d5e44452220367275c2e6bb" },
        { "SimpleErrorWithoutStackTrace", "ExceptionType=TypeError" },
        { "SimpleErrorWithoutType", "StackTrace=7b0b1f7b40b498bc3d5e44452220367275c2e6bb" },
        { "ManualStacking", "Feature=Checkout" }
    };

    [Theory]
    [MemberData(nameof(ErrorSignatures))]
    public async Task EventBatchProcessingAsync_ErrorWithDefaultSettings_KeepsItsSignature(string scenario, string expectedSignature)
    {
        // Arrange
        var context = CreateContext(CreateEvent(scenario));

        // Act
        await _plugins.EventBatchProcessingAsync([context]);

        // Assert
        Assert.False(context.HasError, context.ErrorMessage);
        Assert.Equal(expectedSignature, Format(context.StackSignatureData));
    }

    [Theory]
    [InlineData("UserNamespaces", "Acme.Web", "Method=Acme.Web.OrdersController.Create()")]
    [InlineData("UserNamespaces", " Contoso , Acme.Web ", "Method=Acme.Web.OrdersController.Create()")]
    [InlineData("UserNamespaces", "Contoso", "Method=System.Data.SqlCommand.Execute()")]
    [InlineData("CommonMethods", "OrderService.PlaceOrder", "Method=Acme.Web.OrdersController.Create()")]
    [InlineData("CommonMethods", "OrderService,OrdersController", "Method=System.Data.SqlCommand.Execute()")]
    public async Task EventBatchProcessingAsync_ErrorWithProjectSetting_UsesTheSetting(string setting, string value, string expectedSignature)
    {
        // Arrange
        var context = CreateContext(CreateEvent("FirstUserFrame"), setting, value);

        // Act
        await _plugins.EventBatchProcessingAsync([context]);

        // Assert
        Assert.Equal($"ExceptionType=System.InvalidOperationException;{expectedSignature}", Format(context.StackSignatureData));
    }

    [Fact]
    public async Task EventBatchProcessingAsync_CustomCommonMethods_ReplaceTheDefaultOnes()
    {
        // Arrange
        var context = CreateContext(CreateEvent("DefaultCommonMethod"), "CommonMethods", "OrderService.PlaceOrder");

        // Act
        await _plugins.EventBatchProcessingAsync([context]);

        // Assert
        Assert.Equal("ExceptionType=System.InvalidOperationException;Method=Acme.Data.Entities.SaveChanges()", Format(context.StackSignatureData));
    }

    [Theory]
    [InlineData("$exceptionHandler", "Something else failed")]
    [InlineData("$exceptionHandler", null)]
    [InlineData("onerror", "Possibly unhandled rejection: {}")]
    [InlineData(null, "Possibly unhandled rejection: {}")]
    public async Task EventBatchProcessingAsync_ErrorsWithNothingToStackBy_StartTheirOwnStacks(string? submissionMethod, string? message)
    {
        // Arrange
        var first = CreateContext(CreateErrorEvent(new Error { Message = message }, submissionMethod));
        var second = CreateContext(CreateErrorEvent(new Error { Message = message }, submissionMethod));

        // Act
        await _plugins.EventBatchProcessingAsync([first, second]);

        // Assert
        Assert.Equal("NoStackingInformation", Assert.Single(first.StackSignatureData).Key);
        Assert.Equal("NoStackingInformation", Assert.Single(second.StackSignatureData).Key);
        Assert.NotEqual(first.StackSignatureData["NoStackingInformation"], second.StackSignatureData["NoStackingInformation"]);
    }

    [Fact]
    public async Task EventBatchProcessingAsync_TargetMethod_IsFlaggedAndDescribedByTheTarget()
    {
        // Arrange
        var context = CreateContext(CreateEvent("TargetMethodOnly"));

        // Act
        await _plugins.EventBatchProcessingAsync([context]);

        // Assert
        var error = context.Event.GetError(_serializer, _logger);
        Assert.NotNull(error);
        var target = error.GetStackingTarget();
        Assert.Equal("System.TimeoutException", target.Error.Type);
        Assert.Equal("Connect", target.Method?.Name);
        Assert.True(target.Method?.IsSignatureTarget);
        var targetInfo = error.Data?.GetValue<SettingsDictionary>(Error.KnownDataKeys.TargetInfo, _serializer);
        Assert.Equal("System.Net.Socket.Connect()", targetInfo?["Method"]);
    }

    [Theory]
    [InlineData("FirstUserFrame", "The order failed")]
    [InlineData("SimpleError", "x is undefined")]
    [InlineData("ManualStacking", "The order failed")]
    public async Task EventBatchProcessingAsync_EventWithoutMessage_TakesTheErrorMessage(string scenario, string expectedMessage)
    {
        // Arrange
        var context = CreateContext(CreateEvent(scenario));

        // Act
        await _plugins.EventBatchProcessingAsync([context]);

        // Assert
        Assert.Equal(expectedMessage, context.Event.Message);
    }

    private static string Format(IDictionary<string, string> signature) => String.Join(';', signature.Select(s => $"{s.Key}={s.Value}"));

    private static EventContext CreateContext(PersistentEvent ev, string? setting = null, string? value = null)
    {
        var organization = new Organization { Id = TestConstants.OrganizationId };
        var project = new Project { Id = TestConstants.ProjectId, OrganizationId = organization.Id, Data = new DataDictionary() };
        ev.OrganizationId = organization.Id;
        ev.ProjectId = project.Id;
        ev.Date = DateTimeOffset.UtcNow;
        var context = new EventContext(ev, organization, project);
        if (setting is null)
            return context;

        // EventPipeline copies the project's data to the context like this before the plugins run.
        project.Data[setting] = value;
        context.SetProperty(setting, value!);
        return context;
    }

    private static PersistentEvent CreateEvent(string scenario)
    {
        var placeOrder = CreateFrame("Acme.Orders", "OrderService", "PlaceOrder");
        var createController = CreateFrame("Acme.Web", "OrdersController", "Create");
        var systemFrame = CreateFrame("System.Data", "SqlCommand", "Execute");
        var submitOrder = CreateFrame(null, null, "submitOrder");

        switch (scenario)
        {
            case "FirstUserFrame":
                return CreateErrorEvent(CreateError(systemFrame, placeOrder, createController));
            case "OnlySystemFrames":
                return CreateErrorEvent(CreateError(systemFrame, CreateFrame("Microsoft.Extensions", "Host", "Run")));
            case "EmptyNamespace":
                return CreateErrorEvent(new Error { Type = "TypeError", StackTrace = [submitOrder] });
            case "GenericsAndParameters":
                var find = CreateFrame("Acme.Orders", "OrderService+Cache", "Find");
                find.GenericArguments = ["TKey", "TValue"];
                find.Parameters = [new Parameter { Type = "System.String", Name = "key" }, new Parameter { Name = "filter" }];
                return CreateErrorEvent(CreateError(find));
            case "DefaultCommonMethod":
                return CreateErrorEvent(CreateError(CreateFrame("Acme.Data", "Entities", "SaveChanges"), placeOrder));
            case "InnerWithUserFrame":
                return CreateErrorEvent(CreateError(new InnerError { Type = "System.TimeoutException", StackTrace = [systemFrame, CreateFrame("Acme.Data", "Repository", "Load")] }, placeOrder));
            case "InnerWithoutUserFrame":
                return CreateErrorEvent(CreateError(new InnerError { Type = "System.TimeoutException", StackTrace = [systemFrame] }, placeOrder));
            case "InnerWithoutFrames":
                return CreateErrorEvent(CreateError(new InnerError { Type = "System.TimeoutException", StackTrace = null! }, placeOrder));
            case "TargetMethodOnly":
                var connect = new Method { DeclaringNamespace = "System.Net", DeclaringType = "Socket", Name = "Connect" };
                return CreateErrorEvent(CreateError(new InnerError { Type = "System.TimeoutException", TargetMethod = connect }, systemFrame));
            case "TypeOnly":
                return CreateErrorEvent(CreateError());
            case "NumberAndErrorCode":
                return CreateErrorEvent(CreateSqlError(new Dictionary<string, object> { ["Number"] = 1205, ["ErrorCode"] = -2146232060, ["Server"] = "db" }, placeOrder));
            case "EmptyExtraProperties":
                return CreateErrorEvent(CreateSqlError(null, placeOrder));
            case "SourceMappedFrameWithoutName":
                return CreateErrorEvent(new Error { Type = "TypeError", StackTrace = [CreateSourceMappedFrame(column: 4), submitOrder] });
            case "SourceMappedFrameWithoutColumn":
                return CreateErrorEvent(new Error { Type = "TypeError", StackTrace = [CreateSourceMappedFrame(column: null), submitOrder] });
            case "FrameWithoutName":
                return CreateErrorEvent(new Error { Type = "TypeError", StackTrace = [new StackFrame { FileName = "src/cart.ts", LineNumber = 12 }, submitOrder] });
            case "AngularUnhandledRejection":
                return CreateErrorEvent(new Error { Message = "Possibly unhandled rejection: {}" }, "$exceptionHandler");
            case "AngularUnhandledRejectionWithType":
                return CreateErrorEvent(new Error { Type = "HttpError", Message = "Possibly unhandled rejection: {}" }, "$exceptionHandler");
            case "SimpleError":
                return CreateSimpleErrorEvent("TypeError", "at run (https://app.example.com/app.js:1:2)");
            case "SimpleErrorWithoutStackTrace":
                return CreateSimpleErrorEvent("TypeError", null);
            case "SimpleErrorWithoutType":
                return CreateSimpleErrorEvent(null, "at run (https://app.example.com/app.js:1:2)");
            case "ManualStacking":
                var ev = CreateErrorEvent(CreateError(placeOrder));
                ev.SetManualStackingInfo(new Dictionary<string, string> { ["Feature"] = "Checkout" });
                return ev;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Unknown scenario.");
        }
    }

    private static PersistentEvent CreateErrorEvent(Error error, string? submissionMethod = null)
    {
        var ev = new PersistentEvent { Type = Event.KnownTypes.Error, Data = new DataDictionary { [Event.KnownDataKeys.Error] = error } };
        if (submissionMethod is not null)
            ev.Data[Event.KnownDataKeys.SubmissionMethod] = submissionMethod;

        return ev;
    }

    private static PersistentEvent CreateSimpleErrorEvent(string? type, string? stackTrace) => new()
    {
        Type = Event.KnownTypes.Error,
        Data = new DataDictionary { [Event.KnownDataKeys.SimpleError] = new SimpleError { Type = type, Message = "x is undefined", StackTrace = stackTrace } }
    };

    private static Error CreateError(params StackFrame[] frames) => CreateError(null, frames);

    private static Error CreateError(InnerError? inner, params StackFrame[] frames) => new()
    {
        Type = "System.InvalidOperationException",
        Message = "The order failed",
        Inner = inner,
        StackTrace = [.. frames]
    };

    private static Error CreateSqlError(Dictionary<string, object>? extraProperties, StackFrame frame) => new()
    {
        Type = "System.Data.SqlException",
        StackTrace = [frame],
        Data = new DataDictionary { [Error.KnownDataKeys.ExtraProperties] = extraProperties }
    };

    private static StackFrame CreateFrame(string? declaringNamespace, string? declaringType, string name)
        => new() { DeclaringNamespace = declaringNamespace, DeclaringType = declaringType, Name = name };

    private static StackFrame CreateSourceMappedFrame(int? column) => new()
    {
        FileName = "src/cart.ts",
        LineNumber = 12,
        Column = column,
        Data = new DataDictionary { [StackFrame.KnownDataKeys.SourceMap] = new Dictionary<string, object> { ["source"] = "src/cart.ts" } }
    };
}
