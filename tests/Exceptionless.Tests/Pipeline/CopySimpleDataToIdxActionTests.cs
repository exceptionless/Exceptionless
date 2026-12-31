using Exceptionless.Core;
using Exceptionless.Core.Models;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Tests.Utility;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Pipeline;

public sealed class CopySimpleDataToIdxActionTests(ITestOutputHelper output) : TestWithLoggingBase(output)
{
    [Theory]
    [InlineData(false, new[] { "parent-r" })]
    [InlineData(true, new[] { "order-s", "parent-r", "session-r" })]
    public async Task ProcessAsync_WithReferencesAndCustomData_IndexesFieldsAllowedByPlan(bool hasPremiumFeatures, string[] expectedFields)
    {
        // Arrange
        var data = new DataDictionary { ["@ref:parent"] = "63cb4802-3e26-48ee-b4b6-3b1a386e83e3", ["@ref:session"] = "12345678", ["order"] = "custom value" };
        var context = new EventContext(
            new PersistentEvent { Data = data },
            new Organization { Id = TestConstants.OrganizationId, HasPremiumFeatures = hasPremiumFeatures },
            new Project { Id = TestConstants.ProjectId });
        var action = new CopySimpleDataToIdxAction(new AppOptions { DisabledPipelineActions = [] }, Log);

        // Act
        await action.ProcessAsync(context);

        // Assert
        Assert.Equal(expectedFields, context.Event.Idx?.Keys.Order());
    }

    [Fact]
    public async Task ProcessAsync_WithoutDataOnPaidPlan_IndexesNothing()
    {
        // Arrange
        var context = CreatePaidPlanContext(null);
        var action = new CopySimpleDataToIdxAction(new AppOptions { DisabledPipelineActions = [] }, Log);

        // Act
        await action.ProcessAsync(context);

        // Assert
        Assert.Null(context.Event.Idx);
    }

    [Theory]
    [InlineData(20, 0)]
    [InlineData(21, 1)]
    public async Task ProcessAsync_WithManyFields_WarnsOnlyAboveTwentyFields(int fieldCount, int expectedWarnings)
    {
        // Arrange
        var data = new DataDictionary(Enumerable.Range(1, fieldCount).Select(i => new KeyValuePair<string, object?>($"field{i}", "value")));
        var context = CreatePaidPlanContext(data);
        var action = new CopySimpleDataToIdxAction(new AppOptions { DisabledPipelineActions = [] }, Log);

        // Act
        await action.ProcessAsync(context);

        // Assert
        Assert.Equal(fieldCount, context.Event.Idx?.Count);
        Assert.Equal(expectedWarnings, Log.LogEntries.Count(entry => entry.LogLevel is LogLevel.Warning && entry.Message.Contains($"{fieldCount} indexed fields", StringComparison.Ordinal)));
    }

    private static EventContext CreatePaidPlanContext(DataDictionary? data)
    {
        return new EventContext(
            new PersistentEvent { Data = data },
            new Organization { Id = TestConstants.OrganizationId, HasPremiumFeatures = true },
            new Project { Id = TestConstants.ProjectId });
    }
}
