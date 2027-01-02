using Exceptionless.Core.Billing;
using Exceptionless.Core.Models;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Plugins.EventProcessor.Default;
using Exceptionless.Tests.Utility;
using Xunit;

namespace Exceptionless.Tests.Plugins;

public class ManualStackingTests : TestWithServices
{
    private readonly OrganizationData _organizationData;
    private readonly ProjectData _projectData;

    public ManualStackingTests(ITestOutputHelper output) : base(output)
    {
        _organizationData = GetService<OrganizationData>();
        _projectData = GetService<ProjectData>();
    }

    [Theory]
    [MemberData(nameof(StackingData))]
    public async Task AddManualStackSignatureData(string stackingKey, bool willAddManualStackSignature)
    {
        var ev = new PersistentEvent();
        ev.SetManualStackingKey(stackingKey);

        var context = new EventContext(ev, _organizationData.GenerateSampleOrganization(GetService<BillingManager>(), GetService<BillingPlans>()), _projectData.GenerateSampleProject());
        var plugin = GetService<ManualStackingPlugin>();
        await plugin.EventBatchProcessingAsync(new List<EventContext> { context });
        Assert.Equal(willAddManualStackSignature, context.StackSignatureData.Count > 0);
    }

    [Fact]
    public async Task EventProcessingAsync_ManuallyStackedError_KeepsErrorAsSubmitted()
    {
        // Arrange
        var submittedError = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["message"] = "Order failed",
            ["type"] = "System.InvalidOperationException",
            ["region"] = "west"
        };
        var ev = new PersistentEvent { Type = Event.KnownTypes.Error, Data = new DataDictionary { [Event.KnownDataKeys.Error] = submittedError } };
        ev.SetManualStackingKey("orders");

        var billingManager = GetService<BillingManager>();
        var plans = GetService<BillingPlans>();
        var context = new EventContext(ev, _organizationData.GenerateSampleOrganization(billingManager, plans), _projectData.GenerateSampleProject());
        var manualStackingPlugin = GetService<ManualStackingPlugin>();
        var sourceMapPlugin = GetService<SourceMapPlugin>();
        var errorParsingPlugin = GetService<ErrorParsingPlugin>();
        var stackingPlugin = GetService<StackingPlugin>();
        IEventProcessorPlugin[] plugins = [manualStackingPlugin, errorParsingPlugin, sourceMapPlugin, stackingPlugin];

        // Act
        foreach (var plugin in plugins)
            await plugin.EventBatchProcessingAsync([context]);

        // Assert
        Assert.Equal("Order failed", ev.Message);
        Assert.Same(submittedError, ev.Data[Event.KnownDataKeys.Error]);
        Assert.Equal("west", submittedError["region"]);
    }

    public static IEnumerable<object?[]> StackingData => new List<object?[]> {
            new object?[] { "ManualStackData", true },
            new object?[] { null, false },
            new object?[] { String.Empty, false }
        }.ToArray();
}
