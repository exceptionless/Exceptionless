using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Plugins.EventProcessor.Default;
using Exceptionless.Core.Stacking;
using Foundatio.Serializer;
using Xunit;

namespace Exceptionless.Tests.Plugins;

/// <summary>
/// Covers stacking for projects on the legacy stacking version.
/// </summary>
public sealed class LegacyStackingPluginTests : TestWithServices
{
    private readonly StackingPlugin _plugin;
    private readonly ITextSerializer _serializer;

    public LegacyStackingPluginTests(ITestOutputHelper output) : base(output)
    {
        _plugin = GetService<StackingPlugin>();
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
            context.Project.Data!["CommonMethods"] = commonMethods;
        if (userNamespaces is not null)
            context.Project.Data!["UserNamespaces"] = userNamespaces;

        // Act
        await _plugin.EventProcessingAsync(context);

        // Assert
        Assert.Equal("Order failed", context.Event.Message);
        Assert.Equal(expectedMethod, context.StackSignatureData["Method"]);
        var target = context.Event.GetError(_serializer, _logger)?.Data?.GetValue<SettingsDictionary>(Error.KnownDataKeys.TargetInfo, _serializer);
        Assert.Equal(expectedMethod, target?["Method"]);
        Assert.Equal("Order failed", target?["Message"]);
    }

    [Fact]
    public async Task EventProcessingAsync_UnhandledAngularRejection_DescribesItInTheTarget()
    {
        // Arrange
        var context = CreateContext(new Error { Message = "Possibly unhandled rejection: Order failed" });
        context.Event.Data![Event.KnownDataKeys.SubmissionMethod] = "$exceptionHandler";

        // Act
        await _plugin.EventProcessingAsync(context);

        // Assert
        var expected = new Dictionary<string, string> { ["ExceptionType"] = "Error", ["Source"] = "unhandledRejection" };
        Assert.Equal(expected, context.StackSignatureData);
        var target = context.Event.GetError(_serializer, _logger)?.Data?.GetValue<SettingsDictionary>(Error.KnownDataKeys.TargetInfo, _serializer);
        Assert.Equal("unhandledRejection", target?["Source"]);
    }

    [Theory]
    [InlineData("HttpErrorResponse", "HttpErrorResponse")]
    [InlineData(null, "Error")]
    public void ApplyAngularUnhandledRejection_NothingElseToStackBy_StacksByType(string? errorType, string expectedType)
    {
        // Arrange
        var signature = new Dictionary<string, string> { ["NoStackingInformation"] = "1" };

        // Act
        bool applied = LegacyStackSignature.ApplyAngularUnhandledRejection(signature, new Error { Type = errorType }, "$exceptionHandler", "Possibly unhandled rejection: Order failed");

        // Assert
        Assert.True(applied);
        Assert.Equal(new Dictionary<string, string> { ["ExceptionType"] = expectedType, ["Source"] = "unhandledRejection" }, signature);
    }

    [Theory]
    [InlineData("onerror", "Possibly unhandled rejection: Order failed", "NoStackingInformation")]
    [InlineData("$exceptionHandler", "Possibly unhandled rejection: Order failed", "ExceptionType")]
    [InlineData("$exceptionHandler", "Order failed", "NoStackingInformation")]
    [InlineData("$exceptionHandler", null, "NoStackingInformation")]
    public void ApplyAngularUnhandledRejection_OtherError_KeepsSignature(string submissionMethod, string? message, string signatureKey)
    {
        // Arrange
        var signature = new Dictionary<string, string> { [signatureKey] = "1" };

        // Act
        bool applied = LegacyStackSignature.ApplyAngularUnhandledRejection(signature, new Error { Type = "Error" }, submissionMethod, message);

        // Assert
        Assert.False(applied);
        Assert.Equal(new Dictionary<string, string> { [signatureKey] = "1" }, signature);
    }

    private static EventContext CreateContext(Error error)
    {
        var ev = new PersistentEvent { Type = Event.KnownTypes.Error, Data = new DataDictionary { [Event.KnownDataKeys.Error] = error } };
        return new EventContext(ev, new Organization(), new Project());
    }
}
