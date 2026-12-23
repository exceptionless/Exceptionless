using Exceptionless.Core;
using Exceptionless.Core.Models;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Tests.Utility;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Exceptionless.Tests.Pipeline;

public class CopySimpleDataToIdxActionTests
{
    private const string ParentId = "63cb4802-3e26-48ee-b4b6-3b1a386e83e3";

    [Theory]
    [InlineData(false, new[] { "parent-r" })]
    [InlineData(true, new[] { "order-s", "parent-r", "session-r" })]
    public async Task ProcessAsync_WithReferencesAndCustomData_IndexesFieldsAllowedByPlan(bool hasPremiumFeatures, string[] expectedFields)
    {
        // Arrange
        var context = CreateContext(hasPremiumFeatures, new DataDictionary
        {
            ["@ref:parent"] = ParentId,
            ["@ref:session"] = "12345678",
            ["order"] = "custom value"
        });
        var action = CreateAction();

        // Act
        await action.ProcessAsync(context);

        // Assert
        Assert.NotNull(context.Event.Idx);
        Assert.Equal(expectedFields, context.Event.Idx.Keys.Order());
        Assert.Equal(ParentId, context.Event.Idx["parent-r"]);
    }

    [Fact]
    public async Task ProcessAsync_OnFreePlanWithoutParentReference_IndexesNothing()
    {
        // Arrange
        var context = CreateContext(hasPremiumFeatures: false, new DataDictionary { ["order"] = "custom value" });
        var action = CreateAction();

        // Act
        await action.ProcessAsync(context);

        // Assert
        Assert.Null(context.Event.Idx);
    }

    private static CopySimpleDataToIdxAction CreateAction()
    {
        return new CopySimpleDataToIdxAction(new AppOptions { DisabledPipelineActions = [] }, NullLoggerFactory.Instance);
    }

    private static EventContext CreateContext(bool hasPremiumFeatures, DataDictionary data)
    {
        return new EventContext(
            new PersistentEvent { Data = data },
            new Organization { Id = TestConstants.OrganizationId, HasPremiumFeatures = hasPremiumFeatures },
            new Project { Id = TestConstants.ProjectId });
    }
}
