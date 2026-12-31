using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Plugins.EventProcessor.Default;
using Foundatio.Serializer;
using Xunit;

namespace Exceptionless.Tests.Plugins;

public sealed class ErrorPluginTests : TestWithServices
{
    private readonly SourceMapPlugin _sourceMapPlugin;
    private readonly ErrorPlugin _errorPlugin;
    private readonly AngularPlugin _angularPlugin;
    private readonly ITextSerializer _serializer;

    public ErrorPluginTests(ITestOutputHelper output) : base(output)
    {
        _sourceMapPlugin = GetService<SourceMapPlugin>();
        _errorPlugin = GetService<ErrorPlugin>();
        _angularPlugin = GetService<AngularPlugin>();
        _serializer = GetService<ITextSerializer>();
    }

    [Theory]
    [InlineData(null, null, "Shop.Data.Repository.Save()")]
    [InlineData("Repository.Save, Repository.Load", null, "Shop.Web.Checkout.Submit()")]
    [InlineData(null, "Shop.Web, Shop.Jobs", "Shop.Web.Checkout.Submit()")]
    public async Task EventProcessingAsync_ProjectSettings_SelectStackingMethod(string? commonMethods, string? userNamespaces, string expectedMethod)
    {
        // Arrange
        var error = new Error
        {
            Type = "System.InvalidOperationException",
            Message = "Order failed",
            StackTrace =
            [
                new StackFrame { DeclaringNamespace = "Shop.Data", DeclaringType = "Repository", Name = "Save" },
                new StackFrame { DeclaringNamespace = "Shop.Web", DeclaringType = "Checkout", Name = "Submit" }
            ]
        };
        var context = CreateContext(error);
        if (commonMethods is not null)
            context.SetProperty("CommonMethods", commonMethods);
        if (userNamespaces is not null)
            context.SetProperty("UserNamespaces", userNamespaces);

        // Act
        await _errorPlugin.EventProcessingAsync(context);

        // Assert
        Assert.Equal("Order failed", context.Event.Message);
        Assert.Equal(expectedMethod, context.StackSignatureData["Method"]);
        var target = context.Event.GetError(_serializer, _logger)?.Data?.GetValue<SettingsDictionary>(Error.KnownDataKeys.TargetInfo, _serializer);
        Assert.Equal(expectedMethod, target?["Method"]);
        Assert.Equal("Order failed", target?["Message"]);
    }

    [Theory]
    [InlineData("Possibly unhandled rejection: Order failed", "HttpErrorResponse", "HttpErrorResponse")]
    [InlineData("Possibly unhandled rejection: Order failed", null, "Error")]
    public async Task EventProcessingAsync_UnhandledAngularRejection_StacksByType(string message, string? errorType, string expectedType)
    {
        // Arrange
        var context = CreateContext(new Error { Type = errorType, Message = message });
        context.Event.Message = message;
        context.Event.Data![Event.KnownDataKeys.SubmissionMethod] = "$exceptionHandler";
        context.StackSignatureData.Add("NoStackingInformation", "1");

        // Act
        await _angularPlugin.EventProcessingAsync(context);

        // Assert
        var expected = new Dictionary<string, string> { ["ExceptionType"] = expectedType, ["Source"] = "unhandledRejection" };
        Assert.Equal(expected, context.StackSignatureData);
        var target = context.Event.GetError(_serializer, _logger)?.Data?.GetValue<SettingsDictionary>(Error.KnownDataKeys.TargetInfo, _serializer);
        Assert.Equal("unhandledRejection", target?["Source"]);
    }

    [Theory]
    [InlineData("onerror", "Possibly unhandled rejection: Order failed", "NoStackingInformation")]
    [InlineData("$exceptionHandler", "Possibly unhandled rejection: Order failed", "ExceptionType")]
    [InlineData("$exceptionHandler", "Order failed", "NoStackingInformation")]
    [InlineData("$exceptionHandler", null, "NoStackingInformation")]
    public async Task EventProcessingAsync_OtherAngularError_KeepsSignature(string submissionMethod, string? message, string signatureKey)
    {
        // Arrange
        var context = CreateContext(new Error { Type = "Error", Message = message });
        context.Event.Message = message;
        context.Event.Data![Event.KnownDataKeys.SubmissionMethod] = submissionMethod;
        context.StackSignatureData.Add(signatureKey, "1");

        // Act
        await _angularPlugin.EventProcessingAsync(context);

        // Assert
        Assert.Equal(new Dictionary<string, string> { [signatureKey] = "1" }, context.StackSignatureData);
    }

    [Fact]
    public async Task EventProcessingAsync_ErrorWithoutSourceMap_ConvertsErrorOnce()
    {
        // Arrange
        var context = CreateContext(new Error());
        context.Event.Data![Event.KnownDataKeys.Error] = new Dictionary<string, object?> { ["type"] = "TypeError", ["message"] = "Order failed" };
        await _sourceMapPlugin.EventProcessingAsync(context);
        object? convertedError = context.Event.Data[Event.KnownDataKeys.Error];

        // Act
        await _errorPlugin.EventProcessingAsync(context);

        // Assert
        Assert.Same(convertedError, context.Event.Data[Event.KnownDataKeys.Error]);
        Assert.Equal("TypeError", context.StackSignatureData["ExceptionType"]);
    }

    private static EventContext CreateContext(Error error)
    {
        var ev = new PersistentEvent { Type = Event.KnownTypes.Error, Data = new DataDictionary { [Event.KnownDataKeys.Error] = error } };
        return new EventContext(ev, new Organization(), new Project());
    }
}
