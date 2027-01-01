using Exceptionless.Core.Authorization;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Utility;
using Exceptionless.DateTimeExtensions;
using Exceptionless.Tests.Utility;
using Exceptionless.Web.Mcp;
using Foundatio.Repositories;
using Xunit;

namespace Exceptionless.Tests.Mcp;

public sealed partial class ExceptionlessMcpToolsTests
{
    private static readonly string[] s_stackingScopes = [AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead, AuthorizationRoles.EventsRead, AuthorizationRoles.StacksRead, AuthorizationRoles.StacksWrite];

    [Fact]
    public async Task MergeStacksAsync_FoundDuplicates_CanBeExplainedAndSeparatedAgain()
    {
        // Arrange
        var stack = await AddErrorStackAsync("Acme.Payments.PaymentClient.Charge", 5);
        var duplicate = await AddErrorStackAsync("Acme.Payments.RetryingPaymentClient.Charge", 2);
        var tools = await CreateToolsAsync(s_stackingScopes);

        // Act
        var found = await tools.FindDuplicateStacksAsync(TestConstants.ProjectId);
        var merged = await tools.MergeStacksAsync(stack.Id, [duplicate.Id]);
        var grouping = await tools.GetStackGroupingAsync(stack.Id);
        var separated = await tools.SeparateStackAsync(stack.Id, duplicate.Id);
        var afterwards = await tools.GetStackGroupingAsync(stack.Id);

        // Assert
        var group = Assert.Single(found.Data!.Items);
        Assert.Equal(stack.Id, group.Stack.Id);
        Assert.Equal(duplicate.Id, Assert.Single(group.Duplicates).Id);
        Assert.Contains("Same message", group.Duplicates[0].Reasons!);
        Assert.True(merged.Ok, merged.Error?.Message);
        Assert.Equal(7, merged.Data!.Stack.TotalOccurrences);
        Assert.Contains("Acme.Payments.PaymentClient.Charge", grouping.Data!.Explanation);
        Assert.Equal(duplicate.Id, Assert.Single(grouping.Data.MergedStacks).Id);
        Assert.Empty(grouping.Data.Duplicates);
        Assert.Equal(duplicate.Id, separated.Data?.Stack.Id);
        Assert.Empty(afterwards.Data!.MergedStacks);
    }

    [Fact]
    public async Task MergeStacksAsync_StackOfAnotherOrganization_ChangesNothing()
    {
        // Arrange
        var stack = await AddErrorStackAsync("Acme.Payments.PaymentClient.Charge", 5);
        var other = await AddErrorStackAsync("Acme.Payments.PaymentClient.Refund", 5, SampleDataService.FREE_ORG_ID, SampleDataService.FREE_PROJECT_ID);
        var tools = await CreateToolsAsync(s_stackingScopes);

        // Act
        var intoOwn = await tools.MergeStacksAsync(stack.Id, [other.Id]);
        var intoOther = await tools.MergeStacksAsync(other.Id, [stack.Id]);

        // Assert
        Assert.False(intoOwn.Ok);
        Assert.Equal(McpErrorCodes.NotAccessible, intoOther.Error?.Code);
        var saved = await _stackRepository.GetByIdAsync(other.Id, o => o.Cache(false));
        Assert.Null(saved?.MergedIntoStackId);
    }

    [Fact]
    public async Task UpdateStackingRulesAsync_AddAndRemove_KeepsTheOtherRules()
    {
        // Arrange
        const string kept = "# Ours.\nnamespace:Acme.Plugins -> app";
        var project = await _projectRepository.GetByIdAsync(TestConstants.ProjectId, o => o.Cache(false));
        project!.StackingRules = $"{kept}\ntype:TimeoutException -> group timeouts";
        await _projectRepository.SaveAsync(project, o => o.ImmediateConsistency().Cache());
        var tools = await CreateToolsAsync(s_stackingScopes);

        // Act
        var tested = await tools.TestStackingRulesAsync("type:Acme.PaymentException -> group payments", ["type:TimeoutException -> group timeouts"], TestConstants.ProjectId);
        var beforeUpdate = await tools.GetStackingRulesAsync(TestConstants.ProjectId);
        var updated = await tools.UpdateStackingRulesAsync("type:Acme.PaymentException -> group payments", ["type:TimeoutException -> group timeouts"], TestConstants.ProjectId);

        // Assert
        Assert.True(tested.Ok, tested.Error?.Message);
        Assert.Equal(project.StackingRules, beforeUpdate.Data?.Rules);
        Assert.Equal($"{kept}\ntype:Acme.PaymentException -> group payments", updated.Data?.Rules);
        var saved = await _projectRepository.GetByIdAsync(TestConstants.ProjectId, o => o.Cache(false));
        Assert.Equal(updated.Data?.Rules, saved?.StackingRules);
    }

    [Theory]
    [InlineData(null, null, "Pass addRules")]
    [InlineData("type:TimeoutException -> squash", null, "squash")]
    [InlineData(null, "type:Missing -> group missing", "The project has no rule 'type:Missing -> group missing'")]
    public async Task UpdateStackingRulesAsync_InvalidChange_SaysWhatToFix(string? addRules, string? removeRule, string expectedError)
    {
        // Arrange
        var tools = await CreateToolsAsync(s_stackingScopes);

        // Act
        var result = await tools.UpdateStackingRulesAsync(addRules, removeRule is null ? null : [removeRule], TestConstants.ProjectId);

        // Assert
        Assert.Equal(McpErrorCodes.InvalidArgument, result.Error?.Code);
        Assert.Contains(expectedError, result.Error?.Message);
    }

    [Fact]
    public async Task StackingTools_ReadOnlyGrant_CannotChangeAnything()
    {
        // Arrange
        var stack = await AddErrorStackAsync("Acme.Payments.PaymentClient.Charge", 5);
        var duplicate = await AddErrorStackAsync("Acme.Payments.RetryingPaymentClient.Charge", 2);
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead, AuthorizationRoles.EventsRead, AuthorizationRoles.StacksRead);

        // Act
        var merged = await tools.MergeStacksAsync(stack.Id, [duplicate.Id]);
        var separated = await tools.SeparateStackAsync(stack.Id, duplicate.Id);
        var updated = await tools.UpdateStackingRulesAsync("type:TimeoutException -> group timeouts", null, TestConstants.ProjectId);

        // Assert
        Assert.All([merged.Error, separated.Error, updated.Error], error => Assert.Equal(McpErrorCodes.Forbidden, error?.Code));
    }

    private Task<Stack> AddErrorStackAsync(string method, int occurrences, string organizationId = TestConstants.OrganizationId, string projectId = TestConstants.ProjectId)
    {
        var utcNow = TimeProvider.GetUtcNow().UtcDateTime;
        string signatureHash = method.ToSHA1();
        return _stackRepository.AddAsync(new Stack
        {
            OrganizationId = organizationId,
            ProjectId = projectId,
            Type = Event.KnownTypes.Error,
            Title = "The payment provider is not answering",
            SignatureHash = signatureHash,
            DuplicateSignature = $"{projectId}:{signatureHash}",
            SignatureInfo = new SettingsDictionary
            {
                ["ExceptionType"] = "Acme.PaymentException",
                ["Method"] = method,
                ["Message"] = "The payment provider is not answering"
            },
            TotalOccurrences = occurrences,
            FirstOccurrence = utcNow.SubtractDays(1),
            LastOccurrence = utcNow
        }, o => o.ImmediateConsistency());
    }
}
