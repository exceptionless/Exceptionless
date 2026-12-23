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
    [InlineData(false, false, null)]
    [InlineData(false, true, new[] { "parent-r" })]
    [InlineData(true, true, new[] { "order-s", "parent-r", "session-r" })]
    public async Task ProcessAsync_WithReferencesAndCustomData_IndexesFieldsAllowedByPlan(bool hasPremiumFeatures, bool hasParentReference, string[]? expectedFields)
    {
        // Arrange
        var data = new DataDictionary { ["@ref:session"] = "12345678", ["order"] = "custom value" };
        if (hasParentReference)
            data["@ref:parent"] = "63cb4802-3e26-48ee-b4b6-3b1a386e83e3";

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
}
