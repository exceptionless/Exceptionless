using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Stacking;
using Exceptionless.Core.Stacking.Rules;
using Exceptionless.Core.Utility;
using Exceptionless.Tests.Extensions;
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
        // Arrange: the sample project is created by ResetDataAsync.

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
    public async Task ChangeStackingSettingsAsync_UpgradeFromLegacy_HoldsNewStackNotificationsForADay()
    {
        // Arrange
        await SetStackingVersionAsync(StackingVersions.Legacy);

        // Act
        var settings = await SendRequestAsAsync<ProjectStackingSettings>(r => r
            .AsTestOrganizationUser()
            .Put()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, StackingPath)
            .Content(new UpdateProjectStackingSettings { Version = StackingVersions.Latest })
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(settings);
        Assert.Equal(StackingVersions.Latest, settings.Version);
        var utcNow = TimeProvider.GetUtcNow().UtcDateTime;
        Assert.Equal(utcNow, settings.VersionChangedUtc!.Value, TimeSpan.FromMinutes(1));
        Assert.Equal(utcNow.Add(StackingVersions.NotificationHoldPeriod), settings.NotificationsHeldUntilUtc!.Value, TimeSpan.FromMinutes(1));

        var project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID);
        Assert.Equal(StackingVersions.Latest, project!.StackingVersion);
        Assert.Equal(utcNow, project.StackingVersionChangedUtc!.Value, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task ChangeStackingSettingsAsync_ToAnOlderVersion_ReturnsUnprocessableEntityAndKeepsTheVersion()
    {
        // Arrange
        var update = new UpdateProjectStackingSettings { Version = StackingVersions.Legacy, Rules = "namespace:Acme.Shared -> library" };

        // Act
        var problem = await SendRequestAsAsync<ValidationProblemDetails>(r => r
            .AsTestOrganizationUser()
            .Put()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, StackingPath)
            .Content(update)
            .StatusCodeShouldBeUnprocessableEntity()
        );

        // Assert
        Assert.NotNull(problem);
        Assert.Contains(problem.Errors, e => String.Equals(e.Key, "version", StringComparison.Ordinal));
        var project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID);
        Assert.Equal(StackingVersions.Latest, project!.StackingVersion);
        Assert.Null(project.StackingVersionChangedUtc);
        Assert.Null(project.StackingRules);
    }

    [Fact]
    public async Task PreviewStackingVersionAsync_OlderVersion_ReturnsUnprocessableEntity()
    {
        // Arrange: the sample project is created by ResetDataAsync.

        // Act
        var problem = await SendRequestAsAsync<ValidationProblemDetails>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, StackingPath, "preview")
            .QueryString("version", StackingVersions.Legacy.ToString())
            .StatusCodeShouldBeUnprocessableEntity()
        );

        // Assert
        Assert.NotNull(problem);
        Assert.Contains(problem.Errors, e => String.Equals(e.Key, "version", StringComparison.Ordinal));
    }

    private async Task SetStackingVersionAsync(int version)
    {
        var project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID);
        Assert.NotNull(project);
        project.StackingVersion = version;
        await _projectRepository.SaveAsync(project, o => o.ImmediateConsistency());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(99)]
    public async Task ChangeStackingSettingsAsync_WithUnknownVersion_ReturnsUnprocessableEntity(int version)
    {
        // Arrange is provided by the theory data.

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
        const string rules = "namespace:Acme.Shared -> library\ntype:*TimeoutException -> group timeouts";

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
        Assert.Contains(problem.Errors, e => String.Equals(e.Key, "rules", StringComparison.Ordinal) && e.Value.Any(m => m.StartsWith("Line 1:")));
        var project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID);
        Assert.Equal(rules, project!.StackingRules);
    }

    [Fact]
    public async Task ChangeStackingSettingsAsync_WithEmptyRules_RemovesTheRules()
    {
        // Arrange
        await SendRequestAsync(r => r.AsTestOrganizationUser().Put().AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, StackingPath)
            .Content(new UpdateProjectStackingSettings { Rules = "namespace:Acme.Shared -> library" }).StatusCodeShouldBeOk());

        // Act
        var settings = await SendRequestAsAsync<ProjectStackingSettings>(r => r
            .AsTestOrganizationUser()
            .Put()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, StackingPath)
            .Content(new UpdateProjectStackingSettings { Rules = "" })
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.Null(settings?.Rules);
        var project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID);
        Assert.Null(project!.StackingRules);
    }

    [Fact]
    public async Task ChangeStackingSettingsAsync_WithEmptyBody_ReturnsUnprocessableEntity()
    {
        // Arrange
        var update = new UpdateProjectStackingSettings();

        // Act
        var problem = await SendRequestAsAsync<ValidationProblemDetails>(r => r
            .AsTestOrganizationUser()
            .Put()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, StackingPath)
            .Content(update)
            .StatusCodeShouldBeUnprocessableEntity()
        );

        // Assert
        Assert.NotNull(problem);
        Assert.Contains(problem.Errors, e => String.Equals(e.Key, "version", StringComparison.Ordinal));
        var project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID);
        Assert.Null(project!.StackingVersionChangedUtc);
    }

    [Fact]
    public async Task StackingEndpoints_ForAnotherOrganizationsProject_ReturnNotFound()
    {
        // Arrange
        string projectId = SampleDataService.TEST_PROJECT_ID;

        // Act
        await SendRequestAsync(r => r.AsFreeOrganizationUser().AppendPaths("projects", projectId, StackingPath).StatusCodeShouldBeNotFound());
        await SendRequestAsync(r => r.AsFreeOrganizationUser().Put().AppendPaths("projects", projectId, StackingPath).Content(new UpdateProjectStackingSettings { Rules = "namespace:Acme -> library" }).StatusCodeShouldBeNotFound());
        await SendRequestAsync(r => r.AsFreeOrganizationUser().AppendPaths("projects", projectId, StackingPath, "preview").StatusCodeShouldBeNotFound());
        await SendRequestAsync(r => r.AsFreeOrganizationUser().Post().AppendPaths("projects", projectId, StackingPath, "test").Content(new TestStackingRules()).StatusCodeShouldBeNotFound());

        // Assert
        var project = await _projectRepository.GetByIdAsync(projectId);
        Assert.Null(project!.StackingRules);
    }

    [Fact]
    public async Task StackingEndpoints_WithClientTokenOrAnonymous_AreRejected()
    {
        // Arrange
        string projectId = SampleDataService.TEST_PROJECT_ID;

        // Act
        await SendRequestAsync(r => r.AsTestOrganizationClientUser().Put().AppendPaths("projects", projectId, StackingPath).Content(new UpdateProjectStackingSettings { Rules = "namespace:Acme -> library" }).StatusCodeShouldBeForbidden());
        await SendRequestAsync(r => r.AsTestOrganizationClientUser().AppendPaths("projects", projectId, StackingPath, "preview").StatusCodeShouldBeForbidden());
        await SendRequestAsync(r => r.AsTestOrganizationClientUser().Post().AppendPaths("projects", projectId, StackingPath, "test").Content(new TestStackingRules()).StatusCodeShouldBeForbidden());
        await SendRequestAsync(r => r.AsAnonymousUser().AppendPaths("projects", projectId, StackingPath).StatusCodeShouldBeUnauthorized());
        await SendRequestAsync(r => r.AsAnonymousUser().Put().AppendPaths("projects", projectId, StackingPath).Content(new UpdateProjectStackingSettings { Rules = "namespace:Acme -> library" }).StatusCodeShouldBeUnauthorized());

        // Assert
        var project = await _projectRepository.GetByIdAsync(projectId);
        Assert.Null(project!.StackingRules);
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
        await _pipeline.RunAsync(events, organization!, project);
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

    [Fact]
    public async Task GetStackingSettingsAsync_BuiltInRules_AreListedByPlatformAndFramework()
    {
        // Arrange: the sample project is created by ResetDataAsync.

        // Act
        var settings = await SendRequestAsAsync<ProjectStackingSettings>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, StackingPath)
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(settings);
        Assert.Empty(settings.DisabledRules);
        Assert.Null(settings.UpgradeRules);
        var efCore = Assert.Single(settings.RuleSets, s => String.Equals(s.Id, "dotnet/efcore", StringComparison.Ordinal));
        Assert.Equal("dotnet", efCore.Platform);
        Assert.Equal("Entity Framework Core", efCore.Title);
        Assert.Contains(efCore.Rules, rule => String.Equals(rule.Text, "type:Microsoft.EntityFrameworkCore.DbUpdateException -> unwrap", StringComparison.Ordinal) && rule.Id.StartsWith("dotnet/efcore:"));
    }

    [Fact]
    public async Task ChangeStackingSettingsAsync_WithDisabledRules_SavesKnownIdsAndRejectsUnknownOnes()
    {
        // Arrange
        var settings = await SendRequestAsAsync<ProjectStackingSettings>(r => r.AsTestOrganizationUser().AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, StackingPath).StatusCodeShouldBeOk());
        string ruleId = settings!.RuleSets.Single(s => String.Equals(s.Id, "dotnet/efcore", StringComparison.Ordinal)).Rules[0].Id;

        // Act
        var saved = await SendRequestAsAsync<ProjectStackingSettings>(r => r
            .AsTestOrganizationUser()
            .Put()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, StackingPath)
            .Content(new UpdateProjectStackingSettings { DisabledRules = ["javascript/jquery", ruleId, ruleId] })
            .StatusCodeShouldBeOk()
        );
        var problem = await SendRequestAsAsync<ValidationProblemDetails>(r => r
            .AsTestOrganizationUser()
            .Put()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, StackingPath)
            .Content(new UpdateProjectStackingSettings { DisabledRules = ["dotnet/nope"] })
            .StatusCodeShouldBeUnprocessableEntity()
        );

        // Assert
        Assert.Equal([ruleId, "javascript/jquery"], saved?.DisabledRules);
        Assert.NotNull(problem);
        Assert.Contains(problem.Errors, e => String.Equals(e.Key, "disabled_rules", StringComparison.Ordinal));
        var project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID);
        Assert.Equal([ruleId, "javascript/jquery"], project!.DisabledStackingRules);
    }

    [Fact]
    public async Task ChangeStackingSettingsAsync_UpgradeFromLegacy_ConvertsCommonMethodsAndKeepsUserNamespaces()
    {
        // Arrange
        var project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID);
        Assert.NotNull(project);
        project.StackingVersion = StackingVersions.Legacy;
        project.StackingRules = "type:*TimeoutException -> group timeouts";
        project.Data ??= new DataDictionary();
        project.Data[StackSignatureCalculator.UserNamespacesKey] = "Acme.Orders";
        project.Data[StackSignatureCalculator.CommonMethodsKey] = "Guard.Against";
        await _projectRepository.SaveAsync(project, o => o.ImmediateConsistency());
        var before = await SendRequestAsAsync<ProjectStackingSettings>(r => r.AsTestOrganizationUser().AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, StackingPath).StatusCodeShouldBeOk());

        // Act
        var settings = await SendRequestAsAsync<ProjectStackingSettings>(r => r
            .AsTestOrganizationUser()
            .Put()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, StackingPath)
            .Content(new UpdateProjectStackingSettings { Version = StackingVersions.Latest })
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.EndsWith("function:*Guard.Against* -> library", before?.UpgradeRules);
        Assert.DoesNotContain("namespace:", before!.UpgradeRules);
        Assert.NotNull(settings);
        Assert.Null(settings.UpgradeRules);
        Assert.StartsWith(before!.UpgradeRules!, settings.Rules);
        Assert.EndsWith("type:*TimeoutException -> group timeouts", settings.Rules);
        project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID);
        Assert.Equal("Acme.Orders", project!.Data![StackSignatureCalculator.UserNamespacesKey]);
    }

    [Theory]
    [InlineData(StackSignatureCalculator.UserNamespacesKey, true)]
    [InlineData("SomethingElse", false)]
    public async Task SetProjectDataAsync_StackingSetting_KeepsThePreviousSettings(string key, bool expectKept)
    {
        // Arrange
        var project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID);
        Assert.NotNull(project);
        project.StackingVersion = StackingVersions.Platform;
        project.Data ??= new DataDictionary();
        project.Data[key] = "Acme.Orders";
        await _projectRepository.SaveAsync(project, o => o.ImmediateConsistency());

        // Act
        await SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .Post()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, "data")
            .QueryString("key", key)
            .Content(new ValueFromBody<string>("Acme.Web"))
            .StatusCodeShouldBeOk());

        // Assert
        project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID, o => o.Cache(false));
        Assert.Equal("Acme.Web", project!.Data![key]);
        Assert.Equal(expectKept ? ["Acme.Orders"] : [], (project.PreviousStackingSettings ?? []).Select(s => s.UserNamespaces));
    }

    [Fact]
    public async Task DeleteProjectDataAsync_UserNamespaces_KeepsThePreviousSettings()
    {
        // Arrange
        var project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID);
        Assert.NotNull(project);
        project.StackingVersion = StackingVersions.Platform;
        project.Data ??= new DataDictionary();
        project.Data[StackSignatureCalculator.UserNamespacesKey] = "Acme.Orders";
        await _projectRepository.SaveAsync(project, o => o.ImmediateConsistency());

        // Act
        await SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .Delete()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, "data")
            .QueryString("key", StackSignatureCalculator.UserNamespacesKey)
            .StatusCodeShouldBeOk());

        // Assert
        project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID, o => o.Cache(false));
        Assert.False(project!.Data!.ContainsKey(StackSignatureCalculator.UserNamespacesKey));
        Assert.Equal("Acme.Orders", Assert.Single(project.PreviousStackingSettings!).UserNamespaces);
    }

    [Fact]
    public async Task TestStackingRulesAsync_DraftRules_ReportsStacksAndRuleHitsWithoutSaving()
    {
        // Arrange
        var project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID);
        var organization = await _organizationRepository.GetByIdAsync(project!.OrganizationId);
        var events = new[] { "Save", "Cancel" }.Select(method => new PersistentEvent
        {
            Type = Event.KnownTypes.Error,
            Date = TimeProvider.GetUtcNow(),
            Data = new DataDictionary
            {
                [Event.KnownDataKeys.Error] = new Error
                {
                    Type = "System.NullReferenceException",
                    Message = "Object reference not set to an instance of an object.",
                    RawStackTrace = $"   at Acme.Orders.OrderService.{method}() in /src/Acme.Orders/OrderService.cs:line 42",
                    StackTrace = []
                }
            }
        }).ToList();
        await _pipeline.RunAsync(events, organization!, project);
        await RefreshDataAsync();

        // Act
        var preview = await SendRequestAsAsync<StackingPreview>(r => r
            .AsTestOrganizationUser()
            .Post()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, StackingPath, "test")
            .Content(new TestStackingRules { Rules = "type:NullReferenceException -> group null-reference\npath:**/legacy/** -> library", DisabledRules = ["dotnet/efcore"] })
            .StatusCodeShouldBeOk()
        );
        var problem = await SendRequestAsAsync<ValidationProblemDetails>(r => r
            .AsTestOrganizationUser()
            .Post()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, StackingPath, "test")
            .Content(new TestStackingRules { Rules = "type:Acme -> library" })
            .StatusCodeShouldBeUnprocessableEntity()
        );

        // Assert
        Assert.NotNull(preview);
        Assert.NotEqual(events[0].StackId, events[1].StackId);
        Assert.Equal(2, preview.EventsSampled);
        Assert.Equal(2, preview.StacksBefore);
        Assert.Equal(1, preview.StacksAfter);
        Assert.Equal(2, preview.MergedStacks);
        Assert.Contains(preview.RuleHits, hit => hit is { Id: "custom:1", Events: 2 });
        Assert.DoesNotContain(preview.RuleHits, hit => String.Equals(hit.Id, "custom:2", StringComparison.Ordinal));
        Assert.NotNull(problem);
        Assert.Contains(problem.Errors, e => String.Equals(e.Key, "rules", StringComparison.Ordinal));
        project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID);
        Assert.Null(project!.StackingRules);
        Assert.Null(project.DisabledStackingRules);
    }

    [Fact]
    public async Task ChangeStackingSettingsAsync_WithOverridesDirective_SavesKnownBuiltInIdsAndRejectsUnknownOnes()
    {
        // Arrange
        string ruleId = _stackingEngine.RuleSets.Single(s => String.Equals(s.Id, "dotnet/efcore", StringComparison.Ordinal)).Rules[0].Id;
        string rules = $"# overrides {ruleId}\nnamespace:Microsoft.EntityFrameworkCore -> library";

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
            .Content(new UpdateProjectStackingSettings { Rules = "namespace:Acme -> app\n# overrides dotnet/nope:00000000\nnamespace:Polly -> library" })
            .StatusCodeShouldBeUnprocessableEntity()
        );

        // Assert
        Assert.Equal(rules, saved?.Rules);
        Assert.NotNull(problem);
        Assert.Contains("Line 3: 'dotnet/nope:00000000' isn't a built-in stacking rule.", problem.Errors["rules"]);
    }

    [Fact]
    public async Task GetStackingSettingsAsync_RecentErrors_ListsTheirPlatformsMostCommonFirst()
    {
        // Arrange
        var project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID);
        var organization = await _organizationRepository.GetByIdAsync(project!.OrganizationId);
        string[] traces =
        [
            "   at Acme.Orders.OrderService.Save() in /src/Acme.Orders/OrderService.cs:line 42",
            "   at Acme.Orders.OrderService.Cancel() in /src/Acme.Orders/OrderService.cs:line 50",
            "Traceback (most recent call last):\n  File \"/app/orders.py\", line 12, in save\n    raise ValueError(\"bad\")\nValueError: bad"
        ];
        var events = traces.Select(trace => new PersistentEvent
        {
            Type = Event.KnownTypes.Error,
            Date = TimeProvider.GetUtcNow(),
            Data = new DataDictionary
            {
                [Event.KnownDataKeys.Error] = new Error { Type = "Exception", Message = "Failed", RawStackTrace = trace, StackTrace = [] }
            }
        }).ToList();
        await _pipeline.RunAsync(events, organization!, project);
        await RefreshDataAsync();

        // Act
        var settings = await SendRequestAsAsync<ProjectStackingSettings>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("projects", SampleDataService.TEST_PROJECT_ID, StackingPath)
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(settings);
        Assert.Equal(["dotnet", "python"], settings.Platforms);
        Assert.Equal(BuiltInStackingRules.Renamed.Count, settings.RenamedRules.Count);
    }
}
