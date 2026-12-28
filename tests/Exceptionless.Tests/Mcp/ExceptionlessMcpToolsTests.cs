using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Exceptionless.Core.Authorization;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Queries.Validation;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Exceptionless.Core.Utility;
using Exceptionless.Tests.Utility;
using Exceptionless.Web.Api.Infrastructure;
using Exceptionless.Web.Assistant;
using Exceptionless.Web.Mcp;
using Foundatio.Repositories;
using Foundatio.Serializer;
using ModelContextProtocol.Server;
using Xunit;

namespace Exceptionless.Tests.Mcp;

public sealed class ExceptionlessMcpToolsTests : IntegrationTestsBase
{
    private readonly IEventRepository _eventRepository;
    private readonly IOrganizationRepository _organizationRepository;
    private readonly IProjectRepository _projectRepository;
    private readonly IStackRepository _stackRepository;
    private readonly ITokenRepository _tokenRepository;

    public ExceptionlessMcpToolsTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _eventRepository = GetService<IEventRepository>();
        _organizationRepository = GetService<IOrganizationRepository>();
        _projectRepository = GetService<IProjectRepository>();
        _stackRepository = GetService<IStackRepository>();
        _tokenRepository = GetService<ITokenRepository>();
    }

    protected override async Task ResetDataAsync()
    {
        await base.ResetDataAsync();
        await GetService<SampleDataService>().CreateDataAsync();
    }

    [Fact]
    public async Task ResolveProjectAsync_MultipleOrganizationsWithoutOrganizationId_ReturnsContextRequired()
    {
        var tools = await CreateToolsForOrganizationsAsync(
            Guid.NewGuid().ToString("N"),
            [TestConstants.OrganizationId, SampleDataService.FREE_ORG_ID],
            AuthorizationRoles.McpRead,
            AuthorizationRoles.ProjectsRead);

        var result = await tools.ResolveProjectAsync(projectName: "Test");

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.ContextRequired, result.Error?.Code);
        Assert.Equal("organization", result.Error?.Details?["selection"]);
        var organizations = Assert.IsAssignableFrom<IReadOnlyCollection<McpOrganizationResult>>(result.Error?.Details?["organizations"]);
        Assert.Contains(organizations, organization => organization.Id == TestConstants.OrganizationId);
        Assert.Contains(organizations, organization => organization.Id == SampleDataService.FREE_ORG_ID);
    }

    [Fact]
    public async Task ResolveProjectAsync_ProjectId_ReturnsRequestedProject()
    {
        var tools = await CreateToolsForOrganizationsAsync(
            Guid.NewGuid().ToString("N"),
            [TestConstants.OrganizationId, SampleDataService.FREE_ORG_ID],
            AuthorizationRoles.McpRead,
            AuthorizationRoles.ProjectsRead);

        var context = await tools.ResolveProjectAsync(projectId: TestConstants.ProjectId);

        Assert.True(context.Ok);
        Assert.Equal(TestConstants.OrganizationId, Data(context).ActiveOrganizationId);
        Assert.Equal(TestConstants.ProjectId, Data(context).ActiveProjectId);
    }

    [Fact]
    public async Task ResolveProjectAsync_SingleAccessibleProjectWithoutIds_ReturnsProject()
    {
        var tools = await CreateToolsForOrganizationsAsync(
            Guid.NewGuid().ToString("N"),
            [SampleDataService.FREE_ORG_ID],
            AuthorizationRoles.McpRead,
            AuthorizationRoles.ProjectsRead);

        var context = await tools.ResolveProjectAsync();

        Assert.True(context.Ok);
        Assert.Equal(SampleDataService.FREE_ORG_ID, Data(context).ActiveOrganizationId);
        Assert.Equal(SampleDataService.FREE_PROJECT_ID, Data(context).ActiveProjectId);
    }

    [Fact]
    public async Task ResolveProjectAsync_SingleAccessibleProjectAcrossMultipleOrganizationsWithoutIds_ReturnsProject()
    {
        var tools = await CreateToolsForOrganizationsAsync(
            Guid.NewGuid().ToString("N"),
            [SampleDataService.FREE_ORG_ID, TestConstants.OrganizationId3],
            AuthorizationRoles.McpRead,
            AuthorizationRoles.ProjectsRead);

        var context = await tools.ResolveProjectAsync();

        Assert.True(context.Ok);
        Assert.Equal(SampleDataService.FREE_ORG_ID, Data(context).ActiveOrganizationId);
        Assert.Equal(SampleDataService.FREE_PROJECT_ID, Data(context).ActiveProjectId);
    }

    [Fact]
    public async Task ResolveProjectAsync_ProjectOutsideExplicitOrganization_ReturnsContextMismatch()
    {
        var tools = await CreateToolsForOrganizationsAsync(
            Guid.NewGuid().ToString("N"),
            [TestConstants.OrganizationId, SampleDataService.FREE_ORG_ID],
            AuthorizationRoles.McpRead);

        var context = await tools.ResolveProjectAsync(
            projectId: TestConstants.ProjectId,
            organizationId: SampleDataService.FREE_ORG_ID);

        Assert.False(context.Ok);
        Assert.Equal(McpErrorCodes.ContextMismatch, context.Error?.Code);
    }

    [Fact]
    public async Task SearchStacksAsync_ExplicitProject_ReturnsProjectStacks()
    {
        var (stacks, _) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP explicit project stack"));
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead, AuthorizationRoles.StacksRead);
        var result = await tools.SearchStacksAsync(TestConstants.ProjectId, limit: 50);

        Assert.True(result.Ok);
        Assert.Contains(Items(result), stack => stack.Id == stacks[0].Id);
    }

    [Theory]
    [InlineData("title:*database*")]
    [InlineData("*timeout*")]
    [InlineData("type:error (?imeout)")]
    public async Task SearchStacksAsync_LeadingWildcardFilter_ReturnsInvalidFilter(string filter)
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead, AuthorizationRoles.StacksRead);

        var result = await tools.SearchStacksAsync(TestConstants.ProjectId, filter, time: "[now-24h TO now]");

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.InvalidFilter, result.Error?.Code);
        Assert.Contains("leading wildcards", result.Error?.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SearchStacksAsync_TrailingWildcardFilter_ReturnsMatchingStacks()
    {
        var (stacks, _) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP database timeout"));
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead, AuthorizationRoles.StacksRead);

        var result = await tools.SearchStacksAsync(TestConstants.ProjectId, "title:datab*", limit: 50);

        Assert.True(result.Ok);
        Assert.Contains(Items(result), stack => stack.Id == stacks[0].Id);
    }

    [Fact]
    public async Task SearchStacksAsync_ProjectOutsideAssistantOrganization_ReturnsNotAccessible()
    {
        var assistantContext = new AssistantToolContext();
        var tools = await CreateToolsAsync(
            includeUserRole: false,
            grantId: Guid.NewGuid().ToString("N"),
            organizationIds: [TestConstants.OrganizationId, SampleDataService.FREE_ORG_ID],
            assistantToolContext: assistantContext,
            scopes: [AuthorizationRoles.McpRead, AuthorizationRoles.StacksRead]);

        using (assistantContext.BeginTools(TestConstants.OrganizationId))
        {
            var result = await tools.SearchStacksAsync(SampleDataService.FREE_PROJECT_ID);

            Assert.False(result.Ok);
            Assert.Equal(McpErrorCodes.NotAccessible, result.Error?.Code);
        }
    }

    [Fact]
    public async Task SearchStacksAsync_BoundAssistantOrganizationWithoutMembership_UsesSelectedOrganization()
    {
        var assistantContext = new AssistantToolContext();
        var tools = await CreateToolsAsync(
            includeUserRole: false,
            grantId: Guid.NewGuid().ToString("N"),
            organizationIds: [],
            assistantToolContext: assistantContext,
            scopes: [AuthorizationRoles.McpRead, AuthorizationRoles.StacksRead]);

        using (assistantContext.BeginTools(TestConstants.OrganizationId))
        {
            var result = await tools.SearchStacksAsync(TestConstants.ProjectId);

            Assert.True(result.Ok);
        }
    }

    [Fact]
    public async Task SearchStacksAsync_EmptyProjectId_ReturnsInvalidId()
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksRead);

        var result = await tools.SearchStacksAsync(String.Empty);

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.InvalidId, result.Error?.Code);
        Assert.Equal("projectId", result.Error?.Details?["field"]);
    }

    [Fact]
    public async Task SearchStacksAsync_MultipleAccessibleProjectsWithoutProjectId_ReturnsContextRequired()
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksRead);

        var result = await tools.SearchStacksAsync();

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.ContextRequired, result.Error?.Code);
        Assert.Equal("project", result.Error?.Details?["selection"]);
    }

    [Fact]
    public async Task SearchStacksAsync_SingleAccessibleProjectWithoutProjectId_ReturnsProjectStacks()
    {
        var (stacks, _) = await CreateDataAsync(d => d.Event().FreeProject().Message("MCP inferred project stack"));
        var tools = await CreateToolsForOrganizationsAsync(
            Guid.NewGuid().ToString("N"),
            [SampleDataService.FREE_ORG_ID],
            AuthorizationRoles.McpRead,
            AuthorizationRoles.StacksRead);

        var result = await tools.SearchStacksAsync(limit: 50);

        Assert.True(result.Ok);
        Assert.Contains(Items(result), stack => stack.Id == stacks[0].Id);
    }

    [Fact]
    public async Task GetStackAsync_SingleAccessibleProjectWithoutProjectId_ReturnsStack()
    {
        var (stacks, _) = await CreateDataAsync(d => d.Event().FreeProject().Message("MCP inferred project stack lookup"));
        var tools = await CreateToolsForOrganizationsAsync(
            Guid.NewGuid().ToString("N"),
            [SampleDataService.FREE_ORG_ID],
            AuthorizationRoles.McpRead,
            AuthorizationRoles.StacksRead);

        var result = await tools.GetStackAsync(stacks[0].Id);

        Assert.True(result.Ok);
        Assert.Equal(stacks[0].Id, Data(result).Id);
    }

    [Fact]
    public async Task GetStackAsync_MultipleAccessibleProjectsWithoutProjectId_ReturnsStack()
    {
        var (stacks, _) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP direct stack lookup"));
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksRead);

        var result = await tools.GetStackAsync(stacks[0].Id);

        Assert.True(result.Ok);
        Assert.Equal(stacks[0].Id, Data(result).Id);
        Assert.Equal(TestConstants.ProjectId, Data(result).ProjectId);
    }

    [Fact]
    public async Task GetEventAsync_MultipleAccessibleProjectsWithoutProjectId_ReturnsEvent()
    {
        var (_, events) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP direct event lookup"));
        await RefreshDataAsync();
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        var result = await tools.GetEventAsync(events[0].Id);

        Assert.True(result.Ok);
        Assert.Equal(events[0].Id, Data(result).Id);
        Assert.Equal(TestConstants.ProjectId, Data(result).ProjectId);
    }

    [Fact]
    public async Task SearchStacksAsync_PriorProjectResolution_DoesNotConstrainExplicitProject()
    {
        var (stacks, _) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP stateless project stack"));
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead, AuthorizationRoles.StacksRead);
        await tools.ResolveProjectAsync(projectId: SampleDataService.TEST_ROCKET_SHIP_PROJECT_ID);

        var result = await tools.SearchStacksAsync(TestConstants.ProjectId, limit: 50);

        Assert.True(result.Ok);
        Assert.Contains(Items(result), stack => stack.Id == stacks[0].Id);
    }

    [Fact]
    public async Task GetEventAsync_EventOutsideExplicitProject_ReturnsContextMismatch()
    {
        var (_, events) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP mismatch event"));
        await RefreshDataAsync();
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead, AuthorizationRoles.EventsRead);
        var result = await tools.GetEventAsync(events[0].Id, SampleDataService.TEST_ROCKET_SHIP_PROJECT_ID);

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.ContextMismatch, result.Error?.Code);
    }
    [Fact]
    public async Task ListProjectsAsync_ProjectsScope_ReturnsAccessibleProjects()
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead);

        var result = await tools.ListProjectsAsync(TestConstants.OrganizationId, limit: 50);

        Assert.True(result.Ok);
        Assert.Null(result.Error);
        Assert.Contains(Items(result), p => p.Id == TestConstants.ProjectId);
    }

    [Fact]
    public async Task ListProjectsAsync_SingleAccessibleOrganizationWithoutOrganizationId_ReturnsProjects()
    {
        var tools = await CreateToolsForOrganizationsAsync(
            Guid.NewGuid().ToString("N"),
            [SampleDataService.FREE_ORG_ID],
            AuthorizationRoles.McpRead,
            AuthorizationRoles.ProjectsRead);

        var result = await tools.ListProjectsAsync(limit: 50);

        Assert.True(result.Ok);
        Assert.Contains(Items(result), project => project.Id == SampleDataService.FREE_PROJECT_ID);
    }

    [Fact]
    public async Task GetProjectAsync_SingleAccessibleProjectWithoutProjectId_ReturnsProject()
    {
        var tools = await CreateToolsForOrganizationsAsync(
            Guid.NewGuid().ToString("N"),
            [SampleDataService.FREE_ORG_ID],
            AuthorizationRoles.McpRead,
            AuthorizationRoles.ProjectsRead);

        var result = await tools.GetProjectAsync();

        Assert.True(result.Ok);
        Assert.Equal(SampleDataService.FREE_PROJECT_ID, Data(result).Id);
    }

    [Fact]
    public async Task GetClientSetupInstructionsAsync_Expo_ReturnsProjectSpecificInstructions()
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead);

        var result = await tools.GetClientSetupInstructionsAsync(TestConstants.ProjectId, "expo");

        Assert.True(result.Ok);
        Assert.Null(result.Error);
        var setup = Data(result);
        Assert.Equal(TestConstants.ProjectId, setup.ProjectId);
        Assert.Equal("expo", setup.Platform);
        Assert.Equal("@exceptionless/react-native", setup.PackageName);
        Assert.Equal(SampleDataService.TEST_API_KEY, setup.ApiKey);
        Assert.True(setup.HasApiKey);
        Assert.Contains(setup.Steps, step => step.Command?.Contains("npx expo install", StringComparison.OrdinalIgnoreCase) == true);
        Assert.Contains(setup.Steps, step => step.Code?.Contains("@exceptionless/react-native/expo-plugin", StringComparison.OrdinalIgnoreCase) == true);
        Assert.Contains(setup.Steps, step => step.Code?.Contains(SampleDataService.TEST_API_KEY, StringComparison.OrdinalIgnoreCase) == true);
        Assert.DoesNotContain(setup.Steps, step => step.Code?.Contains("Hello from Expo", StringComparison.OrdinalIgnoreCase) == true);
        Assert.Contains(setup.Notes, note => note.Contains("Expo", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GetProjectSetupAsync_Project_ReturnsOnlyVerifiedClientSupport()
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead);

        var result = await tools.GetProjectSetupAsync(TestConstants.ProjectId);

        Assert.True(result.Ok);
        var setup = Data(result);
        Assert.Equal(TestConstants.ProjectId, setup.Id);
        Assert.Equal(AssistantRoutes.ProjectConfigure(TestConstants.ProjectId), setup.WebUrl);
        Assert.Collection(setup.Clients,
            client =>
            {
                Assert.Equal(".NET", client.Name);
                Assert.Equal("current", client.Status);
            },
            client =>
            {
                Assert.Equal("React Native", client.Name);
                Assert.Equal("current", client.Status);
            },
            client =>
            {
                Assert.Equal("Expo", client.Name);
                Assert.Equal("current", client.Status);
            },
            client =>
            {
                Assert.Equal("JavaScript / Node.js", client.Name);
                Assert.Equal("current", client.Status);
            });
        Assert.DoesNotContain(setup.Clients, client => client.Name is "Python" or "Java" or "Ruby" or "PHP");
    }

    [Fact]
    public async Task GetProjectSetupAsync_ProjectName_ResolvesVerifiedSetup()
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead);

        var result = await tools.GetProjectSetupAsync(projectName: "Disintegrating Pistol", organizationId: TestConstants.OrganizationId);

        Assert.True(result.Ok);
        Assert.Equal(TestConstants.ProjectId, Data(result).Id);
        Assert.Equal(AssistantRoutes.ProjectConfigure(TestConstants.ProjectId), Data(result).WebUrl);
    }

    [Fact]
    public async Task GetClientSetupInstructionsAsync_InvalidPlatform_ReturnsInvalidClientPlatform()
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead);

        var result = await tools.GetClientSetupInstructionsAsync(TestConstants.ProjectId, "banana");

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.InvalidClientPlatform, result.Error?.Code);
    }

    [Fact]
    public async Task SearchStacksAsync_StacksScope_ReturnsProjectStacks()
    {
        var (stacks, _) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP stack"));
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksRead);

        var result = await tools.SearchStacksAsync(TestConstants.ProjectId, limit: 50);

        Assert.True(result.Ok);
        Assert.Null(result.Error);
        Assert.Contains(Items(result), s => s.Id == stacks[0].Id);
    }

    [Fact]
    public async Task SearchEventsAsync_EventsScope_ReturnsProjectEvents()
    {
        const string referenceId = "mcp-search-events";
        var (_, events) = await CreateDataAsync(d => d.Event().TestProject().ReferenceId(referenceId).Message("MCP event search"));
        await RefreshDataAsync();
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        var result = await tools.SearchEventsAsync(TestConstants.ProjectId, filter: $"reference:{referenceId}", limit: 50);

        Assert.True(result.Ok);
        Assert.Null(result.Error);
        Assert.Contains(Items(result), e => e.Id == events[0].Id);
    }

    [Fact]
    public async Task GetEventAsync_EventsScope_ReturnsEvent()
    {
        var (_, events) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP event"));
        await RefreshDataAsync();
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        var result = await tools.GetEventAsync(events[0].Id, TestConstants.ProjectId);

        Assert.True(result.Ok);
        Assert.Null(result.Error);
        Assert.Equal(events[0].Id, Data(result).Id);
    }

    [Fact]
    public async Task GetEventAsync_EventsScope_ReturnsEventDetails()
    {
        var (_, events) = await CreateDataAsync(d => d.Event().TestProject().Type(Event.KnownTypes.Error).Message("MCP detail event"));
        var ev = events[0];
        ev.SetSimpleError(new SimpleError
        {
            Message = "Boom",
            Type = "System.InvalidOperationException",
            StackTrace = "at Test.Throw() in Test.cs:line 42"
        });
        ev.Data![Event.KnownDataKeys.RequestInfo] = new RequestInfo
        {
            HttpMethod = "GET",
            Path = "/broken"
        };
        ev.Data!["custom"] = "custom-value";
        ev.Environment = "production";
        await _eventRepository.SaveAsync(ev, o => o.ImmediateConsistency());
        await RefreshDataAsync();
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        var result = await tools.GetEventAsync(ev.Id, TestConstants.ProjectId);
        var item = Data(result);

        Assert.True(result.Ok);
        Assert.Null(result.Error);
        Assert.NotNull(item.Details);
        Assert.False(item.Details.IsTruncated);
        var error = Assert.IsType<SimpleError>(item.Details.Error);
        Assert.Equal("Boom", error.Message);
        Assert.Equal("at Test.Throw() in Test.cs:line 42", error.StackTrace);
        Assert.Equal("/broken", item.Details.Request?.Path);
        Assert.Equal("custom-value", item.Details.Data?["custom"]);
        Assert.Equal("production", item.Environment);
    }

    [Fact]
    public async Task TelemetryTools_RunAndOperationHistory_SupportScopedInvestigation()
    {
        var now = TimeProvider.GetUtcNow().AddMinutes(-1);
        var (_, events) = await CreateDataAsync(d =>
        {
            d.Event().TestProject().Source("build").ReferenceId("build-0001").Date(now);
            d.Event().TestProject().Source("suite").ReferenceId("suite-0001").Date(now);
            var operation = d.Event().TestProject().Source("Case.A").Date(now);
            d.Event().TestProject().Source("Case.A").Stack(operation).Date(now);
            d.Event().TestProject().Source("Case.B").Date(now);
            d.Event().TestProject().Project(SampleDataService.TEST_ROCKET_SHIP_PROJECT_ID).Source("Case.A").Date(now);
            d.Event().FreeProject().Source("Case.A").Date(now);
            d.Event().TestProject().Source("Case.C").Date(now);
        });
        events[1].ParentReferenceId = events[1].RootReferenceId = "build-0001";
        for (int i = 2; i < events.Count; i++)
        {
            events[i].ParentReferenceId = "suite-0001";
            events[i].RootReferenceId = "build-0001";
            events[i].Outcome = Event.KnownOutcomes.Success;
            events[i].Result = "completed";
            events[i].Labels = new() { ["runtime"] = "net10", ["branch"] = "main" };
            events[i].Measurements = [new() { Name = "duration", Unit = "s", Value = 0 }];
        }
        events[2].Outcome = Event.KnownOutcomes.Failure;
        events[2].Result = "timed_out";
        events[2].Measurements = [new() { Name = "duration", Unit = "s", Value = 9 }, new() { Name = "sql.calls", Unit = "{call}", Value = 4 }];
        events[3].ParentReferenceId = "suite-0002";
        events[3].RootReferenceId = "build-0002";
        events[3].Measurements = [new() { Name = "duration", Unit = "s", Value = 3 }];
        events[5].Measurements = events[6].Measurements = [new() { Name = "duration", Unit = "s", Value = 999 }, new() { Name = "private", Unit = "By", Value = 1 }];
        events[7].Measurements = [new() { Name = "allocated", Unit = "By", Value = 128 }];
        events[7].Outcome = Event.KnownOutcomes.Unknown;
        events[7].Result = "skipped";
        await _eventRepository.SaveAsync(events, o => o.ImmediateConsistency());
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        const string suiteFilter = "parent_reference_id:suite-0001 AND labels.branch:main";
        var first = await tools.SearchEventsAsync(TestConstants.ProjectId, filter: suiteFilter, sort: "-measurement.duration@s", limit: 1);
        var slowest = Assert.Single(Items(first));
        Assert.Equal(events[2].Id, slowest.Id);
        Assert.Equal("failure", slowest.Outcome);
        Assert.Equal("timed_out", slowest.Result);
        Assert.Equal("suite-0001", slowest.ParentReferenceId);
        Assert.Equal("build-0001", slowest.RootReferenceId);
        Assert.Equal("net10", slowest.Labels!["runtime"]);
        Assert.Equal(9, slowest.Measurements!.Single(m => m.Name == "duration").Value);
        Assert.True(first.Pagination!.HasMore);
        var second = await tools.SearchEventsAsync(TestConstants.ProjectId, filter: suiteFilter, sort: "-measurement.duration@s", limit: 1, after: first.Pagination.After);
        Assert.Equal(events[4].Id, Assert.Single(Items(second)).Id);
        Assert.True(second.Pagination!.HasMore);
        var third = await tools.SearchEventsAsync(TestConstants.ProjectId, filter: suiteFilter, sort: "-measurement.duration@s", limit: 1, after: second.Pagination.After);
        Assert.Equal(events[7].Id, Assert.Single(Items(third)).Id);
        Assert.False(third.Pagination!.HasMore);
        var measured = await tools.SearchEventsAsync(TestConstants.ProjectId, filter: suiteFilter + " AND _exists_:measurement.duration@s", sort: "-measurement.duration@s");
        Assert.Equal(new[] { events[2].Id, events[4].Id }, Items(measured).Select(e => e.Id));

        var suite = await tools.SearchEventsAsync(TestConstants.ProjectId, filter: $"reference:{slowest.ParentReferenceId}");
        Assert.Equal(events[1].Id, Assert.Single(Items(suite)).Id);
        var run = await tools.SearchEventsAsync(TestConstants.ProjectId, filter: "(reference:build-0001 OR root_reference_id:build-0001)");
        Assert.Equal(5, Items(run).Count);
        var failures = await tools.GetStackEventsAsync(slowest.StackId, filter: "outcome:failure AND result:timed_out AND measurement.duration@s:>1");
        Assert.Equal(slowest.Id, Assert.Single(Items(failures)).Id);
        var detail = Data(await tools.GetEventAsync(slowest.Id));
        Assert.Equal(slowest.Measurements, detail.Measurements);
        Assert.Equal("failure", detail.Outcome);

        var counts = Data(await tools.CountEventsAsync(TestConstants.ProjectId, filter: suiteFilter, groupBy: "outcome"));
        Assert.Equal(3, counts.Events);
        Assert.Equal(new[] { "failure", "success", "unknown" }, counts.Groups!.Select(g => g.Key).Order().ToArray());
        Assert.All(counts.Groups!, group => Assert.Equal(1, group.Events));
        var byLabel = Data(await tools.CountEventsAsync(TestConstants.ProjectId, filter: suiteFilter, groupBy: "labels.runtime"));
        Assert.Equal("net10", Assert.Single(byLabel.Groups!).Key);
        var byResult = Data(await tools.CountEventsAsync(TestConstants.ProjectId, filter: suiteFilter, groupBy: "result"));
        Assert.Contains(byResult.Groups!, group => group.Key == "timed_out" && group.Events == 1);

        var catalog = Data(await tools.GetEventMeasurementsAsync(TestConstants.ProjectId, filter: suiteFilter));
        Assert.Equal(new[] { new EventMeasurementDescriptor("allocated", "By"), new EventMeasurementDescriptor("duration", "s"), new EventMeasurementDescriptor("sql.calls", "{call}") }, catalog.Measurements);
        Assert.False(catalog.Truncated);
        var chart = Data(await tools.GetEventChartAsync(TestConstants.ProjectId, "duration", "s", filter: $"stack:{slowest.StackId}"));
        Assert.Equal(2, chart.Total);
        Assert.Equal(6, Assert.Single(Assert.Single(chart.Series).Points).Value);
        var observations = Data(await tools.GetEventChartAsync(TestConstants.ProjectId, "duration", "s", mode: "events", filter: suiteFilter));
        Assert.Equal(new double?[] { 0, 9 }, Assert.Single(observations.Series).Points.Select(p => p.Value).Order().ToArray());
        var calls = Data(await tools.GetEventChartAsync(TestConstants.ProjectId, "sql.calls", "{call}", filter: suiteFilter));
        Assert.Equal(4, Assert.Single(Assert.Single(calls.Series).Points).Value);
        var nested = await tools.SearchEventsAsync(TestConstants.ProjectId, filter: "measurements:(measurements.name:sql.calls AND measurements.unit:\"{call}\" AND measurements.value:>3)");
        Assert.Equal(slowest.Id, Assert.Single(Items(nested)).Id);
    }

    [Fact]
    public async Task TelemetryTools_AuthorizationAndPlanLimits_DoNotExposeObservations()
    {
        var noScope = await CreateToolsAsync(AuthorizationRoles.McpRead);
        Assert.Equal(McpErrorCodes.Forbidden, (await noScope.GetEventMeasurementsAsync(TestConstants.ProjectId)).Error?.Code);
        Assert.Equal(McpErrorCodes.Forbidden, (await noScope.GetEventChartAsync(TestConstants.ProjectId, "duration", "s")).Error?.Code);

        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);
        Assert.False((await tools.GetEventMeasurementsAsync(SampleDataService.FREE_PROJECT_ID)).Ok);
        Assert.False((await tools.GetEventChartAsync(SampleDataService.FREE_PROJECT_ID, "duration", "s")).Ok);

        var freeTools = await CreateToolsForOrganizationsAsync(Guid.NewGuid().ToString("N"), [SampleDataService.FREE_ORG_ID], AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);
        Assert.Equal(McpErrorCodes.PlanLimit, (await freeTools.GetEventMeasurementsAsync(SampleDataService.FREE_PROJECT_ID)).Error?.Code);
        Assert.Equal(McpErrorCodes.PlanLimit, (await freeTools.GetEventChartAsync(SampleDataService.FREE_PROJECT_ID, "duration", "s")).Error?.Code);

        var organization = await _organizationRepository.GetByIdAsync(TestConstants.OrganizationId);
        organization!.IsSuspended = true;
        organization.SuspensionCode = SuspensionCode.Billing;
        organization.SuspensionDate = TimeProvider.GetUtcNow().UtcDateTime;
        organization.SuspendedByUserId = TestConstants.UserId;
        await _organizationRepository.SaveAsync(organization, o => o.ImmediateConsistency());
        Assert.Equal(McpErrorCodes.NotAccessible, (await tools.GetEventMeasurementsAsync(TestConstants.ProjectId)).Error?.Code);
        Assert.Equal(McpErrorCodes.NotAccessible, (await tools.GetEventChartAsync(TestConstants.ProjectId, "duration", "s")).Error?.Code);
    }

    [Fact]
    public async Task TelemetryTools_InvalidInputs_ReturnActionableErrors()
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);
        Assert.Equal(McpErrorCodes.InvalidChart, (await tools.GetEventChartAsync(TestConstants.ProjectId, measurement: "duration")).Error?.Code);
        Assert.Equal(McpErrorCodes.InvalidChart, (await tools.GetEventChartAsync(TestConstants.ProjectId, "duration", "s", groupBy: "labels.invalid name")).Error?.Code);
        Assert.Equal(McpErrorCodes.InvalidSort, (await tools.SearchEventsAsync(TestConstants.ProjectId, sort: "-measurement.duration")).Error?.Code);
        Assert.Equal(McpErrorCodes.UnknownFilterField, (await tools.SearchEventsAsync(TestConstants.ProjectId, filter: "measurement.duration:>1")).Error?.Code);
        Assert.Equal(McpErrorCodes.UnknownFilterField, (await tools.SearchEventsAsync(TestConstants.ProjectId, filter: "_exists_:idx.private-s")).Error?.Code);
        Assert.Equal(McpErrorCodes.InvalidTimeRange, (await tools.GetEventMeasurementsAsync(TestConstants.ProjectId, time: "24h")).Error?.Code);
        Assert.Equal(McpErrorCodes.InvalidTimeRange, (await tools.GetEventChartAsync(TestConstants.ProjectId, "duration", "s", time: $"[{TimeProvider.GetUtcNow().AddHours(1):O} TO *]")).Error?.Code);
    }

    [Fact]
    public async Task SearchStacksAsync_MissingStacksScope_ReturnsError()
    {
        await CreateDataAsync(d => d.Event().TestProject().Message("MCP stack"));
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead);

        var result = await tools.SearchStacksAsync(TestConstants.ProjectId);

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.Forbidden, result.Error?.Code);
        Assert.Equal(AuthorizationRoles.StacksRead, result.Error?.Details?["requiredScope"]);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task SearchStacksAsync_InvalidSort_ReturnsError()
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksRead);

        var result = await tools.SearchStacksAsync(TestConstants.ProjectId, sort: "-this_field_does_not_exist");

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.InvalidSort, result.Error?.Code);
        Assert.Contains("Unknown sort field", result.Error?.Message);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task SearchStacksAsync_UnknownFilterField_ReturnsError()
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksRead);

        var result = await tools.SearchStacksAsync(TestConstants.ProjectId, filter: "nonexistentfield:foo");

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.UnknownFilterField, result.Error?.Code);
        Assert.Equal("Unknown filter field 'nonexistentfield'.", result.Error?.Message);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task SearchEventsAsync_InternalIndexedDataFilter_ReturnsUnknownFilterField()
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        var result = await tools.SearchEventsAsync(TestConstants.ProjectId, filter: "idx.customer.email-s:user42@example.com");

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.UnknownFilterField, result.Error?.Code);
        Assert.Equal("Unknown filter field 'idx.customer.email-s'.", result.Error?.Message);
        Assert.Null(result.Data);
    }

    [Theory]
    [InlineData("data.Customer.plan:Business")]
    [InlineData("-data.Customer.plan:Business")]
    [InlineData("+data.Customer.plan:Business")]
    [InlineData("data.customer_plan:Business")]
    [InlineData("data.abcdefghijklmnopqrstuvwxyz:Business")]
    public async Task SearchEventsAsync_UnindexableCustomDataFilter_ReturnsUnknownFilterField(string filter)
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        var result = await tools.SearchEventsAsync(TestConstants.ProjectId, filter: filter);

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.UnknownFilterField, result.Error?.Code);
        Assert.Contains("top-level scalar custom data field", result.Error?.Message);
        Assert.Equal("data.<field>", result.Error?.Details?["allowedDynamicFieldPattern"]);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task SearchEventsAsync_IndexableCustomDataFilter_ReturnsMatchingEvent()
    {
        var (_, events) = await CreateDataAsync(d => d.Event()
            .TestProject()
            .Mutate(ev =>
            {
                ev.Data ??= [];
                ev.Data["plan"] = "Business";
            })
            .Message("MCP indexed custom data"));
        await RefreshDataAsync();
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        var result = await tools.SearchEventsAsync(TestConstants.ProjectId, filter: "data.plan:Business");

        Assert.True(result.Ok);
        Assert.Null(result.Error);
        Assert.Contains(Items(result), ev => ev.Id == events[0].Id);
    }

    [Fact]
    public async Task SearchEventsAsync_BuiltInDataFilter_ReturnsMatchingEvent()
    {
        var (_, events) = await CreateDataAsync(d => d.Event()
            .TestProject()
            .UserIdentity("mcp-filter@example.com")
            .Message("MCP built-in data filter"));
        await RefreshDataAsync();
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        var result = await tools.SearchEventsAsync(TestConstants.ProjectId, filter: "data.@user.identity:mcp-filter@example.com");

        Assert.True(result.Ok);
        Assert.Null(result.Error);
        Assert.Contains(Items(result), ev => ev.Id == events[0].Id);
    }

    [Fact]
    public async Task SearchEventsAsync_DataFieldTextInsideQuotedValue_ReturnsMatchingEvent()
    {
        const string message = "failed evaluating data.customer.plan:Business";
        var (_, events) = await CreateDataAsync(d => d.Event()
            .TestProject()
            .Message(message));
        await RefreshDataAsync();
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        var result = await tools.SearchEventsAsync(TestConstants.ProjectId, filter: $"message:\"{message}\"");

        Assert.True(result.Ok);
        Assert.Null(result.Error);
        Assert.Contains(Items(result), ev => ev.Id == events[0].Id);
    }

    [Fact]
    public async Task SearchStacksAsync_MalformedFilter_ReturnsSpecificError()
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksRead);

        var result = await tools.SearchStacksAsync(TestConstants.ProjectId, filter: "type:::((( garbage");

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.InvalidFilter, result.Error?.Code);
        Assert.StartsWith("Invalid filter:", result.Error?.Message);
        Assert.Null(result.Data);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task SearchStacksAsync_InvalidLimit_ReturnsError(int limit)
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksRead);

        var result = await tools.SearchStacksAsync(TestConstants.ProjectId, limit: limit);

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.InvalidLimit, result.Error?.Code);
        Assert.Equal("Limit must be between 1 and 100.", result.Error?.Message);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task SearchStacksAsync_LimitAboveMaximum_IsCappedWithWarning()
    {
        await CreateDataAsync(d => d.Event().TestProject().Message("MCP stack"));
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksRead);

        var result = await tools.SearchStacksAsync(TestConstants.ProjectId, limit: 9999);

        Assert.True(result.Ok);
        Assert.Null(result.Error);
        Assert.Equal(100, result.Pagination?.Limit);
        Assert.Equal("Limit was capped at 100.", result.Warning);
    }

    [Theory]
    [InlineData("24h", null)]
    [InlineData("not a date", null)]
    [InlineData("[now/d TO now-1d/d]", null)]
    [InlineData("[2026-07-02T00:00:00Z TO 2026-07-01T00:00:00Z]", null)]
    [InlineData("[now/d TO now/d]", "Not/A_Zone")]
    public async Task SearchEventsAsync_InvalidTimeRange_ReturnsError(string time, string? timeZone)
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        var result = await tools.SearchEventsAsync(TestConstants.ProjectId, time: time, timeZone: timeZone);

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.InvalidTimeRange, result.Error?.Code);
        Assert.Null(result.Data);
    }

    [Theory]
    // 01:15 UTC on Tuesday is still Monday evening in Chicago (UTC-5 during daylight saving time).
    [InlineData("[now/d TO now/d]", "America/Chicago", "2026-10-19T05:00:00Z", "2026-10-20T04:59:59.999Z")]
    [InlineData("[now/d TO now/d]", null, "2026-10-20T00:00:00Z", "2026-10-20T23:59:59.999Z")]
    [InlineData("[now-1d/d TO now-1d/d]", "America/Chicago", "2026-10-18T05:00:00Z", "2026-10-19T04:59:59.999Z")]
    [InlineData("[now-24h TO now]", "America/Chicago", "2026-10-19T01:15:30Z", "2026-10-20T01:15:30Z")]
    [InlineData("[2026-10-01 TO 2026-10-01]", "Asia/Tokyo", "2026-09-30T15:00:00Z", "2026-10-01T14:59:59.999Z")]
    public async Task CountEventsAsync_DateMathTime_ResolvesInTimeZone(string time, string? timeZone, string expectedStart, string expectedEnd)
    {
        try
        {
            TimeProvider.SetUtcNow(new DateTimeOffset(2026, 10, 20, 1, 15, 30, TimeSpan.Zero));
            var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

            var result = await tools.CountEventsAsync(TestConstants.ProjectId, time: time, timeZone: timeZone);
            var data = Data(result);

            Assert.True(result.Ok, result.Error?.Message);
            Assert.Equal(DateTimeOffset.Parse(expectedStart, CultureInfo.InvariantCulture).UtcDateTime, data.StartUtc);
            Assert.Equal(DateTimeOffset.Parse(expectedEnd, CultureInfo.InvariantCulture).UtcDateTime, data.EndUtc);
        }
        finally
        {
            TimeProvider.Restore();
        }
    }

    [Theory]
    [InlineData("last 7 days")]
    [InlineData("last 2 weeks")]
    [InlineData("last 24 hours")]
    public async Task CountEventsAsync_NaturalDurationAcrossDaylightSavingChange_KeepsElapsedTime(string time)
    {
        try
        {
            // Chicago fell back on 2026-11-01, so a week ago was UTC-5 and now is UTC-6.
            TimeProvider.SetUtcNow(new DateTimeOffset(2026, 11, 3, 18, 0, 0, TimeSpan.Zero));
            var expected = TimeRangeParser.GetTimeInfo(time, TimeSpan.FromHours(-6), TimeProvider);
            var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

            var result = await tools.CountEventsAsync(TestConstants.ProjectId, time: time, timeZone: "America/Chicago");
            var data = Data(result);

            // A duration keeps the parser's elapsed time instead of moving its start to the older offset.
            Assert.True(result.Ok, result.Error?.Message);
            Assert.Equal(expected.Range.UtcStart, data.StartUtc);
            Assert.Equal(expected.Range.UtcEnd, data.EndUtc);
        }
        finally
        {
            TimeProvider.Restore();
        }
    }

    [Fact]
    public async Task CountEventsAsync_GroupByStack_RanksByOccurrencesAndNamesStacks()
    {
        const string tag = "mcp-rank-stacks";
        await CreateDataAsync(d =>
        {
            // One event that stands for 10 merged occurrences outranks three single occurrences.
            d.Event().TestProject().Type(Event.KnownTypes.Error).Tag(tag).Message("MCP rare but repeated").Mutate(ev => ev.Count = 10);
            var frequent = d.Event().TestProject().Type(Event.KnownTypes.Error).Tag(tag).Message("MCP frequent single");
            d.Event().TestProject().Type(Event.KnownTypes.Error).Tag(tag).Message("MCP frequent single").Stack(frequent);
            d.Event().TestProject().Type(Event.KnownTypes.Error).Tag(tag).Message("MCP frequent single").Stack(frequent);
        });
        await RefreshDataAsync();
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        var result = await tools.CountEventsAsync(TestConstants.ProjectId, filter: $"tag:{tag}", time: "[now-1d TO now]", groupBy: "stack");
        var groups = Data(result).Groups!.ToArray();

        Assert.True(result.Ok, result.Error?.Message);
        Assert.Equal(2, groups.Length);
        Assert.Equal("MCP rare but repeated", groups[0].Title);
        Assert.Equal(10, groups[0].Occurrences);
        Assert.Equal(1, groups[0].Events);
        Assert.Equal("MCP frequent single", groups[1].Title);
        Assert.Equal(3, groups[1].Occurrences);
        Assert.All(groups, group => Assert.Equal("open", group.Status));
        Assert.All(groups, group => Assert.NotNull(group.FirstOccurrence));
        Assert.All(groups, group => Assert.NotNull(group.LastOccurrence));
    }

    [Theory]
    // Chicago left daylight saving time on 2026-11-01, so now (Tuesday 2026-11-03) is UTC-6 but October was UTC-5.
    // Weeks start on Sunday, as in the app's time filter, so last week is Sunday 2026-10-25 through Saturday 2026-10-31.
    [InlineData("[now-1w/w TO now-1w/w]", "2026-10-25T05:00:00Z", "2026-11-01T04:59:59.999Z")]
    [InlineData("[2026-10-01 TO 2026-10-01]", "2026-10-01T05:00:00Z", "2026-10-02T04:59:59.999Z")]
    [InlineData("[now-1w/w TO now]", "2026-10-25T05:00:00Z", "2026-11-03T18:00:00Z")]
    // A duration from now is exact, whatever the offset was a week ago.
    [InlineData("[now-7d TO now]", "2026-10-27T18:00:00Z", "2026-11-03T18:00:00Z")]
    // Timestamps with Z or an offset are exact instants, even in July when Chicago was on daylight saving time.
    [InlineData("[2026-07-01T00:00:00Z TO 2026-07-02T00:00:00Z]", "2026-07-01T00:00:00Z", "2026-07-02T00:00:00Z")]
    [InlineData("[2026-07-01T00:00:00-05:00 TO 2026-07-01T12:00:00-05:00]", "2026-07-01T05:00:00Z", "2026-07-01T17:00:00Z")]
    [InlineData("[2026-11-03T12:00:00Z TO now]", "2026-11-03T12:00:00Z", "2026-11-03T18:00:00Z")]
    // Braces exclude their boundary, so the range starts or ends one millisecond inside it.
    [InlineData("{2026-07-01T00:00:00Z TO 2026-07-02T00:00:00Z}", "2026-07-01T00:00:00.001Z", "2026-07-01T23:59:59.999Z")]
    [InlineData("[2026-07-01T00:00:00Z TO 2026-07-02T00:00:00Z}", "2026-07-01T00:00:00Z", "2026-07-01T23:59:59.999Z")]
    public async Task CountEventsAsync_RangeAcrossDaylightSavingChange_UsesEachDaysOffset(string time, string expectedStart, string expectedEnd)
    {
        try
        {
            TimeProvider.SetUtcNow(new DateTimeOffset(2026, 11, 3, 18, 0, 0, TimeSpan.Zero));
            var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

            var result = await tools.CountEventsAsync(TestConstants.ProjectId, time: time, timeZone: "America/Chicago");
            var data = Data(result);

            Assert.True(result.Ok, result.Error?.Message);
            Assert.Equal(DateTimeOffset.Parse(expectedStart, CultureInfo.InvariantCulture).UtcDateTime, data.StartUtc);
            Assert.Equal(DateTimeOffset.Parse(expectedEnd, CultureInfo.InvariantCulture).UtcDateTime, data.EndUtc);
        }
        finally
        {
            TimeProvider.Restore();
        }
    }

    [Fact]
    public async Task CountEventsAsync_LastAndInterval_ReturnsEventCounts()
    {
        const string referenceId = "mcp-count-events";
        await CreateDataAsync(d => d.Event().TestProject().ReferenceId(referenceId).Message("MCP count event"));
        await RefreshDataAsync();
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        var result = await tools.CountEventsAsync(TestConstants.ProjectId, filter: $"reference:{referenceId}", time: "[now-24h TO now]", interval: "1h");
        var data = Data(result);

        Assert.True(result.Ok);
        Assert.Null(result.Error);
        Assert.True(data.Events >= 1);
        Assert.True(data.Occurrences >= 1);
        Assert.Equal("1h", data.Interval);
        Assert.NotEmpty(data.Trend);
    }

    [Fact]
    public async Task CountEventsAsync_GroupByVersion_ReturnsVersionCounts()
    {
        const string referenceId = "mcp-count-events-version";
        await CreateDataAsync(d => d.Event().TestProject().ReferenceId(referenceId).Version("1.0.2").Message("MCP count event 1.0.2"));
        await CreateDataAsync(d => d.Event().TestProject().ReferenceId(referenceId).Version("1.0.3").Message("MCP count event 1.0.3"));
        await RefreshDataAsync();
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        var result = await tools.CountEventsAsync(TestConstants.ProjectId, filter: $"reference:{referenceId}", groupBy: "version");
        var data = Data(result);

        Assert.True(result.Ok);
        Assert.Null(result.Error);
        Assert.Equal("version", data.GroupBy);
        Assert.NotNull(data.Groups);
        Assert.Contains(data.Groups, g => g.Key == "1.0.2" && g.Events >= 1);
        Assert.Contains(data.Groups, g => g.Key == "1.0.3" && g.Events >= 1);
    }

    [Fact]
    public async Task CountEventsAsync_GroupByEnvironment_ReturnsFilteredDeploymentCounts()
    {
        // Arrange
        const string referenceId = "mcp-count-environments";
        await CreateDataAsync(data =>
        {
            data.Event().TestProject().ReferenceId(referenceId).Mutate(ev => ev.Environment = "production");
            data.Event().TestProject().ReferenceId(referenceId).Mutate(ev => ev.Environment = "staging");
        });
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        // Act
        var result = await tools.CountEventsAsync(TestConstants.ProjectId, filter: $"reference:{referenceId} environment:production", groupBy: "environment");

        // Assert
        Assert.True(result.Ok);
        var group = Assert.Single(Data(result).Groups!);
        Assert.Equal("production", group.Key);
        Assert.Equal(1, group.Events);
    }

    [Fact]
    public async Task CountEventsAsync_GroupByVersionAndInterval_ReturnsGroupedTrend()
    {
        try
        {
            var now = TimeProvider.GetUtcNow();
            TimeProvider.SetUtcNow(now);
            const string referenceId = "mcp-count-events-version-trend";
            await CreateDataAsync(d => d.Event().TestProject().ReferenceId(referenceId).Version("1.0.2").Date(now.AddDays(-1)).Message("MCP count event 1.0.2 trend"));
            await CreateDataAsync(d => d.Event().TestProject().ReferenceId(referenceId).Version("1.0.3").Date(now.AddHours(-1)).Message("MCP count event 1.0.3 trend"));
            await RefreshDataAsync();
            var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

            var result = await tools.CountEventsAsync(TestConstants.ProjectId, filter: $"reference:{referenceId}", time: "[now-7d TO now]", interval: "1d", groupBy: "version");
            var data = Data(result);

            Assert.True(result.Ok);
            Assert.Null(result.Error);
            Assert.True(data.Events >= 2);
            Assert.True(data.Occurrences >= 2);
            Assert.Equal("version", data.GroupBy);
            Assert.NotEmpty(data.Trend);
            Assert.NotNull(data.Groups);
            var groups = data.Groups!;
            Assert.Contains(groups, g => g.Key == "1.0.2" && g.Trend.Count > 0);
            Assert.Contains(groups, g => g.Key == "1.0.3" && g.Trend.Count > 0);
        }
        finally
        {
            TimeProvider.Restore();
        }
    }
    [Fact]
    public async Task CountEventsAsync_InvalidGroupBy_ReturnsError()
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        var result = await tools.CountEventsAsync(TestConstants.ProjectId, groupBy: "client.version");

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.InvalidGroupBy, result.Error?.Code);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task CountEventsAsync_InvalidGroupBy_ReturnsCanonicalAllowedFields()
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        var result = await tools.CountEventsAsync(TestConstants.ProjectId, groupBy: "client.version");

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.InvalidGroupBy, result.Error?.Code);
        Assert.NotNull(result.Error?.Details);
        var allowedFields = Assert.IsType<string[]>(result.Error.Details["allowedFields"]);
        Assert.Contains("error.type", allowedFields);
        Assert.DoesNotContain("stack_id", allowedFields);
        Assert.DoesNotContain("tags", allowedFields);
    }

    [Fact]
    public async Task CountEventsAsync_MultiValueGroupBy_ReturnsOverlapWarning()
    {
        const string referenceId = "mcp-count-events-error-type-warning";
        var (_, events) = await CreateDataAsync(d => d.Event().TestProject().Type(Event.KnownTypes.Error).ReferenceId(referenceId).Message("MCP count error type warning"));
        var ev = events[0];
        ev.SetSimpleError(new SimpleError
        {
            Message = "Outer",
            Type = "System.InvalidOperationException",
            Inner = new SimpleError
            {
                Message = "Inner",
                Type = "System.Exception"
            }
        });
        await _eventRepository.SaveAsync(ev, o => o.ImmediateConsistency());
        await RefreshDataAsync();
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        var result = await tools.CountEventsAsync(TestConstants.ProjectId, filter: $"reference:{referenceId}", groupBy: "error.type");

        Assert.True(result.Ok);
        Assert.Equal("error.type", Data(result).GroupBy);
        Assert.Contains("multi-value", result.Warning, StringComparison.OrdinalIgnoreCase);
    }


    [Fact]
    public async Task CountEventsAsync_GroupLimitAboveMaximum_IsCappedWithWarning()
    {
        const string referenceId = "mcp-count-events-group-limit";
        await CreateDataAsync(d => d.Event().TestProject().ReferenceId(referenceId).Version("1.0.2").Message("MCP count event group limit"));
        await RefreshDataAsync();
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        var result = await tools.CountEventsAsync(TestConstants.ProjectId, filter: $"reference:{referenceId}", groupBy: "version", groupLimit: 999);

        Assert.True(result.Ok);
        Assert.Null(result.Error);
        Assert.StartsWith("groupLimit was capped at 25.", result.Warning);
        Assert.Contains("most frequent", result.Warning);
    }

    [Fact]
    public async Task CountEventsAsync_InvalidInterval_ReturnsError()
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        var result = await tools.CountEventsAsync(TestConstants.ProjectId, interval: "garbage");

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.InvalidInterval, result.Error?.Code);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task ListProjectsAsync_MalformedFilter_ReturnsSpecificError()
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead);

        var result = await tools.ListProjectsAsync(TestConstants.OrganizationId, filter: "(((((");

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.InvalidFilter, result.Error?.Code);
        Assert.StartsWith("Invalid filter:", result.Error?.Message);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task ListProjectsAsync_DatesStoredWithoutTimeZone_SerializeAsUtc()
    {
        // Arrange
        var project = await _projectRepository.AddAsync(new Project
        {
            OrganizationId = TestConstants.OrganizationId,
            Name = "Legacy Dates",
            NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Date.AddDays(1).Ticks,
            CreatedUtc = new DateTime(2016, 1, 11, 20, 5, 59, 718, DateTimeKind.Unspecified),
            LastEventDateUtc = new DateTime(2024, 12, 13, 14, 10, 26, DateTimeKind.Unspecified)
        }, o => o.ImmediateConsistency());
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead);

        // Act
        var stored = await _projectRepository.GetByIdAsync(project.Id);

        // Assert
        Assert.Equal(DateTimeKind.Unspecified, stored!.CreatedUtc.Kind);

        // Act
        var result = await tools.ListProjectsAsync(TestConstants.OrganizationId, sort: "created_utc", limit: 50);
        var json = JsonSerializer.SerializeToElement(result, McpJsonSerializerOptions.Default);

        // Assert
        Assert.True(result.Ok);
        var legacy = json.GetProperty("data").GetProperty("items").EnumerateArray().Single(item => item.GetProperty("id").GetString() == project.Id);
        Assert.Equal("2016-01-11T20:05:59.718Z", legacy.GetProperty("createdUtc").GetString());
        Assert.Equal("2024-12-13T14:10:26Z", legacy.GetProperty("lastEventDateUtc").GetString());
        McpDateAssert.AllDatesHaveTimeZone(json);
    }

    [Theory]
    [InlineData("name:*web*")]
    [InlineData("*pistol*")]
    public async Task ListProjectsAsync_LeadingWildcardFilter_ReturnsInvalidFilter(string filter)
    {
        // Arrange
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead);

        // Act
        var result = await tools.ListProjectsAsync(TestConstants.OrganizationId, filter: filter);

        // Assert
        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.InvalidFilter, result.Error?.Code);
        Assert.Contains("leading wildcards", result.Error?.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("name:disint*")]
    [InlineData("name:Disint*")]
    public async Task ListProjectsAsync_TrailingWildcardNameFilter_ReturnsMatchingProjects(string filter)
    {
        // Arrange
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead);

        // Act
        var result = await tools.ListProjectsAsync(TestConstants.OrganizationId, filter: filter, limit: 50);

        // Assert
        Assert.True(result.Ok, result.Error?.Message);
        Assert.Contains(Items(result), project => project.Id == TestConstants.ProjectId);
    }

    [Theory]
    [InlineData("bad-project-id")]
    public async Task GetProjectAsync_InvalidId_ReturnsInvalidId(string projectId)
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead);

        var result = await tools.GetProjectAsync(projectId);

        Assert.False(result.Ok);
        Assert.Null(result.Data);
        Assert.Equal(McpErrorCodes.InvalidId, result.Error?.Code);
    }

    [Fact]
    public async Task SearchEventsAsync_MissingProjectId_ReturnsNotFound()
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        var result = await tools.SearchEventsAsync("000000000000000000000000");

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.NotFound, result.Error?.Code);
        Assert.Null(result.Data);
    }


    [Fact]
    public async Task SearchStacksAsync_InvalidProjectId_ReturnsInvalidId()
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksRead);

        var result = await tools.SearchStacksAsync("bad-project-id");

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.InvalidId, result.Error?.Code);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task GetEventAsync_InvalidEventId_ReturnsInvalidId()
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        var result = await tools.GetEventAsync("bad-event-id", TestConstants.ProjectId);

        Assert.False(result.Ok);
        Assert.Null(result.Data);
        Assert.Equal(McpErrorCodes.InvalidId, result.Error?.Code);
    }

    [Fact]
    public async Task GetEventAsync_MissingEventId_ReturnsNotFound()
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        var result = await tools.GetEventAsync("000000000000000000000000", TestConstants.ProjectId);

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.NotFound, result.Error?.Code);
        Assert.Null(result.Data);
    }


    [Fact]
    public async Task GetEventAsync_DetailPayloadAboveMaximum_OmitsLargeDetails()
    {
        var (_, events) = await CreateDataAsync(d => d.Event().TestProject().Type(Event.KnownTypes.Error).Message("MCP large detail event"));
        var ev = events[0];
        ev.SetSimpleError(new SimpleError
        {
            Message = "Boom",
            Type = "System.InvalidOperationException",
            StackTrace = "at Test.Throw()"
        });
        ev.Data!["large"] = new string('x', 10_000);
        await _eventRepository.SaveAsync(ev, o => o.ImmediateConsistency());
        await RefreshDataAsync();
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        var result = await tools.GetEventAsync(ev.Id, TestConstants.ProjectId, maxDetailSize: 1024);
        var item = Data(result);

        Assert.True(result.Ok);
        Assert.NotNull(item.Details);
        Assert.True(item.Details.IsTruncated);
        Assert.Null(item.Details.Data);
        Assert.True(item.Details.Size > item.Details.MaxSize);
        Assert.NotNull(item.Details.TruncationMessage);
    }

    [Fact]
    public async Task GetEventAsync_InvalidMaxDetailSize_ReturnsError()
    {
        var (_, events) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP detail size"));
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        var result = await tools.GetEventAsync(events[0].Id, TestConstants.ProjectId, maxDetailSize: 100);

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.InvalidDetailSize, result.Error?.Code);
    }

    [Fact]
    public async Task GetFilterFields_McpScope_ReturnsSupportedFields()
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead);

        var result = tools.GetFilterFields();
        var item = Data(result);

        Assert.True(result.Ok);
        Assert.Contains("name", item.Projects.FilterFields);
        Assert.Contains("status", item.Stacks.FilterFields);
        Assert.Contains("path", item.Events.FilterFields);
        Assert.Empty(item.Stacks.DynamicFilterPrefixes);
        Assert.Contains("data.", item.Events.DynamicFilterPrefixes);
        Assert.Contains("labels.", item.Events.DynamicFilterPrefixes);
        Assert.Contains("measurement.", item.Events.DynamicSortPrefixes!);
        Assert.Contains("outcome", item.Events.FilterFields);
        Assert.Contains("result", item.Events.FilterFields);
        Assert.Contains("root_reference_id", item.Events.FilterFields);
        Assert.DoesNotContain("idx.", item.Events.DynamicFilterPrefixes);
        Assert.DoesNotContain("idx", item.Events.FilterFields);
        Assert.Contains("indexed for search", item.Events.Notes, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UpdateStackStatusAsync_StacksWriteScope_MarksFixedWithVersion()
    {
        var (stacks, _) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP write fixed"));
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksWrite);

        var result = await tools.UpdateStackStatusAsync(stacks[0].Id, "fixed", TestConstants.ProjectId, "1.0.2");
        var data = Data(result);

        Assert.True(result.Ok);
        Assert.Null(result.Error);
        Assert.True(data.Changed);
        Assert.Equal("fixed", data.Stack.Status);
        Assert.Equal("1.0.2", data.Stack.FixedInVersion);
        Assert.NotNull(data.Stack.DateFixed);

        var stack = await _stackRepository.GetByIdAsync(stacks[0].Id, o => o.ImmediateConsistency());
        Assert.NotNull(stack);
        Assert.Equal(StackStatus.Fixed, stack.Status);
        Assert.Equal("1.0.2", stack.FixedInVersion);
        Assert.NotNull(stack.DateFixed);
    }

    [Fact]
    public async Task UpdateStackStatusAsync_UnchangedFixedStatus_DoesNotSaveAgain()
    {
        try
        {
            TimeProvider.SetUtcNow(new DateTimeOffset(2026, 6, 25, 12, 0, 0, TimeSpan.Zero));
            var (stacks, _) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP write fixed idempotent"));
            var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksWrite);

            var firstResult = await tools.UpdateStackStatusAsync(stacks[0].Id, "fixed", TestConstants.ProjectId, "1.0.2");
            var first = Data(firstResult);
            TimeProvider.Advance(TimeSpan.FromHours(1));

            var secondResult = await tools.UpdateStackStatusAsync(stacks[0].Id, "fixed", TestConstants.ProjectId, "1.0.2");
            var second = Data(secondResult);

            Assert.True(secondResult.Ok);
            Assert.False(second.Changed);
            Assert.Equal(first.Stack.DateFixed, second.Stack.DateFixed);
            Assert.Equal(first.Stack.UpdatedUtc, second.Stack.UpdatedUtc);
        }
        finally
        {
            TimeProvider.Restore();
        }
    }

    [Fact]
    public async Task SetStackCriticalAsync_MultipleAccessibleProjectsWithoutProjectId_UpdatesStack()
    {
        var (stacks, _) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP direct stack write"));
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksWrite);

        var result = await tools.SetStackCriticalAsync(stacks[0].Id, critical: true);

        Assert.True(result.Ok);
        Assert.True(Data(result).Changed);
        Assert.True(Data(result).Stack.OccurrencesAreCritical);
    }

    [Fact]
    public async Task UpdateStackStatusAsync_MissingStacksWriteScope_ReturnsError()
    {
        var (stacks, _) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP write missing scope"));
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksRead);

        var result = await tools.UpdateStackStatusAsync(stacks[0].Id, "fixed", TestConstants.ProjectId);

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.Forbidden, result.Error?.Code);
        Assert.Equal(AuthorizationRoles.StacksWrite, result.Error?.Details?["requiredScope"]);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task UpdateStackStatusAsync_UserRoleWithoutStacksWriteScope_ReturnsError()
    {
        var (stacks, _) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP write user role missing scope"));
        var tools = await CreateToolsWithUserRoleAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksRead);

        var result = await tools.UpdateStackStatusAsync(stacks[0].Id, "fixed", TestConstants.ProjectId, fixedInVersion: "1.2.3");

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.Forbidden, result.Error?.Code);
        Assert.Equal(AuthorizationRoles.StacksWrite, result.Error?.Details?["requiredScope"]);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task UpdateStackStatusAsync_InvalidStatus_ReturnsError()
    {
        var (stacks, _) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP write invalid status"));
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksWrite);

        var result = await tools.UpdateStackStatusAsync(stacks[0].Id, "snoozed", TestConstants.ProjectId);

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.InvalidStatus, result.Error?.Code);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task SnoozeStackAsync_Duration_SnoozesStack()
    {
        try
        {
            TimeProvider.SetUtcNow(new DateTimeOffset(2026, 6, 25, 12, 0, 0, TimeSpan.Zero));
            var (stacks, _) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP write snooze"));
            var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksWrite);

            var result = await tools.SnoozeStackAsync(stacks[0].Id, TestConstants.ProjectId, duration: "2h");
            var data = Data(result);

            Assert.True(result.Ok);
            Assert.Null(result.Error);
            Assert.True(data.Changed);
            Assert.Equal("snoozed", data.Stack.Status);
            Assert.Equal(new DateTime(2026, 6, 25, 14, 0, 0, DateTimeKind.Utc), data.Stack.SnoozeUntilUtc);

            var stack = await _stackRepository.GetByIdAsync(stacks[0].Id, o => o.ImmediateConsistency());
            Assert.NotNull(stack);
            Assert.Equal(StackStatus.Snoozed, stack.Status);
            Assert.Equal(new DateTime(2026, 6, 25, 14, 0, 0, DateTimeKind.Utc), stack.SnoozeUntilUtc);
        }
        finally
        {
            TimeProvider.Restore();
        }
    }

    [Fact]
    public async Task SnoozeStackAsync_SameSnoozeWithFixedMetadata_ClearsFixedMetadata()
    {
        try
        {
            TimeProvider.SetUtcNow(new DateTimeOffset(2026, 6, 25, 12, 0, 0, TimeSpan.Zero));
            var (stacks, _) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP repair snooze metadata"));
            var stack = stacks[0];
            stack.Status = StackStatus.Snoozed;
            stack.SnoozeUntilUtc = new DateTime(2026, 6, 25, 14, 0, 0, DateTimeKind.Utc);
            stack.DateFixed = new DateTime(2026, 6, 24, 12, 0, 0, DateTimeKind.Utc);
            stack.FixedInVersion = "1.2.3";
            await _stackRepository.SaveAsync(stack, o => o.ImmediateConsistency());
            var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksWrite);

            var result = await tools.SnoozeStackAsync(stack.Id, TestConstants.ProjectId, duration: "2h");

            Assert.True(result.Ok);
            Assert.True(Data(result).Changed);
            var savedStack = await _stackRepository.GetByIdAsync(stack.Id, o => o.ImmediateConsistency());
            Assert.NotNull(savedStack);
            Assert.Null(savedStack.DateFixed);
            Assert.Null(savedStack.FixedInVersion);
        }
        finally
        {
            TimeProvider.Restore();
        }
    }

    [Fact]
    public async Task SnoozeStackAsync_TooShort_ReturnsError()
    {
        var (stacks, _) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP write snooze short"));
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksWrite);

        var result = await tools.SnoozeStackAsync(stacks[0].Id, TestConstants.ProjectId, duration: "1m");

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.InvalidSnooze, result.Error?.Code);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task SetStackCriticalAsync_StacksWriteScope_TogglesCritical()
    {
        var (stacks, _) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP write critical"));
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksWrite);

        var result = await tools.SetStackCriticalAsync(stacks[0].Id, critical: true, projectId: TestConstants.ProjectId);
        var data = Data(result);

        Assert.True(result.Ok);
        Assert.Null(result.Error);
        Assert.True(data.Changed);
        Assert.True(data.Stack.OccurrencesAreCritical);

        var stack = await _stackRepository.GetByIdAsync(stacks[0].Id, o => o.ImmediateConsistency());
        Assert.NotNull(stack);
        Assert.True(stack.OccurrencesAreCritical);
    }

    [Fact]
    public async Task SetStackCriticalAsync_UnchangedValue_DoesNotSaveAgain()
    {
        try
        {
            TimeProvider.SetUtcNow(new DateTimeOffset(2026, 6, 25, 12, 0, 0, TimeSpan.Zero));
            var (stacks, _) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP write critical idempotent"));
            var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksWrite);

            var firstResult = await tools.SetStackCriticalAsync(stacks[0].Id, critical: true, projectId: TestConstants.ProjectId);
            var first = Data(firstResult);
            TimeProvider.Advance(TimeSpan.FromHours(1));

            var secondResult = await tools.SetStackCriticalAsync(stacks[0].Id, critical: true, projectId: TestConstants.ProjectId);
            var second = Data(secondResult);

            Assert.True(secondResult.Ok);
            Assert.False(second.Changed);
            Assert.Equal(first.Stack.UpdatedUtc, second.Stack.UpdatedUtc);
        }
        finally
        {
            TimeProvider.Restore();
        }
    }

    [Fact]
    public async Task AddStackReferenceLinkAsync_StacksWriteScope_AddsReference()
    {
        var (stacks, _) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP write reference"));
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksWrite);

        var result = await tools.AddStackReferenceLinkAsync(stacks[0].Id, " https://github.com/exceptionless/Exceptionless/issues/123 ", TestConstants.ProjectId);
        var data = Data(result);

        Assert.True(result.Ok);
        Assert.Null(result.Error);
        Assert.True(data.Changed);
        Assert.Contains("https://github.com/exceptionless/Exceptionless/issues/123", data.Stack.References);

        var stack = await _stackRepository.GetByIdAsync(stacks[0].Id, o => o.ImmediateConsistency());
        Assert.NotNull(stack);
        Assert.Contains("https://github.com/exceptionless/Exceptionless/issues/123", stack.References);
    }

    [Fact]
    public async Task AddStackReferenceLinkAsync_DuplicateReference_ReturnsUnchanged()
    {
        const string url = "https://github.com/exceptionless/Exceptionless/issues/123";
        var (stacks, _) = await CreateDataAsync(d => d.Event().TestProject().StackReference(url).Message("MCP write duplicate reference"));
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksWrite);

        var result = await tools.AddStackReferenceLinkAsync(stacks[0].Id, url, TestConstants.ProjectId);
        var data = Data(result);

        Assert.True(result.Ok);
        Assert.Null(result.Error);
        Assert.False(data.Changed);
        Assert.Single(data.Stack.References);
        Assert.Contains(url, data.Stack.References);
    }

    [Fact]
    public async Task AddStackReferenceLinkAsync_EmptyUrl_ReturnsError()
    {
        var (stacks, _) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP write empty reference"));
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksWrite);

        var result = await tools.AddStackReferenceLinkAsync(stacks[0].Id, " ", TestConstants.ProjectId);

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.InvalidReferenceLink, result.Error?.Code);
        Assert.Null(result.Data);
    }

    [Theory]
    [InlineData("not-a-url")]
    [InlineData("/relative")]
    [InlineData("mailto:test@example.com")]
    public async Task AddStackReferenceLinkAsync_InvalidUrl_ReturnsInvalidReferenceUrl(string url)
    {
        var (stacks, _) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP write invalid reference"));
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksWrite);

        var result = await tools.AddStackReferenceLinkAsync(stacks[0].Id, url, TestConstants.ProjectId);

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.InvalidReferenceUrl, result.Error?.Code);
        Assert.Null(result.Data);
    }


    [Fact]
    public async Task RemoveStackReferenceLinkAsync_StacksWriteScope_RemovesReference()
    {
        const string url = "https://github.com/exceptionless/Exceptionless/issues/123";
        var (stacks, _) = await CreateDataAsync(d => d.Event().TestProject().StackReference(url).Message("MCP remove reference"));
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksWrite);

        var result = await tools.RemoveStackReferenceLinkAsync(stacks[0].Id, url, TestConstants.ProjectId);
        var data = Data(result);

        Assert.True(result.Ok);
        Assert.Null(result.Error);
        Assert.True(data.Changed);
        Assert.DoesNotContain(url, data.Stack.References);

        var stack = await _stackRepository.GetByIdAsync(stacks[0].Id, o => o.ImmediateConsistency());
        Assert.NotNull(stack);
        Assert.DoesNotContain(url, stack.References);
    }

    [Fact]
    public async Task RemoveStackReferenceLinkAsync_MissingReference_ReturnsUnchanged()
    {
        const string url = "https://github.com/exceptionless/Exceptionless/issues/123";
        var (stacks, _) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP remove missing reference"));
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksWrite);

        var result = await tools.RemoveStackReferenceLinkAsync(stacks[0].Id, url, TestConstants.ProjectId);
        var data = Data(result);

        Assert.True(result.Ok);
        Assert.Null(result.Error);
        Assert.False(data.Changed);
        Assert.Empty(data.Stack.References);
    }

    [Fact]
    public async Task RemoveStackReferenceLinkAsync_EmptyUrl_ReturnsError()
    {
        var (stacks, _) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP remove empty reference"));
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksWrite);

        var result = await tools.RemoveStackReferenceLinkAsync(stacks[0].Id, " ", TestConstants.ProjectId);

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.InvalidReferenceLink, result.Error?.Code);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task GetStackEventsAsync_WithAfterCursor_ReturnsNextPage()
    {
        var (stacks, _) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP cursor").Create(1));
        await RefreshDataAsync();
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);

        var firstPage = await tools.GetStackEventsAsync(stacks[0].Id, TestConstants.ProjectId, limit: 1);

        Assert.True(firstPage.Ok);
        Assert.Null(firstPage.Error);
        var pagination = firstPage.Pagination;
        Assert.NotNull(pagination);
        Assert.True(pagination.HasMore);
        Assert.NotNull(pagination.After);

        var secondPage = await tools.GetStackEventsAsync(stacks[0].Id, TestConstants.ProjectId, limit: 1, after: pagination.After);

        Assert.True(secondPage.Ok);
        Assert.Null(secondPage.Error);
        Assert.NotEmpty(Items(secondPage));
        Assert.DoesNotContain(Items(secondPage), e => e.Id == Items(firstPage).Single().Id);
    }

    [Theory]
    [InlineData(nameof(ExceptionlessMcpTools.ListProjectsAsync), "after")]
    [InlineData(nameof(ExceptionlessMcpTools.ListProjectsAsync), "before")]
    [InlineData(nameof(ExceptionlessMcpTools.SearchStacksAsync), "after")]
    [InlineData(nameof(ExceptionlessMcpTools.SearchStacksAsync), "before")]
    [InlineData(nameof(ExceptionlessMcpTools.GetStackEventsAsync), "after")]
    [InlineData(nameof(ExceptionlessMcpTools.GetStackEventsAsync), "before")]
    [InlineData(nameof(ExceptionlessMcpTools.SearchEventsAsync), "after")]
    [InlineData(nameof(ExceptionlessMcpTools.SearchEventsAsync), "before")]
    public async Task PagedTools_InvalidCursor_ReturnsInvalidCursor(string methodName, string cursorField)
    {
        var (stacks, _) = await CreateDataAsync(d => d.Event().TestProject().Message("MCP invalid cursor"));
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead, AuthorizationRoles.StacksRead, AuthorizationRoles.EventsRead);
        string? after = cursorField == "after" ? "not-a-valid-cursor!" : null;
        string? before = cursorField == "before" ? "not-a-valid-cursor!" : null;

        (bool Ok, McpErrorInfo? Error, object? Data) result = methodName switch
        {
            nameof(ExceptionlessMcpTools.ListProjectsAsync) => ToResult(await tools.ListProjectsAsync(TestConstants.OrganizationId, after: after, before: before)),
            nameof(ExceptionlessMcpTools.SearchStacksAsync) => ToResult(await tools.SearchStacksAsync(TestConstants.ProjectId, after: after, before: before)),
            nameof(ExceptionlessMcpTools.GetStackEventsAsync) => ToResult(await tools.GetStackEventsAsync(stacks[0].Id, TestConstants.ProjectId, after: after, before: before)),
            nameof(ExceptionlessMcpTools.SearchEventsAsync) => ToResult(await tools.SearchEventsAsync(TestConstants.ProjectId, after: after, before: before)),
            _ => throw new InvalidOperationException($"Unexpected method {methodName}.")
        };

        Assert.False(result.Ok);
        Assert.Equal(McpErrorCodes.InvalidCursor, result.Error?.Code);
        Assert.Equal($"{cursorField} is not a valid pagination cursor.", result.Error?.Message);
        Assert.Equal(cursorField, result.Error?.Details?["field"]);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task ListProjectsAsync_OutputSchemaDoesNotRequireNullableFields()
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead);
        var method = typeof(ExceptionlessMcpTools).GetMethod(nameof(ExceptionlessMcpTools.ListProjectsAsync)) ?? throw new InvalidOperationException("Could not find ListProjectsAsync.");
        var tool = McpServerTool.Create(method, tools, new McpServerToolCreateOptions());
        var outputSchema = tool.ProtocolTool.OutputSchema ?? throw new InvalidOperationException("The list_projects tool must advertise an output schema.");

        var paginationSchema = GetSchemaProperty(outputSchema, outputSchema, "pagination");
        Assert.DoesNotContain("after", RequiredProperties(paginationSchema));
        Assert.DoesNotContain("before", RequiredProperties(paginationSchema));

        var dataSchema = GetSchemaProperty(outputSchema, outputSchema, "data");
        var itemsSchema = GetSchemaProperty(outputSchema, dataSchema, "items");
        var projectSchema = ResolveSchema(outputSchema, itemsSchema.GetProperty("items"));
        Assert.DoesNotContain("isConfigured", RequiredProperties(projectSchema));
        Assert.DoesNotContain("lastEventDateUtc", RequiredProperties(projectSchema));
    }

    [Fact]
    public async Task ListProjectsAsync_OrganizationIdIsOptionalInSchema()
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead);
        var method = typeof(ExceptionlessMcpTools).GetMethod(nameof(ExceptionlessMcpTools.ListProjectsAsync)) ?? throw new InvalidOperationException("Could not find ListProjectsAsync.");
        var tool = McpServerTool.Create(method, tools, new McpServerToolCreateOptions());

        Assert.True(tool.ProtocolTool.InputSchema.GetProperty("properties").TryGetProperty("organizationId", out _));
        Assert.DoesNotContain("organizationId", RequiredProperties(tool.ProtocolTool.InputSchema));
    }

    [Theory]
    [InlineData(nameof(ExceptionlessMcpTools.ListProjectsAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.SearchStacksAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.GetStackEventsAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.SearchEventsAsync))]
    public async Task PagedTools_SchemaIncludesCursorParameters(string methodName)
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead, AuthorizationRoles.StacksRead, AuthorizationRoles.EventsRead);
        var method = typeof(ExceptionlessMcpTools).GetMethod(methodName) ?? throw new InvalidOperationException($"Could not find {methodName}.");
        var tool = McpServerTool.Create(method, tools, new McpServerToolCreateOptions());
        var properties = tool.ProtocolTool.InputSchema.GetProperty("properties");

        Assert.True(properties.TryGetProperty("after", out var after), "The after cursor must be advertised in the MCP tool schema.");
        Assert.True(properties.TryGetProperty("before", out var before), "The before cursor must be advertised in the MCP tool schema.");
        Assert.Contains("cursor", after.GetProperty("description").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("cursor", before.GetProperty("description").GetString(), StringComparison.OrdinalIgnoreCase);

        var limit = properties.GetProperty("limit");
        string? limitDescription = limit.GetProperty("description").GetString();
        Assert.Contains("capped at 100", limitDescription, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("cursor", limitDescription, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(nameof(ExceptionlessMcpTools.ListProjectsAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.SearchStacksAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.GetStackEventsAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.SearchEventsAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.CountEventsAsync))]
    public async Task FilteredTools_SchemaDescribesSupportedFilterFields(string methodName)
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead, AuthorizationRoles.StacksRead, AuthorizationRoles.EventsRead);
        var method = typeof(ExceptionlessMcpTools).GetMethod(methodName) ?? throw new InvalidOperationException($"Could not find {methodName}.");
        var tool = McpServerTool.Create(method, tools, new McpServerToolCreateOptions());
        var properties = tool.ProtocolTool.InputSchema.GetProperty("properties");
        var filter = properties.GetProperty("filter");

        string? description = filter.GetProperty("description").GetString();
        Assert.Contains("Supported fields", description, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(nameof(ExceptionlessMcpTools.SearchStacksAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.GetStackEventsAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.SearchEventsAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.CountEventsAsync))]
    public async Task TimeScopedTools_SchemaIncludesTimeRangeParameters(string methodName)
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksRead, AuthorizationRoles.EventsRead);
        var method = typeof(ExceptionlessMcpTools).GetMethod(methodName) ?? throw new InvalidOperationException($"Could not find {methodName}.");
        var tool = McpServerTool.Create(method, tools, new McpServerToolCreateOptions());
        var properties = tool.ProtocolTool.InputSchema.GetProperty("properties");

        Assert.True(properties.TryGetProperty("time", out var time), "The time range must be advertised in the MCP tool schema.");
        Assert.True(properties.TryGetProperty("timeZone", out var timeZone), "The time zone must be advertised in the MCP tool schema.");
        Assert.Contains("[now/d TO now/d]", time.GetProperty("description").GetString(), StringComparison.Ordinal);
        Assert.Contains("IANA", timeZone.GetProperty("description").GetString(), StringComparison.Ordinal);
        Assert.False(properties.TryGetProperty("last", out _));
        Assert.False(properties.TryGetProperty("startUtc", out _));
        Assert.False(properties.TryGetProperty("endUtc", out _));
    }

    [Fact]
    public async Task CountEventsAsync_SchemaIncludesGroupByParameters()
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.EventsRead);
        var method = typeof(ExceptionlessMcpTools).GetMethod(nameof(ExceptionlessMcpTools.CountEventsAsync)) ?? throw new InvalidOperationException("Could not find CountEventsAsync.");
        var tool = McpServerTool.Create(method, tools, new McpServerToolCreateOptions());
        var properties = tool.ProtocolTool.InputSchema.GetProperty("properties");

        Assert.True(properties.TryGetProperty("groupBy", out var groupBy), "The groupBy input must be advertised in the MCP tool schema.");
        Assert.True(properties.TryGetProperty("groupLimit", out var groupLimit), "The groupLimit input must be advertised in the MCP tool schema.");
        Assert.Contains("version", groupBy.GetProperty("description").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("capped at 25", groupLimit.GetProperty("description").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetClientSetupInstructionsAsync_SchemaAdvertisesExpoPlatform()
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead);
        var method = typeof(ExceptionlessMcpTools).GetMethod(nameof(ExceptionlessMcpTools.GetClientSetupInstructionsAsync)) ?? throw new InvalidOperationException("Could not find GetClientSetupInstructionsAsync.");
        var tool = McpServerTool.Create(method, tools, new McpServerToolCreateOptions());
        var properties = tool.ProtocolTool.InputSchema.GetProperty("properties");

        Assert.True(properties.TryGetProperty("projectId", out _), "The projectId input must be advertised in the MCP tool schema.");
        Assert.True(properties.TryGetProperty("platform", out var platform), "The platform input must be advertised in the MCP tool schema.");
        Assert.Contains("expo", platform.GetProperty("description").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(nameof(ExceptionlessMcpTools.GetProjectAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.GetClientSetupInstructionsAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.SearchStacksAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.GetStackAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.GetStackEventsAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.SearchEventsAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.GetEventAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.CountEventsAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.UpdateStackStatusAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.SnoozeStackAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.SetStackCriticalAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.AddStackReferenceLinkAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.RemoveStackReferenceLinkAsync))]
    public async Task ProjectScopedTools_ProjectIdIsOptionalInSchema(string methodName)
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.ProjectsRead, AuthorizationRoles.StacksRead, AuthorizationRoles.EventsRead);
        var method = typeof(ExceptionlessMcpTools).GetMethod(methodName) ?? throw new InvalidOperationException($"Could not find {methodName}.");
        var tool = McpServerTool.Create(method, tools, new McpServerToolCreateOptions());
        var properties = tool.ProtocolTool.InputSchema.GetProperty("properties");

        Assert.True(properties.TryGetProperty("projectId", out _), "The projectId input must be advertised in the MCP tool schema.");
        Assert.DoesNotContain("projectId", RequiredProperties(tool.ProtocolTool.InputSchema));
    }

    [Theory]
    [InlineData(nameof(ExceptionlessMcpTools.UpdateStackStatusAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.SnoozeStackAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.SetStackCriticalAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.AddStackReferenceLinkAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.RemoveStackReferenceLinkAsync))]
    public async Task StackWriteTools_SchemaAdvertisesWriteInputs(string methodName)
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksWrite);
        var method = typeof(ExceptionlessMcpTools).GetMethod(methodName) ?? throw new InvalidOperationException($"Could not find {methodName}.");
        var tool = McpServerTool.Create(method, tools, new McpServerToolCreateOptions());
        var properties = tool.ProtocolTool.InputSchema.GetProperty("properties");

        Assert.True(properties.TryGetProperty("stackId", out _), "The stackId input must be advertised in the MCP tool schema.");
        Assert.True(properties.TryGetProperty("projectId", out _), "The projectId input must be advertised in the MCP tool schema.");
        switch (methodName)
        {
            case nameof(ExceptionlessMcpTools.UpdateStackStatusAsync):
                Assert.True(properties.TryGetProperty("status", out _), "The status input must be advertised in the MCP tool schema.");
                Assert.True(properties.TryGetProperty("fixedInVersion", out _), "The fixedInVersion input must be advertised in the MCP tool schema.");
                break;
            case nameof(ExceptionlessMcpTools.SnoozeStackAsync):
                Assert.True(properties.TryGetProperty("duration", out _), "The duration input must be advertised in the MCP tool schema.");
                Assert.True(properties.TryGetProperty("snoozeUntilUtc", out _), "The snoozeUntilUtc input must be advertised in the MCP tool schema.");
                break;
            case nameof(ExceptionlessMcpTools.SetStackCriticalAsync):
                Assert.True(properties.TryGetProperty("critical", out _), "The critical input must be advertised in the MCP tool schema.");
                break;
            case nameof(ExceptionlessMcpTools.AddStackReferenceLinkAsync):
                Assert.True(properties.TryGetProperty("url", out _), "The url input must be advertised in the MCP tool schema.");
                break;
            case nameof(ExceptionlessMcpTools.RemoveStackReferenceLinkAsync):
                Assert.True(properties.TryGetProperty("url", out _), "The url input must be advertised in the MCP tool schema.");
                break;
        }
    }

    [Theory]
    [InlineData(nameof(ExceptionlessMcpTools.GetEventAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.GetStackAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.SearchStacksAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.UpdateStackStatusAsync))]
    [InlineData(nameof(ExceptionlessMcpTools.SetStackCriticalAsync))]
    public async Task McpTools_AdvertiseClientFriendlyAnnotations(string methodName)
    {
        var tools = await CreateToolsAsync(AuthorizationRoles.McpRead, AuthorizationRoles.StacksRead, AuthorizationRoles.EventsRead, AuthorizationRoles.StacksWrite);
        var method = typeof(ExceptionlessMcpTools).GetMethod(methodName) ?? throw new InvalidOperationException($"Could not find {methodName}.");
        var protocolTool = McpServerTool.Create(method, tools, new McpServerToolCreateOptions()).ProtocolTool;
        var annotations = Assert.IsType<ModelContextProtocol.Protocol.ToolAnnotations>(protocolTool.Annotations);

        Assert.False(String.IsNullOrWhiteSpace(annotations.Title));
        Assert.False(annotations.OpenWorldHint);
    }


    private Task<ExceptionlessMcpTools> CreateToolsAsync(params string[] scopes)
    {
        return CreateToolsAsync(includeUserRole: false, grantId: Guid.NewGuid().ToString("N"), organizationIds: null, scopes);
    }

    private Task<ExceptionlessMcpTools> CreateToolsWithUserRoleAsync(params string[] scopes)
    {
        return CreateToolsAsync(includeUserRole: true, grantId: Guid.NewGuid().ToString("N"), organizationIds: null, scopes);
    }

    private Task<ExceptionlessMcpTools> CreateToolsForOrganizationsAsync(string grantId, IReadOnlyCollection<string> organizationIds, params string[] scopes)
    {
        return CreateToolsAsync(includeUserRole: false, grantId, organizationIds, scopes);
    }

    private Task<ExceptionlessMcpTools> CreateToolsAsync(bool includeUserRole, string grantId, IReadOnlyCollection<string>? organizationIds, params string[] scopes)
        => CreateToolsAsync(includeUserRole, grantId, organizationIds, assistantToolContext: null, scopes);

    private Task<ExceptionlessMcpTools> CreateToolsAsync(
        bool includeUserRole,
        string grantId,
        IReadOnlyCollection<string>? organizationIds,
        AssistantToolContext? assistantToolContext,
        params string[] scopes)
    {
        organizationIds ??= [TestConstants.OrganizationId];

        var user = new User
        {
            Id = TestConstants.UserId,
            FullName = "MCP Test User",
            EmailAddress = SampleDataService.TEST_USER_EMAIL
        };

        foreach (string organizationId in organizationIds)
            user.OrganizationIds.Add(organizationId);

        var utcNow = TimeProvider.GetUtcNow().UtcDateTime;
        var token = new OAuthToken
        {
            Id = Guid.NewGuid().ToString("N"),
            UserId = user.Id,
            ClientId = "test-client",
            GrantId = grantId,
            Resource = "http://localhost/mcp",
            AccessTokenHash = OAuthService.CreateTokenHash("mcp-tools-access-token"),
            Scopes = scopes.ToHashSet(StringComparer.Ordinal),
            OrganizationIds = organizationIds.ToHashSet(StringComparer.Ordinal),
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow,
            CreatedBy = user.Id
        };

        var identity = user.ToIdentity(token, organizationIds);
        if (includeUserRole)
            identity.AddClaim(new Claim(ClaimTypes.Role, AuthorizationRoles.User));

        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(identity)
        };
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("localhost");
        var accessor = new TestHttpContextAccessor { HttpContext = context };
        var contextService = new McpContextService(
            accessor,
            _organizationRepository,
            _projectRepository,
            assistantToolContext);

        return Task.FromResult(new ExceptionlessMcpTools(
            accessor,
            _organizationRepository,
            _projectRepository,
            _stackRepository,
            _eventRepository,
            _tokenRepository,
            GetService<StackQueryValidator>(),
            GetService<PersistentEventQueryValidator>(),
            contextService,
            GetService<SemanticVersionParser>(),
            GetService<ITextSerializer>(),
            GetService<ILogger<ExceptionlessMcpTools>>(),
            TimeProvider,
            GetService<EventTelemetryService>(),
            null!,
            assistantToolContext));
    }


    private sealed class TestHttpContextAccessor : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; }
    }
    private static IReadOnlyCollection<T> Items<T>(McpResponse<McpListData<T>> result)
    {
        Assert.NotNull(result.Data);
        return result.Data!.Items;
    }

    private static JsonElement GetSchemaProperty(JsonElement rootSchema, JsonElement schema, string propertyName)
    {
        schema = ResolveSchema(rootSchema, schema);
        var propertySchema = schema.GetProperty("properties").GetProperty(propertyName);

        return ResolveSchema(rootSchema, propertySchema);
    }

    private static JsonElement ResolveSchema(JsonElement rootSchema, JsonElement schema)
    {
        if (schema.TryGetProperty("$ref", out var reference))
            return ResolveSchemaReference(rootSchema, reference.GetString() ?? throw new InvalidOperationException("Schema reference is empty."));

        if (schema.TryGetProperty("anyOf", out var anyOf))
            return anyOf.EnumerateArray().Select(candidate => ResolveSchema(rootSchema, candidate)).First(candidate => IsObjectSchema(candidate));

        if (schema.TryGetProperty("oneOf", out var oneOf))
            return oneOf.EnumerateArray().Select(candidate => ResolveSchema(rootSchema, candidate)).First(candidate => IsObjectSchema(candidate));

        return schema;
    }

    private static JsonElement ResolveSchemaReference(JsonElement rootSchema, string reference)
    {
        if (!reference.StartsWith("#/", StringComparison.Ordinal))
            throw new InvalidOperationException($"Only local schema references are supported. Reference: {reference}");

        var current = rootSchema;
        foreach (string segment in reference[2..].Split('/'))
            current = current.GetProperty(segment.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal));

        return ResolveSchema(rootSchema, current);
    }

    private static IReadOnlyCollection<string> RequiredProperties(JsonElement schema)
    {
        schema = ResolveSchema(schema, schema);
        return schema.TryGetProperty("required", out var required)
            ? required.EnumerateArray().Select(property => property.GetString()!).ToArray()
            : [];
    }

    private static bool IsObjectSchema(JsonElement schema)
    {
        return schema.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "object";
    }

    private static T Data<T>(McpResponse<T> result)
    {
        Assert.NotNull(result.Data);
        return result.Data!;
    }

    private static (bool Ok, McpErrorInfo? Error, object? Data) ToResult<T>(McpResponse<McpListData<T>> response)
    {
        return (response.Ok, response.Error, response.Data);
    }
}
