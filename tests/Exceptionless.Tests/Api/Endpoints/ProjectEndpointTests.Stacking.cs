using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Stacking;
using Exceptionless.Core.Utility;
using Exceptionless.Tests.Extensions;
using Exceptionless.Tests.Utility;
using Exceptionless.Web.Models;
using Foundatio.Repositories;
using Microsoft.AspNetCore.Mvc;
using Xunit;
using DataDictionary = Exceptionless.Core.Models.DataDictionary;

namespace Exceptionless.Tests.Api.Endpoints;

public sealed partial class ProjectEndpointTests
{
    private const string StackingPath = "stacking";

    [Fact]
    public async Task GetStackingSettingsAsync_NewProject_UsesTheLatestVersion()
    {
        // Act
        var settings = await SendRequestAsAsync<ProjectStackingSettings>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, StackingPath)
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(settings);
        Assert.Equal(StackingVersions.Latest, settings.Version);
        Assert.Equal(StackingVersions.Latest, settings.LatestVersion);
        Assert.Null(settings.VersionChangedUtc);
        Assert.Null(settings.NotificationsHeldUntilUtc);
        Assert.Equal(StackingVersions.All, settings.Versions.Select(v => v.Version));
    }

    [Fact]
    public async Task ChangeStackingSettingsAsync_ToAnotherVersion_HoldsNewStackNotificationsForADay()
    {
        // Act
        var settings = await SendRequestAsAsync<ProjectStackingSettings>(r => r
            .AsTestOrganizationUser()
            .Put()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, StackingPath)
            .Content(new UpdateProjectStackingSettings { Version = StackingVersions.Legacy })
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(settings);
        Assert.Equal(StackingVersions.Legacy, settings.Version);
        var now = TimeProvider.GetUtcNow().UtcDateTime;
        Assert.Equal(now, settings.VersionChangedUtc!.Value, TimeSpan.FromMinutes(1));
        Assert.Equal(now + StackingVersions.NotificationHoldPeriod, settings.NotificationsHeldUntilUtc!.Value, TimeSpan.FromMinutes(1));

        var project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID);
        Assert.Equal(StackingVersions.Legacy, project!.StackingVersion);
        Assert.Equal(now, project.StackingVersionChangedUtc!.Value, TimeSpan.FromMinutes(1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(99)]
    public async Task ChangeStackingSettingsAsync_WithUnknownVersion_ReturnsUnprocessableEntity(int version)
    {
        // Act
        using var response = await SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .Put()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, StackingPath)
            .Content(new UpdateProjectStackingSettings { Version = version })
            .StatusCodeShouldBeUnprocessableEntity()
        );

        // Assert
        var project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID);
        Assert.Equal(StackingVersions.Latest, project!.StackingVersion);
    }

    [Fact]
    public async Task ChangeStackingSettingsAsync_WithRules_SavesValidRulesAndRejectsInvalidOnes()
    {
        // Arrange
        const string rules = "namespace:Acme.Shared -app\ntype:*TimeoutException -> timeouts";

        // Act
        var saved = await SendRequestAsAsync<ProjectStackingSettings>(r => r
            .AsTestOrganizationUser()
            .Put()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, StackingPath)
            .Content(new UpdateProjectStackingSettings { Rules = rules })
            .StatusCodeShouldBeOk()
        );
        var problem = await SendRequestAsAsync<ValidationProblemDetails>(r => r
            .AsTestOrganizationUser()
            .Put()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, StackingPath)
            .Content(new UpdateProjectStackingSettings { Rules = "color:red -app" })
            .StatusCodeShouldBeUnprocessableEntity()
        );

        // Assert
        Assert.Equal(rules, saved?.Rules);
        Assert.Equal(StackingVersions.Latest, saved?.Version);
        Assert.NotNull(problem);
        Assert.Contains(problem.Errors, e => e.Key == "rules" && e.Value.Any(m => m.StartsWith("Line 1:")));
        var project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID);
        Assert.Equal(rules, project!.StackingRules);
    }

    [Fact]
    public async Task PreviewStackingVersionAsync_LegacyStacksSplitByBuild_ReportsThemCombined()
    {
        // Arrange
        var project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID);
        Assert.NotNull(project);
        project.StackingVersion = StackingVersions.Legacy;
        await _projectRepository.SaveAsync(project, o => o.ImmediateConsistency());
        var organization = await _organizationRepository.GetByIdAsync(project.OrganizationId);
        var pipeline = GetService<EventPipeline>();

        // The legacy algorithm includes the compiler's state machine number, so each build made a new stack.
        var events = new[] { "d__5", "d__9" }.Select(stateMachine => new PersistentEvent
        {
            Type = Event.KnownTypes.Error,
            Date = TimeProvider.GetUtcNow(),
            Data = new DataDictionary
            {
                [Event.KnownDataKeys.Error] = new Error
                {
                    Type = "System.NullReferenceException",
                    Message = "Object reference not set to an instance of an object.",
                    RawStackTrace = $"   at Acme.Orders.OrderService.<PlaceOrderAsync>{stateMachine}.MoveNext() in /src/Acme.Orders/OrderService.cs:line 42",
                    StackTrace = []
                }
            }
        }).ToList();
        await pipeline.RunAsync(events, organization!, project);
        await RefreshDataAsync();

        // Act
        var preview = await SendRequestAsAsync<StackingPreview>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, StackingPath, "preview")
            .QueryString("version", StackingVersions.Platform)
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(preview);
        Assert.NotEqual(events[0].StackId, events[1].StackId);
        Assert.Equal(2, preview.EventsSampled);
        Assert.Equal(2, preview.StacksBefore);
        Assert.Equal(1, preview.StacksAfter);
        Assert.Equal(2, preview.MergedStacks);
        Assert.Equal(0, preview.SplitStacks);
        Assert.Equal([events[0].StackId, events[1].StackId], Assert.Single(preview.Merges).Select(s => s.Id).Order());
    }
}
