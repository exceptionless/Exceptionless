using Exceptionless.Core.Models;
using Exceptionless.Core.Utility;
using Exceptionless.Tests.Extensions;
using Exceptionless.Tests.Utility;
using Foundatio.Repositories;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Exceptionless.Tests.Api.Endpoints;

public partial class EventEndpointTests
{
    [Fact]
    public async Task GetByReferenceIdAndProjectAsync_WithSameReferenceInTwoProjects_ReturnsOnlyEventsOfThatProject()
    {
        // Arrange
        string referenceId = Guid.NewGuid().ToString("N");
        await CreateDataAsync(d =>
        {
            d.Event().TestProject().ReferenceId(referenceId).Message("requested project");
            d.Event().TestProject().ReferenceId(Guid.NewGuid().ToString("N")).Message("other reference");
            d.Event().FreeProject().ReferenceId(referenceId).Message("other project");
        });

        // Act
        var events = await SendRequestAsAsync<IReadOnlyCollection<PersistentEvent>>(r => r
            .AsGlobalAdminUser()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, "events", "by-ref", referenceId)
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(events);
        Assert.Equal("requested project", Assert.Single(events).Message);
    }

    [Theory]
    [InlineData("by-ref")]
    [InlineData("sessions")]
    public async Task GetByReferenceOrSessionIdAsync_WithOnlySuspendedOrganizations_ReturnsNoEvents(string route)
    {
        // Arrange
        string id = Guid.NewGuid().ToString("N");
        await CreateDataAsync(d => d.Event().TestProject().ReferenceId(id));
        await SuspendTestOrganizationAsync();

        // Act
        var events = await SendRequestAsAsync<IReadOnlyCollection<PersistentEvent>>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("events", route, id)
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(events);
        Assert.Empty(events);
    }

    [Theory]
    [InlineData("by-ref")]
    [InlineData("sessions")]
    public async Task GetByReferenceOrSessionIdAndProjectAsync_WithSuspendedOrganization_ReturnsUpgradeRequired(string route)
    {
        // Arrange
        await SuspendTestOrganizationAsync();

        // Act
        var problemDetails = await SendRequestAsAsync<ProblemDetails>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, "events", route, "12345678")
            .StatusCodeShouldBeUpgradeRequired()
        );

        // Assert
        Assert.NotNull(problemDetails);
        Assert.Equal("Unable to view event occurrences for the suspended organization.", problemDetails.Title);
    }

    [Theory]
    [InlineData("by-ref")]
    [InlineData("sessions")]
    public async Task GetByReferenceOrSessionIdAndProjectAsync_WithProjectOfAnotherOrganization_ReturnsNotFound(string route)
    {
        // Arrange
        string id = Guid.NewGuid().ToString("N");
        await CreateDataAsync(d => d.Event().FreeProject().ReferenceId(id));

        // Act
        var problemDetails = await SendRequestAsAsync<ProblemDetails>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("projects", SampleDataService.FREE_PROJECT_ID, "events", route, id)
            .StatusCodeShouldBeNotFound()
        );

        // Assert
        Assert.NotNull(problemDetails);
        Assert.Equal("Project not found.", problemDetails.Title);
    }

    [Theory]
    [InlineData("by-ref")]
    [InlineData("sessions")]
    public async Task GetByReferenceOrSessionIdAndProjectAsync_WithMissingOrganization_ReturnsNotFound(string route)
    {
        // Arrange
        await _organizationRepository.RemoveAsync(SampleDataService.FREE_ORG_ID, o => o.ImmediateConsistency());

        // Act
        var problemDetails = await SendRequestAsAsync<ProblemDetails>(r => r
            .AsGlobalAdminUser()
            .AppendPaths("projects", SampleDataService.FREE_PROJECT_ID, "events", route, "12345678")
            .StatusCodeShouldBeNotFound()
        );

        // Assert
        Assert.NotNull(problemDetails);
        Assert.Equal("Organization not found.", problemDetails.Title);
    }

    private async Task SuspendTestOrganizationAsync()
    {
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(organization);

        organization.IsSuspended = true;
        organization.SuspensionCode = SuspensionCode.Billing;
        organization.SuspensionDate = TimeProvider.GetUtcNow().UtcDateTime;
        organization.SuspendedByUserId = TestConstants.UserId;
        await _organizationRepository.SaveAsync(organization, o => o.ImmediateConsistency().Cache());
    }
}
