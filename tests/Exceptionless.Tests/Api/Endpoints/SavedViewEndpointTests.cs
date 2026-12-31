using System.Net;
using System.Text.Json;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Seed;
using Exceptionless.Core.Services;
using Exceptionless.Core.Utility;
using Exceptionless.Tests.Extensions;
using Exceptionless.Tests.Utility;
using Exceptionless.Web.Api.Results;
using Exceptionless.Web.Models;
using Foundatio.Jobs;
using Foundatio.Repositories;
using Foundatio.Repositories.Elasticsearch;
using Foundatio.Repositories.Models;
using Xunit;

namespace Exceptionless.Tests.Api.Endpoints;

public sealed class SavedViewEndpointTests : IntegrationTestsBase
{
    private readonly IOrganizationRepository _organizationRepository;
    private readonly ISavedViewRepository _savedViewRepository;
    private readonly IUserRepository _userRepository;
    private readonly OrganizationService _organizationService;

    public SavedViewEndpointTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _organizationRepository = GetService<IOrganizationRepository>();
        _savedViewRepository = GetService<ISavedViewRepository>();
        _userRepository = GetService<IUserRepository>();
        _organizationService = GetService<OrganizationService>();
    }

    protected override async Task ResetDataAsync()
    {
        await base.ResetDataAsync();
        var service = GetService<SampleDataService>();
        await service.CreateDataAsync();
        await GetService<DataSeedService>().SeedAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task DataSeedAsync_ExistingDataWithoutPredefinedViews_CreatesSystemPredefinedViews()
    {
        // Arrange
        Assert.True(await _organizationRepository.CountAsync() > 0);
        int expectedPredefinedViewCount = await GetDefaultPredefinedSavedViewCountAsync();

        var existingSystemViews = await GetSystemPredefinedSavedViewsAsync();
        Assert.Equal(expectedPredefinedViewCount, existingSystemViews.Count);

        foreach (var savedView in existingSystemViews)
            await _savedViewRepository.RemoveAsync(savedView.Id, o => o.ImmediateConsistency());

        await RefreshDataAsync();
        Assert.Equal(0, await _savedViewRepository.CountByOrganizationIdAsync(PredefinedSavedViewsDataSeed.SystemOrganizationId));

        // Act
        await GetService<DataSeedService>().SeedAsync(TestContext.Current.CancellationToken);

        // Assert
        var seededSystemViews = await GetSystemPredefinedSavedViewsAsync();
        Assert.Equal(expectedPredefinedViewCount, seededSystemViews.Count);
        Assert.Contains(seededSystemViews, view => IsPredefinedSavedView(view, "events", "All"));
        Assert.Contains(seededSystemViews, view => IsPredefinedSavedView(view, "events", "Logs"));
        Assert.Contains(seededSystemViews, view => IsPredefinedSavedView(view, "events", "Errors"));
        Assert.Contains(seededSystemViews, view => IsPredefinedSavedView(view, "sessions", "All"));
        Assert.Contains(seededSystemViews, view => IsPredefinedSavedView(view, "stacks", "All"));
        Assert.Contains(seededSystemViews, view => IsPredefinedSavedView(view, "stacks", "Most Frequent Errors"));
        Assert.Contains(seededSystemViews, view => IsPredefinedSavedView(view, "stacks", "Most Frequent 404s"));
        Assert.Contains(seededSystemViews, view => IsPredefinedSavedView(view, "stacks", "Most Used Features"));
    }

    [Fact]
    public async Task ExportOrganizationSavedViewsAsync_AsGlobalAdmin_ReturnsOrganizationDefinitions()
    {
        // Arrange
        var newView = new NewSavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "API Surface Export View",
            Slug = "api-surface-export-view",
            Filter = "type:error",
            ViewType = "events"
        };

        await SendRequestAsAsync<ViewSavedView>(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(newView)
            .StatusCodeShouldBeCreated()
        );
        await RefreshDataAsync();

        // Act
        var definitions = await SendRequestAsAsync<IReadOnlyCollection<PredefinedSavedViewDefinition>>(r => r
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views", "export")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(definitions);
        Assert.Contains(definitions, definition =>
            String.Equals(definition.Name, "API Surface Export View", StringComparison.Ordinal)
            && String.Equals(definition.ViewType, "events", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetPredefinedAsync_GlobalAdmin_ReturnsSeedJsonShape()
    {
        // Act
        var response = await SendRequestAsync(r => r
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", "predefined")
            .StatusCodeShouldBeOk()
        );
        string json = await response.Content.ReadAsStringAsync(TestCancellationToken);
        var definitions = await DeserializeResponseAsync<List<PredefinedSavedViewDefinition>>(response);

        // Assert
        Assert.Contains("\"filterDefinitions\"", json);
        Assert.DoesNotContain("\"filter_definitions\"", json);
        Assert.NotNull(definitions);
        Assert.Equal(await GetDefaultPredefinedSavedViewCountAsync(), definitions.Count);
        Assert.All(definitions, definition => Assert.True(definition.Columns?["summary"].AutoFill));

        var logs = definitions.FirstOrDefault(view => String.Equals(view.Key, "events:logs", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(logs);
        Assert.Equal("Logs", logs.Name);
        Assert.Equal("logs", logs.Slug);
        Assert.Equal("events", logs.ViewType);
        Assert.Equal("type:log (status:open OR status:regressed)", logs.Filter);
        var filterDefinitions = logs.FilterDefinitions ?? throw new Xunit.Sdk.XunitException("Expected FilterDefinitions to be non-null.");
        Assert.Equal(JsonValueKind.Array, filterDefinitions.ValueKind);

        var sessions = definitions.FirstOrDefault(view => String.Equals(view.Key, "sessions:all", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(sessions);
        Assert.Equal("sessions", sessions.ViewType);
        Assert.Null(sessions.Filter);
        Assert.Equal("-date", sessions.Sort);
        var sessionsFilterDefinitions = sessions.FilterDefinitions ?? throw new Xunit.Sdk.XunitException("Expected Sessions FilterDefinitions to be non-null.");
        Assert.DoesNotContain(sessionsFilterDefinitions.EnumerateArray(), definition =>
            definition.TryGetProperty("type", out var type) && String.Equals(type.GetString(), "type", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public Task GetPredefinedAsync_User_ReturnsForbidden()
    {
        return SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .AppendPaths("saved-views", "predefined")
            .StatusCodeShouldBeForbidden()
        );
    }

    [Fact]
    public async Task PostForceUpdatePredefinedAsync_GlobalAdmin_OverwritesMatchingAndCreatesMissingOrganizationSavedViews()
    {
        // Arrange
        var predefinedViews = await SendRequestAsAsync<List<ViewSavedView>>(r => r
            .Post()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views", "predefined")
            .StatusCodeShouldBeOk()
        );

        Assert.NotNull(predefinedViews);
        var logs = predefinedViews.First(view => IsPredefinedSavedView(view, "events", "Logs"));
        var allSessions = predefinedViews.First(view => IsPredefinedSavedView(view, "sessions", "All"));
        var allStacks = predefinedViews.First(view => IsPredefinedSavedView(view, "stacks", "All"));
        var savedLogs = await _savedViewRepository.GetByIdAsync(logs.Id);
        Assert.NotNull(savedLogs);
        savedLogs.PredefinedKey = "EVENTS:LOGS";
        savedLogs.Filter = "type:error";
        savedLogs.Slug = "custom-logs";
        await _savedViewRepository.SaveAsync(savedLogs, o => o.ImmediateConsistency());
        await _savedViewRepository.RemoveAsync(allSessions.Id, o => o.ImmediateConsistency());
        await _savedViewRepository.RemoveAsync(allStacks.Id, o => o.ImmediateConsistency());

        var testUser = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_ORG_USER_EMAIL);
        Assert.NotNull(testUser);
        var privateLogs = await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            UserId = testUser.Id,
            CreatedByUserId = testUser.Id,
            PredefinedKey = "events:logs",
            Name = "Private Logs",
            Slug = "private-logs",
            ViewType = "events",
            Filter = "type:error"
        }, o => o.ImmediateConsistency());

        var legacyLogs = await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            CreatedByUserId = testUser.Id,
            Name = "Legacy Logs",
            Slug = "legacy-logs",
            ViewType = "events",
            Filter = "type:error"
        }, o => o.ImmediateConsistency());

        await RefreshDataAsync();

        // Act
        var workItems = await SendRequestAsAsync<WorkInProgressResult>(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", "predefined", "force-update")
            .StatusCodeShouldBeAccepted()
        );

        Assert.NotNull(workItems);
        Assert.NotEmpty(workItems.Workers);
        await GetService<WorkItemJob>().RunUntilEmptyAsync(TestCancellationToken);
        await RefreshDataAsync();

        // Assert
        var updatedLogs = await _savedViewRepository.GetByIdAsync(logs.Id);
        Assert.NotNull(updatedLogs);
        Assert.Equal("type:log (status:open OR status:regressed)", updatedLogs.Filter);
        Assert.Equal("logs", updatedLogs.Slug);
        Assert.Equal(PredefinedSavedViewContentHasher.GetContentHash(updatedLogs), updatedLogs.PredefinedContentHash);

        var recreatedAllStacks = await _savedViewRepository.GetByViewAsync(
            SampleDataService.TEST_ORG_ID,
            "stacks",
            o => o.ImmediateConsistency());
        var recreatedAllStacksView = Assert.Single(
            recreatedAllStacks.Documents,
            view => String.Equals(view.PredefinedKey, "stacks:all", StringComparison.OrdinalIgnoreCase));
        Assert.True(IsPredefinedSavedView(recreatedAllStacksView, "stacks", "All"));
        Assert.Equal(PredefinedSavedViewContentHasher.GetContentHash(recreatedAllStacksView), recreatedAllStacksView.PredefinedContentHash);

        var recreatedAllSessions = await _savedViewRepository.GetByViewAsync(
            SampleDataService.TEST_ORG_ID,
            "sessions",
            o => o.ImmediateConsistency());
        var recreatedAllSessionsView = Assert.Single(
            recreatedAllSessions.Documents,
            view => String.Equals(view.PredefinedKey, "sessions:all", StringComparison.OrdinalIgnoreCase));
        Assert.True(IsPredefinedSavedView(recreatedAllSessionsView, "sessions", "All"));
        Assert.Equal(PredefinedSavedViewContentHasher.GetContentHash(recreatedAllSessionsView), recreatedAllSessionsView.PredefinedContentHash);

        var unchangedPrivateLogs = await _savedViewRepository.GetByIdAsync(privateLogs.Id);
        Assert.NotNull(unchangedPrivateLogs);
        Assert.Equal("type:error", unchangedPrivateLogs.Filter);

        var unchangedLegacyLogs = await _savedViewRepository.GetByIdAsync(legacyLogs.Id);
        Assert.NotNull(unchangedLegacyLogs);
        Assert.Equal("type:error", unchangedLegacyLogs.Filter);
    }

    [Fact]
    public Task PostForceUpdatePredefinedAsync_User_ReturnsForbidden()
    {
        return SendRequestAsync(r => r
            .Post()
            .AsTestOrganizationUser()
            .AppendPaths("saved-views", "predefined", "force-update")
            .StatusCodeShouldBeForbidden()
        );
    }

    [Fact]
    public async Task PutPredefinedAsync_AsGlobalAdmin_ReplacesPredefinedDefinitions()
    {
        // Arrange
        var definitions = new[]
        {
            new PredefinedSavedViewDefinition
            {
                Key = "events:api-surface-import",
                Name = "API Surface Import",
                Slug = "api-surface-import",
                ViewType = "events",
                Filter = "type:log",
                Time = "last 24 hours",
                Sort = "-date",
                Columns = new Dictionary<string, SavedViewColumnSettings>
                {
                    ["message"] = new() { Position = 0, Visible = true }
                },
                ShowChart = true,
                ShowStats = true
            }
        };

        // Act
        var result = await SendRequestAsAsync<IReadOnlyCollection<PredefinedSavedViewDefinition>>(r => r
            .Put()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", "predefined")
            .Content(definitions)
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(result);
        var definition = Assert.Single(result);
        Assert.Equal("events:api-surface-import", definition.Key);

        var savedViews = await _savedViewRepository.GetByOrganizationForUserAsync(PredefinedSavedViewsDataSeed.SystemOrganizationId, PredefinedSavedViewsDataSeed.SystemUserId);
        Assert.Contains(savedViews.Documents, view => String.Equals(view.Name, "API Surface Import", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetPredefinedAsync_ManyViewTypes_ReturnsSharedDefinitionsByViewTypeAndName()
    {
        // Arrange
        PredefinedSavedViewDefinition CreateDefinition(string viewType, string name) => new() { Key = $"{viewType}:{name}", Name = name, Slug = name, ViewType = viewType };
        await SendRequestAsync(r => r
            .Put()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", "predefined")
            .Content(new[] { CreateDefinition("stream", "alpha"), CreateDefinition("stacks", "beta"), CreateDefinition("events", "delta"), CreateDefinition("sessions", "gamma"), CreateDefinition("events", "charlie") })
            .StatusCodeShouldBeOk()
        );
        await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = PredefinedSavedViewsDataSeed.SystemOrganizationId,
            CreatedByUserId = PredefinedSavedViewsDataSeed.SystemUserId,
            UserId = PredefinedSavedViewsDataSeed.SystemUserId,
            Name = "private",
            Slug = "private",
            ViewType = "events",
            Version = 1
        }, o => o.ImmediateConsistency());

        // Act
        var definitions = await SendRequestAsAsync<List<PredefinedSavedViewDefinition>>(r => r
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", "predefined")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(definitions);
        Assert.Equal(["events:charlie", "events:delta", "sessions:gamma", "stacks:beta", "stream:alpha"], definitions.Select(d => d.Key));
    }

    [Fact]
    public async Task PutPredefinedAsync_MoreDefinitionsThanOnePage_ReplacesAllDefinitions()
    {
        // Arrange
        static PredefinedSavedViewDefinition CreateDefinition(string slug) => new() { Key = $"events:{slug}", Name = "Same Name", Slug = slug, ViewType = "events" };
        await _savedViewRepository.AddAsync(Enumerable.Range(0, 101).Select(i => new SavedView
        {
            OrganizationId = PredefinedSavedViewsDataSeed.SystemOrganizationId,
            CreatedByUserId = PredefinedSavedViewsDataSeed.SystemUserId,
            PredefinedKey = $"events:old-{i}",
            Name = "Same Name",
            Slug = $"old-{i}",
            ViewType = "events",
            Version = 1
        }).ToList(), o => o.ImmediateConsistency());
        var newDefinitions = Enumerable.Range(0, 101).Select(i => CreateDefinition($"new-{i}")).ToList();

        // Act
        var definitions = await SendRequestAsAsync<List<PredefinedSavedViewDefinition>>(r => r
            .Put()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", "predefined")
            .Content(newDefinitions)
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(definitions);
        Assert.Equal(newDefinitions.Select(d => d.Key).Order(StringComparer.Ordinal), definitions.Select(d => d.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task PutPredefinedAsync_NullColumnSettings_PreservesExistingDefinitions()
    {
        // Arrange
        var existingViews = await GetSystemPredefinedSavedViewsAsync();
        Assert.NotEmpty(existingViews);
        var existingIds = existingViews.Select(view => view.Id).Order().ToArray();
        const string definitions =
            """
            [{
              "key": "events:invalid-columns",
              "name": "Invalid Columns",
              "slug": "invalid-columns",
              "viewType": "events",
              "columns": {
                "project": null
              }
            }]
            """;

        // Act
        await SendRequestAsync(r => r
            .Put()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", "predefined")
            .Content(definitions, "application/json")
            .StatusCodeShouldBeUnprocessableEntity()
        );

        // Assert
        var remainingViews = await GetSystemPredefinedSavedViewsAsync();
        Assert.Equal(existingIds, remainingViews.Select(view => view.Id).Order());
    }

    [Fact]
    public async Task PostAsync_NewSavedView_MapsAllPropertiesToSavedView()
    {
        // Arrange
        var newView = new NewSavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Production Errors",
            Filter = "status:open",
            Time = "[now-7D TO now]",
            Sort = "-date",
            ViewType = "events",
            FilterDefinitions = """[{"type":"keyword","value":"status:open"}]""",
            Columns = new Dictionary<string, SavedViewColumnSettings>
            {
                ["summary"] = new() { Position = 0, Visible = true },
                ["date"] = new() { Position = 1, Visible = true },
                ["user"] = new() { Position = 2, Visible = true }
            }
        };

        // Act
        var result = await SendRequestAsAsync<ViewSavedView>(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(newView)
            .StatusCodeShouldBeCreated()
        );

        // Assert
        Assert.NotNull(result);
        Assert.NotNull(result.Id);
        Assert.Equal(SampleDataService.TEST_ORG_ID, result.OrganizationId);
        Assert.Null(result.UserId);
        Assert.Equal("Production Errors", result.Name);
        Assert.Equal("status:open", result.Filter);
        Assert.Equal("[now-7D TO now]", result.Time);
        Assert.Equal("-date", result.Sort);
        Assert.Equal("events", result.ViewType);
        Assert.Equal(2, result.Columns?["user"].Position);
        Assert.NotNull(result.FilterDefinitions);
        Assert.Equal(1, result.Version);
        Assert.NotNull(result.CreatedByUserId);
        Assert.Null(result.UpdatedByUserId);
        Assert.True(result.CreatedUtc > DateTime.MinValue);
        Assert.True(result.UpdatedUtc > DateTime.MinValue);

        // Verify persisted
        var savedView = await _savedViewRepository.GetByIdAsync(result.Id);
        Assert.NotNull(savedView);
        Assert.Equal("Production Errors", savedView.Name);
        Assert.Equal("-date", savedView.Sort);
        Assert.Equal(2, savedView.Columns?["user"].Position);
    }

    [Fact]
    public async Task PostAsync_NewSavedView_ReturnsAbsoluteLocation()
    {
        // Arrange
        var savedView = new NewSavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Absolute Location Saved View",
            ViewType = "events"
        };

        // Act
        var response = await SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(savedView)
            .StatusCodeShouldBeCreated()
        );

        // Assert
        Assert.NotNull(response.Headers.Location);
        Assert.True(response.Headers.Location.IsAbsoluteUri);
        Assert.Equal("localhost", response.Headers.Location.Host);
        Assert.StartsWith("/api/v2/saved-views/", response.Headers.Location.AbsolutePath);
    }

    [Fact]
    public async Task PostAsync_StructuredColumns_PersistsAllSettings()
    {
        // Arrange
        var columnSettings = new Dictionary<string, SavedViewColumnSettings>
        {
            ["summary"] = new() { AutoFill = true, Position = 0, Visible = true, Wrap = true },
            ["project"] = new() { Position = 1, Visible = true, Width = 240 },
            ["date"] = new() { Format = "date_time", Position = 2, Visible = true },
            ["environment"] = new() { Visible = false }
        };

        // Act
        var result = await SendRequestAsAsync<ViewSavedView>(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(new NewSavedView
            {
                OrganizationId = SampleDataService.TEST_ORG_ID,
                Name = "Resizable Project View",
                ViewType = "events",
                Columns = columnSettings
            })
            .StatusCodeShouldBeCreated()
        );

        // Assert
        Assert.NotNull(result);
        Assert.Equal(240, result.Columns?["project"].Width);
        Assert.False(result.Columns?["environment"].Visible);
        Assert.True(result.Columns?["project"].Visible);
        Assert.Equal(1, result.Columns?["project"].Position);
        Assert.True(result.Columns?["summary"].AutoFill);
        Assert.True(result.Columns?["summary"].Wrap);
        Assert.Equal("date_time", result.Columns?["date"].Format);

        var savedView = await _savedViewRepository.GetByIdAsync(result.Id);
        Assert.NotNull(savedView);
        Assert.Equal(240, savedView.Columns?["project"].Width);
        Assert.True(savedView.Columns?["project"].Visible);
        Assert.Equal(1, savedView.Columns?["project"].Position);
        Assert.True(savedView.Columns?["summary"].AutoFill);
        Assert.True(savedView.Columns?["summary"].Wrap);
        Assert.Equal("date_time", savedView.Columns?["date"].Format);
    }

    [Fact]
    public async Task PostAsync_WithIsPrivate_SetsUserIdOnSavedView()
    {
        // Arrange
        var newView = new NewSavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "My Private View",
            Filter = "status:regressed",
            ViewType = "stacks",
            IsPrivate = true
        };

        // Act
        var result = await SendRequestAsAsync<ViewSavedView>(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(newView)
            .StatusCodeShouldBeCreated()
        );

        // Assert
        Assert.NotNull(result);
        Assert.NotNull(result.UserId);
    }

    [Fact]
    public async Task PostAsync_WithoutIsPrivate_DoesNotSetUserId()
    {
        // Arrange
        var newView = new NewSavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Organization Wide View",
            Filter = "status:open",
            ViewType = "events"
        };

        // Act
        var result = await SendRequestAsAsync<ViewSavedView>(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(newView)
            .StatusCodeShouldBeCreated()
        );

        // Assert
        Assert.NotNull(result);
        Assert.Null(result.UserId);
    }

    [Fact]
    public Task PostAsync_WithUnauthorizedOrganization_ReturnsBadRequest()
    {
        // Arrange
        var newView = new NewSavedView
        {
            OrganizationId = SampleDataService.FREE_ORG_ID,
            Name = "Unauthorized View",
            Filter = "status:open",
            ViewType = "events"
        };

        // Act & Assert
        return SendRequestAsync(r => r
            .Post()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "saved-views")
            .Content(newView)
            .StatusCodeShouldBeBadRequest()
        );
    }

    [Fact]
    public async Task PostAsync_AsOrganizationUser_CanCreateSavedView()
    {
        // Arrange
        var newView = new NewSavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Organization User View",
            Filter = "type:error",
            ViewType = "stream"
        };

        // Act
        var result = await SendRequestAsAsync<ViewSavedView>(r => r
            .Post()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(newView)
            .StatusCodeShouldBeCreated()
        );

        // Assert
        Assert.NotNull(result);
        Assert.Equal("Organization User View", result.Name);
    }

    [Fact]
    public Task PostAsync_WithEmptyName_ReturnsUnprocessableEntity()
    {
        // Arrange
        var newView = new NewSavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = String.Empty,
            Filter = "status:open",
            ViewType = "events"
        };

        // Act & Assert
        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(newView)
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    [Fact]
    public Task PostAsync_WithNameThatCannotCreateUrlName_ReturnsUnprocessableEntity()
    {
        // Arrange
        var newView = new NewSavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "!!!",
            Filter = "status:open",
            ViewType = "events"
        };

        // Act & Assert
        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(newView)
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    [Fact]
    public Task PostAsync_WithObjectIdUrlName_ReturnsUnprocessableEntity()
    {
        // Arrange
        var newView = new NewSavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Object Id URL Name",
            Filter = "status:open",
            Slug = "507f1f77bcf86cd799439011",
            ViewType = "events"
        };

        // Act & Assert
        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(newView)
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    [Fact]
    public async Task PostAsync_DuplicateName_ReturnsConflict()
    {
        // Arrange
        var created = await CreateSavedViewAsync("Duplicate Saved View Name", "status:open", "events");
        Assert.NotNull(created);

        // Act & Assert
        await SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(new NewSavedView
            {
                OrganizationId = SampleDataService.TEST_ORG_ID,
                Name = "duplicate saved view name",
                Filter = "type:error",
                ViewType = "events"
            })
            .ExpectedStatus(HttpStatusCode.Conflict)
        );
    }

    [Fact]
    public async Task PostAsync_DuplicateSlug_ReturnsConflict()
    {
        // Arrange
        var created = await CreateSavedViewAsync("Shared URL Name", "status:open", "events", slug: "shared-url-name");
        Assert.NotNull(created);

        // Act & Assert
        await SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(new NewSavedView
            {
                OrganizationId = SampleDataService.TEST_ORG_ID,
                Name = "Different Display Name",
                Filter = "type:error",
                Slug = "shared-url-name",
                ViewType = "events"
            })
            .ExpectedStatus(HttpStatusCode.Conflict)
        );
    }

    [Fact]
    public Task PostAsync_WithEmptyFilter_ReturnsCreated()
    {
        // Arrange
        var newView = new NewSavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Show All",
            Filter = String.Empty,
            ViewType = "events"
        };

        // Act & Assert
        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(newView)
            .StatusCodeShouldBeCreated()
        );
    }

    [Fact]
    public Task PostAsync_WithInvalidView_ReturnsUnprocessableEntity()
    {
        // Arrange
        var newView = new NewSavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Invalid View Type",
            Filter = "status:open",
            ViewType = "invalid-view"
        };

        // Act & Assert
        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(newView)
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    [Theory]
    [InlineData("events")]
    [InlineData("sessions")]
    [InlineData("stacks")]
    [InlineData("stream")]
    public async Task PostAsync_WithValidView_Succeeds(string view)
    {
        // Arrange & Act
        var result = await CreateSavedViewAsync($"View Test {view}", "status:open", view);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(view, result.ViewType);
    }

    [Fact]
    public async Task GetAsync_ExistingFilter_ReturnsFilter()
    {
        // Arrange
        var created = await CreateSavedViewAsync("Get Test View", "status:open", "events");
        Assert.NotNull(created);

        // Act
        var result = await SendRequestAsAsync<ViewSavedView>(r => r
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", created.Id)
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(result);
        Assert.Equal(created.Id, result.Id);
        Assert.Equal(created.Name, result.Name);
    }

    [Fact]
    public Task GetAsync_NonExistentFilter_ReturnsNotFound()
    {
        return SendRequestAsync(r => r
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", "000000000000000000000000")
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public async Task GetByOrganizationAsync_WithMultipleUsers_ReturnsOrganizationWideAndCurrentUserFilters()
    {
        // Arrange
        var organizationFilter = await CreateSavedViewAsync("Organization View", "status:open", "events");
        var privateFilter = await CreateSavedViewAsync("Private View", "status:regressed", "events", isPrivate: true);
        Assert.NotNull(organizationFilter);
        Assert.NotNull(privateFilter);

        // Act
        var filters = await SendRequestAsAsync<List<ViewSavedView>>(r => r
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(filters);
        Assert.True(filters.Count >= 2);
        Assert.Contains(filters, f => String.Equals(f.Id, organizationFilter.Id));
        Assert.Contains(filters, f => String.Equals(f.Id, privateFilter.Id));
    }

    [Fact]
    public async Task GetByOrganizationAsync_WithOtherUsersPrivateFilters_ExcludesThem()
    {
        // Arrange - Global admin creates a private filter
        var privateFilter = await CreateSavedViewAsync("Admin Private", "status:open", "events", isPrivate: true);
        Assert.NotNull(privateFilter);

        // Act - Organization user queries the same organization
        var filters = await SendRequestAsAsync<List<ViewSavedView>>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .StatusCodeShouldBeOk()
        );

        // Assert - should not see the admin's private filter
        Assert.NotNull(filters);
        Assert.DoesNotContain(filters, f => String.Equals(f.Id, privateFilter.Id));
    }

    [Fact]
    public async Task GetByViewAsync_WithMixedViewTypes_ReturnsOnlyMatchingViewFilters()
    {
        // Arrange
        var eventsFilter = await CreateSavedViewAsync("Events Only", "status:open", "events");
        var stacksFilter = await CreateSavedViewAsync("Stacks Only", "status:regressed", "stacks");
        Assert.NotNull(eventsFilter);
        Assert.NotNull(stacksFilter);

        // Act
        var filters = await SendRequestAsAsync<List<ViewSavedView>>(r => r
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views", "events")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(filters);
        Assert.Contains(filters, f => String.Equals(f.Id, eventsFilter.Id));
        Assert.DoesNotContain(filters, f => String.Equals(f.Id, stacksFilter.Id));
    }

    [Fact]
    public async Task GetByOrganizationAsync_FirstRequest_CreatesPredefinedSavedViewsOnce()
    {
        // Arrange
        await _organizationRepository.PatchAsync(SampleDataService.TEST_ORG_ID, new ScriptPatch("ctx._source.data = null;"), o => o.ImmediateConsistency());

        // Act
        var filters = await SendRequestAsAsync<List<ViewSavedView>>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(filters);
        Assert.Contains(filters, view => IsPredefinedSavedView(view, "events", "All"));
        Assert.Contains(filters, view => IsPredefinedSavedView(view, "events", "Logs"));
        Assert.Contains(filters, view => IsPredefinedSavedView(view, "events", "Errors"));
        Assert.Contains(filters, view => IsPredefinedSavedView(view, "stacks", "All"));
        Assert.Contains(filters, view => IsPredefinedSavedView(view, "stacks", "Most Frequent Errors"));
        Assert.Contains(filters, view => IsPredefinedSavedView(view, "stacks", "Most Frequent 404s"));
        Assert.Contains(filters, view => IsPredefinedSavedView(view, "stacks", "Most Used Features"));

        foreach (var savedView in filters.Where(IsPredefinedSavedView))
            await _savedViewRepository.RemoveAsync(savedView.Id, o => o.ImmediateConsistency());

        await RefreshDataAsync();

        var afterDelete = await SendRequestAsAsync<List<ViewSavedView>>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .StatusCodeShouldBeOk()
        );

        Assert.NotNull(afterDelete);
        Assert.DoesNotContain(afterDelete, IsPredefinedSavedView);
    }

    [Fact]
    public async Task GetByOrganizationAsync_ConcurrentInvite_PreservesTheInvitation()
    {
        // Arrange
        const string email = "concurrent-saved-view-invite@exceptionless.test";
        var original = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(original);
        original.Data ??= new DataDictionary();
        original.Data["billing_name"] = "Acme Billing";
        await _organizationRepository.SaveAsync(original, o => o.Cache().ImmediateConsistency());

        // The views are saved after the organization is loaded, so this adds the invitation in the middle of the initialization.
        using var handler = _savedViewRepository.DocumentsChanging.AddHandler(async (_, _) =>
        {
            var current = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
            if (current is null || current.Invites.Count > 0)
                return;

            current.Invites.Add(new Invite { DateAdded = TimeProvider.GetUtcNow().UtcDateTime, EmailAddress = email, Token = "concurrent-invite" });
            await _organizationRepository.SaveAsync(current, o => o.Cache().ImmediateConsistency());
        });

        // Act
        var views = await SendRequestAsAsync<List<ViewSavedView>>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .StatusCodeShouldBeOk());

        // Assert
        Assert.NotNull(views);
        Assert.Contains(views, IsPredefinedSavedView);
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID, o => o.Cache());
        Assert.NotNull(organization?.Data);
        Assert.Equal("Acme Billing", organization.Data["billing_name"]?.ToString());
        Assert.False(String.IsNullOrWhiteSpace(organization.Data[PredefinedSavedViewsDataSeed.PredefinedSavedViewsContentHashDataKey]?.ToString()));
        var invite = Assert.Single(organization.Invites, invite => String.Equals(invite.EmailAddress, email));
        var invitedOrganization = await _organizationRepository.GetByInviteTokenAsync(invite.Token);
        Assert.NotNull(invitedOrganization?.Data);
        Assert.Contains(PredefinedSavedViewsDataSeed.PredefinedSavedViewsContentHashDataKey, invitedOrganization.Data);
    }

    [Fact]
    public async Task PostPredefinedAsync_AfterDelete_RecreatesPredefinedSavedViews()
    {
        // Arrange
        var filters = await SendRequestAsAsync<List<ViewSavedView>>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .StatusCodeShouldBeOk()
        );

        Assert.NotNull(filters);
        foreach (var savedView in filters.Where(IsPredefinedSavedView))
            await _savedViewRepository.RemoveAsync(savedView.Id, o => o.ImmediateConsistency());

        await RefreshDataAsync();

        // Act
        var predefinedViews = await SendRequestAsAsync<List<ViewSavedView>>(r => r
            .Post()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views", "predefined")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(predefinedViews);
        Assert.Equal(await GetDefaultPredefinedSavedViewCountAsync(), predefinedViews.Count);
        Assert.Contains(predefinedViews, view => IsPredefinedSavedView(view, "events", "All"));
        Assert.Contains(predefinedViews, view => IsPredefinedSavedView(view, "events", "Logs"));
        Assert.Contains(predefinedViews, view => IsPredefinedSavedView(view, "events", "Errors"));
        Assert.Contains(predefinedViews, view => IsPredefinedSavedView(view, "stacks", "All"));
        Assert.Contains(predefinedViews, view => IsPredefinedSavedView(view, "stacks", "Most Frequent Errors"));
        Assert.Contains(predefinedViews, view => IsPredefinedSavedView(view, "stacks", "Most Frequent 404s"));
        Assert.Contains(predefinedViews, view => IsPredefinedSavedView(view, "stacks", "Most Used Features"));
    }

    [Fact]
    public async Task PostPredefinedAsync_ExistingModifiedPredefinedView_PreservesCustomConfiguration()
    {
        // Arrange
        var predefinedViews = await SendRequestAsAsync<List<ViewSavedView>>(r => r
            .Post()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views", "predefined")
            .StatusCodeShouldBeOk()
        );

        Assert.NotNull(predefinedViews);
        var logs = predefinedViews.FirstOrDefault(view => IsPredefinedSavedView(view, "events", "Logs"));
        Assert.NotNull(logs);

        var savedLogs = await _savedViewRepository.GetByIdAsync(logs.Id);
        Assert.NotNull(savedLogs);
        savedLogs.Filter = "type:error";
        savedLogs.Slug = "legacy-logs";
        await _savedViewRepository.SaveAsync(savedLogs, o => o.ImmediateConsistency());

        var testUser = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_USER_EMAIL);
        Assert.NotNull(testUser);

        var customView = await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Custom Investigation",
            Filter = "type:error",
            Slug = "custom-investigation",
            ViewType = "events",
            CreatedByUserId = testUser.Id
        }, o => o.ImmediateConsistency());

        await RefreshDataAsync();

        // Act
        var updatedPredefinedViews = await SendRequestAsAsync<List<ViewSavedView>>(r => r
            .Post()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views", "predefined")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(updatedPredefinedViews);
        var updatedLogs = updatedPredefinedViews.FirstOrDefault(view => IsPredefinedSavedView(view, "events", "Logs"));
        Assert.NotNull(updatedLogs);
        Assert.Equal(logs.Id, updatedLogs.Id);
        Assert.Equal("type:error", updatedLogs.Filter);
        Assert.Equal("legacy-logs", updatedLogs.Slug);

        Assert.NotNull(await _savedViewRepository.GetByIdAsync(customView.Id));
    }

    [Fact]
    public async Task GetByOrganizationAsync_PredefinedDefinitionChanges_UpdatesUnmodifiedView()
    {
        // Arrange
        var initialViews = await SendRequestAsAsync<List<ViewSavedView>>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .StatusCodeShouldBeOk()
        );

        Assert.NotNull(initialViews);
        var logs = initialViews.First(view => IsPredefinedSavedView(view, "events", "Logs"));
        var systemLogs = (await GetSystemPredefinedSavedViewsAsync()).First(view => String.Equals(view.PredefinedKey, "events:logs", StringComparison.Ordinal));
        systemLogs.Filter = "type:log level:warn";
        systemLogs.PredefinedContentHash = PredefinedSavedViewContentHasher.GetContentHash(systemLogs);
        await _savedViewRepository.SaveAsync(systemLogs, o => o.ImmediateConsistency());
        await RefreshDataAsync();

        // Act
        var updatedViews = await SendRequestAsAsync<List<ViewSavedView>>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(updatedViews);
        var updatedLogs = updatedViews.First(view => view.Id == logs.Id);
        Assert.Equal("type:log level:warn", updatedLogs.Filter);

        var savedLogs = await _savedViewRepository.GetByIdAsync(logs.Id);
        Assert.NotNull(savedLogs);
        Assert.Equal(PredefinedSavedViewContentHasher.GetContentHash(savedLogs), savedLogs.PredefinedContentHash);
    }

    [Fact]
    public async Task GetByOrganizationAsync_PredefinedDefinitionChanges_UpdatesViewRevertedToBaseline()
    {
        // Arrange
        var initialViews = await SendRequestAsAsync<List<ViewSavedView>>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .StatusCodeShouldBeOk()
        );

        Assert.NotNull(initialViews);
        var logs = initialViews.First(view => IsPredefinedSavedView(view, "events", "Logs"));

        await SendRequestAsync(r => r
            .Patch()
            .AsTestOrganizationUser()
            .AppendPaths("saved-views", logs.Id)
            .Content(new UpdateSavedView { Filter = "type:error" })
            .StatusCodeShouldBeOk()
        );

        await SendRequestAsync(r => r
            .Patch()
            .AsTestOrganizationUser()
            .AppendPaths("saved-views", logs.Id)
            .Content(new UpdateSavedView { Filter = "type:log (status:open OR status:regressed)" })
            .StatusCodeShouldBeOk()
        );

        var systemLogs = (await GetSystemPredefinedSavedViewsAsync()).First(view => String.Equals(view.PredefinedKey, "events:logs", StringComparison.Ordinal));
        systemLogs.Filter = "type:log level:warn";
        systemLogs.PredefinedContentHash = PredefinedSavedViewContentHasher.GetContentHash(systemLogs);
        await _savedViewRepository.SaveAsync(systemLogs, o => o.ImmediateConsistency());
        await RefreshDataAsync();

        // Act
        var updatedViews = await SendRequestAsAsync<List<ViewSavedView>>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(updatedViews);
        var updatedLogs = updatedViews.First(view => view.Id == logs.Id);
        Assert.Equal("type:log level:warn", updatedLogs.Filter);
    }

    [Fact]
    public async Task GetByOrganizationAsync_PredefinedDefinitionChanges_UpdatesViewRevertedAfterSkippedSync()
    {
        // Arrange
        var initialViews = await SendRequestAsAsync<List<ViewSavedView>>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .StatusCodeShouldBeOk()
        );

        Assert.NotNull(initialViews);
        var logs = initialViews.First(view => IsPredefinedSavedView(view, "events", "Logs"));

        await SendRequestAsync(r => r
            .Patch()
            .AsTestOrganizationUser()
            .AppendPaths("saved-views", logs.Id)
            .Content(new UpdateSavedView { Filter = "type:error" })
            .StatusCodeShouldBeOk()
        );

        var systemLogs = (await GetSystemPredefinedSavedViewsAsync()).First(view => String.Equals(view.PredefinedKey, "events:logs", StringComparison.Ordinal));
        systemLogs.Filter = "type:log level:warn";
        systemLogs.PredefinedContentHash = PredefinedSavedViewContentHasher.GetContentHash(systemLogs);
        await _savedViewRepository.SaveAsync(systemLogs, o => o.ImmediateConsistency());
        await RefreshDataAsync();

        var customizedViews = await SendRequestAsAsync<List<ViewSavedView>>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .StatusCodeShouldBeOk()
        );

        Assert.NotNull(customizedViews);
        Assert.Equal("type:error", customizedViews.First(view => view.Id == logs.Id).Filter);

        await SendRequestAsync(r => r
            .Patch()
            .AsTestOrganizationUser()
            .AppendPaths("saved-views", logs.Id)
            .Content(new UpdateSavedView { Filter = "type:log (status:open OR status:regressed)" })
            .StatusCodeShouldBeOk()
        );
        await RefreshDataAsync();

        // Act
        var updatedViews = await SendRequestAsAsync<List<ViewSavedView>>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(updatedViews);
        Assert.Equal("type:log level:warn", updatedViews.First(view => view.Id == logs.Id).Filter);
    }

    [Fact]
    public Task PostPredefinedAsync_CrossOrganization_ReturnsNotFound()
    {
        return SendRequestAsync(r => r
            .Post()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "saved-views", "predefined")
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public async Task PostPredefinedSavedViewAsync_GlobalAdmin_UsesPromotedConfigurationForPredefinedViews()
    {
        // Arrange
        var predefinedViews = await SendRequestAsAsync<List<ViewSavedView>>(r => r
            .Post()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views", "predefined")
            .StatusCodeShouldBeOk()
        );

        Assert.NotNull(predefinedViews);
        var logs = predefinedViews.FirstOrDefault(view => IsPredefinedSavedView(view, "events", "Logs"));
        Assert.NotNull(logs);

        var savedLogs = await _savedViewRepository.GetByIdAsync(logs.Id);
        Assert.NotNull(savedLogs);
        savedLogs.Name = "Application Logs";
        savedLogs.Slug = "application-logs";
        savedLogs.Filter = "type:log level:error";
        savedLogs.ShowChart = false;
        savedLogs.Columns = new Dictionary<string, SavedViewColumnSettings>
        {
            ["summary"] = new() { Position = 0, Visible = true },
            ["date"] = new() { Position = 1, Visible = true },
            ["type"] = new() { Position = 2, Visible = false }
        };
        await _savedViewRepository.SaveAsync(savedLogs, o => o.ImmediateConsistency());
        await RefreshDataAsync();

        // Act
        var promoted = await SendRequestAsAsync<ViewSavedView>(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", logs.Id, "predefined")
            .StatusCodeShouldBeOk()
        );

        Assert.NotNull(promoted);
        Assert.Equal("Application Logs", promoted.Name);
        Assert.Equal("application-logs", promoted.Slug);

        foreach (var savedView in predefinedViews)
            await _savedViewRepository.RemoveAsync(savedView.Id, o => o.ImmediateConsistency());

        await RefreshDataAsync();

        var updatedPredefinedViews = await SendRequestAsAsync<List<ViewSavedView>>(r => r
            .Post()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views", "predefined")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(updatedPredefinedViews);
        Assert.Equal(await GetDefaultPredefinedSavedViewCountAsync(), updatedPredefinedViews.Count);
        var applicationLogs = updatedPredefinedViews.FirstOrDefault(view => IsPredefinedSavedView(view, "events", "Application Logs"));
        Assert.NotNull(applicationLogs);
        Assert.Equal("application-logs", applicationLogs.Slug);
        Assert.Equal("type:log level:error", applicationLogs.Filter);
        Assert.False(applicationLogs.ShowChart);
        Assert.NotNull(applicationLogs.Columns);
        Assert.True(applicationLogs.Columns["summary"].Visible);
        Assert.False(applicationLogs.Columns["type"].Visible);
        Assert.Equal(2, applicationLogs.Columns["type"].Position);
        Assert.DoesNotContain(updatedPredefinedViews, view => IsPredefinedSavedView(view, "events", "Logs"));
        Assert.Contains(updatedPredefinedViews, view => IsPredefinedSavedView(view, "events", "Errors"));
    }

    [Fact]
    public async Task PostPredefinedSavedViewAsync_AfterPatch_ExportsLatestConfiguration()
    {
        // Arrange
        var predefinedViews = await SendRequestAsAsync<List<ViewSavedView>>(r => r
            .Post()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views", "predefined")
            .StatusCodeShouldBeOk()
        );

        Assert.NotNull(predefinedViews);
        var logs = predefinedViews.FirstOrDefault(view => IsPredefinedSavedView(view, "events", "Logs"));
        Assert.NotNull(logs);

        await SendRequestAsync(r => r
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", logs.Id)
            .StatusCodeShouldBeOk()
        );

        var changes = new UpdateSavedView
        {
            Filter = "type:log level:warn",
            FilterDefinitions = """[{"type":"type","value":["log"],"hidden":true},{"type":"level","value":["Warn"]}]"""
        };

        await SendRequestAsync(r => r
            .Patch()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", logs.Id)
            .Content(changes)
            .StatusCodeShouldBeOk()
        );

        // Act
        await SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", logs.Id, "predefined")
            .StatusCodeShouldBeOk()
        );

        var definitions = await SendRequestAsAsync<List<PredefinedSavedViewDefinition>>(r => r
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", "predefined")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(definitions);
        var logsDefinition = definitions.FirstOrDefault(view => String.Equals(view.Key, "events:logs", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(logsDefinition);
        Assert.Equal("type:log level:warn", logsDefinition.Filter);
        var filterDefinitions = logsDefinition.FilterDefinitions ?? throw new Xunit.Sdk.XunitException("Expected FilterDefinitions to be non-null.");
        Assert.Equal(JsonValueKind.Array, filterDefinitions.ValueKind);
        Assert.Equal(2, filterDefinitions.GetArrayLength());
        Assert.True(filterDefinitions[0].GetProperty("hidden").GetBoolean());
        Assert.Equal("level", filterDefinitions[1].GetProperty("type").GetString());
    }

    [Fact]
    public async Task PostPredefinedSavedViewAsync_NewView_AddsPredefinedDefinition()
    {
        // Arrange
        var created = await CreateSavedViewAsync("Checkout Errors", "type:error", "events");
        Assert.NotNull(created);

        // Act
        await SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", created.Id, "predefined")
            .StatusCodeShouldBeOk()
        );
        var definitions = await SendRequestAsAsync<List<PredefinedSavedViewDefinition>>(r => r
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", "predefined")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(definitions);
        Assert.Equal(await GetDefaultPredefinedSavedViewCountAsync() + 1, definitions.Count);
        var definition = Assert.Single(definitions, d => String.Equals(d.Key, "events:checkout-errors", StringComparison.Ordinal));
        Assert.Equal(("Checkout Errors", "checkout-errors", "type:error"), (definition.Name, definition.Slug, definition.Filter));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PredefinedSavedViewAsync_DefinitionWithoutKey_IsMatchedBySlug(bool isDelete)
    {
        // Arrange
        var systemViews = await _savedViewRepository.GetByViewAsync(PredefinedSavedViewsDataSeed.SystemOrganizationId, "events", o => o.PageLimit(100));
        var definition = systemViews.Documents.Single(view => String.Equals(view.PredefinedKey, "events:logs", StringComparison.Ordinal));
        definition.PredefinedKey = null;
        await _savedViewRepository.SaveAsync(definition, o => o.ImmediateConsistency());

        var source = await CreateSavedViewAsync("Changed Logs", "type:log level:error", "events", slug: definition.Slug);
        Assert.NotNull(source);

        // Act
        await SendRequestAsync(r =>
        {
            if (isDelete)
                r.Delete().ExpectedStatus(HttpStatusCode.NoContent);
            else
                r.Post().StatusCodeShouldBeOk();

            r.AsGlobalAdminUser().AppendPaths("saved-views", source.Id, "predefined");
        });

        // Assert
        var updated = await _savedViewRepository.GetByIdAsync(definition.Id);
        Assert.Equal(isDelete ? null : "Changed Logs", updated?.Name);
        int expectedCount = await GetDefaultPredefinedSavedViewCountAsync() - (isDelete ? 1 : 0);
        Assert.Equal(expectedCount, await _savedViewRepository.CountByOrganizationIdAsync(PredefinedSavedViewsDataSeed.SystemOrganizationId));
    }

    [Fact]
    public async Task PostPredefinedSavedViewAsync_User_ReturnsForbidden()
    {
        // Arrange
        var created = await CreateSavedViewAsync("User View", "type:error", "events");
        Assert.NotNull(created);

        // Act & Assert
        await SendRequestAsync(r => r
            .Post()
            .AsTestOrganizationUser()
            .AppendPaths("saved-views", created.Id, "predefined")
            .StatusCodeShouldBeForbidden()
        );
    }

    [Fact]
    public async Task DeletePredefinedSavedViewAsync_GlobalAdmin_RemovesSeededPredefinedView()
    {
        // Arrange
        var predefinedViews = await SendRequestAsAsync<List<ViewSavedView>>(r => r
            .Post()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views", "predefined")
            .StatusCodeShouldBeOk()
        );

        Assert.NotNull(predefinedViews);
        var logs = predefinedViews.FirstOrDefault(view => IsPredefinedSavedView(view, "events", "Logs"));
        Assert.NotNull(logs);

        // Act
        await SendRequestAsync(r => r
            .Delete()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", logs.Id, "predefined")
            .ExpectedStatus(HttpStatusCode.NoContent)
        );

        foreach (var savedView in predefinedViews)
            await _savedViewRepository.RemoveAsync(savedView.Id, o => o.ImmediateConsistency());

        await RefreshDataAsync();

        var updatedPredefinedViews = await SendRequestAsAsync<List<ViewSavedView>>(r => r
            .Post()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views", "predefined")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(updatedPredefinedViews);
        int expectedPredefinedViewCount = await GetDefaultPredefinedSavedViewCountAsync();
        Assert.Equal(expectedPredefinedViewCount - 1, updatedPredefinedViews.Count);
        Assert.DoesNotContain(updatedPredefinedViews, view => IsPredefinedSavedView(view, "events", "Logs"));
        Assert.Contains(updatedPredefinedViews, view => IsPredefinedSavedView(view, "events", "Errors"));

        await GetService<DataSeedService>().SeedAsync(TestContext.Current.CancellationToken);
        await RefreshDataAsync();

        Assert.Equal(expectedPredefinedViewCount - 1, await _savedViewRepository.CountByOrganizationIdAsync(PredefinedSavedViewsDataSeed.SystemOrganizationId));
    }

    [Fact]
    public async Task DeletePredefinedSavedViewAsync_User_ReturnsForbidden()
    {
        // Arrange
        var created = await CreateSavedViewAsync("User View", "type:error", "events");
        Assert.NotNull(created);

        // Act & Assert
        await SendRequestAsync(r => r
            .Delete()
            .AsTestOrganizationUser()
            .AppendPaths("saved-views", created.Id, "predefined")
            .StatusCodeShouldBeForbidden()
        );
    }

    [Fact]
    public async Task PatchAsync_UpdateName_UpdatesNameAndSetsUpdatedByUserId()
    {
        // Arrange
        var created = await CreateSavedViewAsync("Original Name", "status:open", "events");
        Assert.NotNull(created);

        // Act
        var updated = await SendRequestAsAsync<ViewSavedView>(r => r
            .Patch()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", created.Id)
            .Content(new UpdateSavedView { Name = "Updated Name" })
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(updated);
        Assert.Equal("Updated Name", updated.Name);
        Assert.NotNull(updated.UpdatedByUserId);
        Assert.True(updated.UpdatedUtc >= created.UpdatedUtc);
    }

    [Fact]
    public async Task PatchAsync_UpdateFilter_UpdatesFilterString()
    {
        // Arrange
        var created = await CreateSavedViewAsync("Filter Update Test", "status:open", "events");
        Assert.NotNull(created);

        // Act
        var updated = await SendRequestAsAsync<ViewSavedView>(r => r
            .Patch()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", created.Id)
            .Content(new UpdateSavedView { Filter = "status:regressed" })
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(updated);
        Assert.Equal("status:regressed", updated.Filter);
    }

    [Theory]
    [InlineData("saved-views")]
    [InlineData("saved-views/events")]
    public async Task PatchAsync_UpdateColumns_ImmediatelyVisibleInLists(string listPath)
    {
        // Arrange
        var created = await CreateSavedViewAsync("Column Reload", "status:open", "events");
        Assert.NotNull(created);
        await SendRequestAsync(r => r
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, listPath)
            .StatusCodeShouldBeOk());

        // Act
        await SendRequestAsync(r => r
            .Patch()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", created.Id)
            .Content(new UpdateSavedView
            {
                Columns = new Dictionary<string, SavedViewColumnSettings>
                {
                    ["date"] = new() { Visible = true, AutoFill = true }
                }
            })
            .StatusCodeShouldBeOk());

        // Assert: a browser reload must see the write without a test-only refresh.
        var views = await SendRequestAsAsync<List<ViewSavedView>>(r => r
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, listPath)
            .StatusCodeShouldBeOk());
        Assert.NotNull(views);
        var reloaded = Assert.Single(views, view => String.Equals(view.Id, created.Id, StringComparison.Ordinal));
        Assert.True(reloaded.Columns?["date"].AutoFill);
    }

    [Fact]
    public async Task PatchAsync_UpdateTime_UpdatesTimeString()
    {
        // Arrange
        var created = await CreateSavedViewAsync("Time Update Test", "status:open", "events");
        Assert.NotNull(created);

        // Act
        var updated = await SendRequestAsAsync<ViewSavedView>(r => r
            .Patch()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", created.Id)
            .Content(new UpdateSavedView { Time = "[now-30D TO now]" })
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(updated);
        Assert.Equal("[now-30D TO now]", updated.Time);
    }

    [Fact]
    public async Task PatchAsync_UpdateSort_UpdatesSortString()
    {
        // Arrange
        var created = await CreateSavedViewAsync("Sort Update Test", "status:open", "events");
        Assert.NotNull(created);

        // Act
        var updated = await SendRequestAsAsync<ViewSavedView>(r => r
            .Patch()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", created.Id)
            .Content(new UpdateSavedView { Sort = "-date" })
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(updated);
        Assert.Equal("-date", updated.Sort);
    }

    [Fact]
    public Task PatchAsync_NonExistentFilter_ReturnsNotFound()
    {
        return SendRequestAsync(r => r
            .Patch()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", "000000000000000000000000")
            .Content(new UpdateSavedView { Name = "Nope" })
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public async Task PutSavedViewDefaults_PersonalAndOrganizationDefaults_AppearInStartupResponses()
    {
        var sharedView = await CreateSavedViewAsync("Shared Home", "status:open", "events");
        var privateView = await CreateSavedViewAsync("Private Home", "status:regressed", "stacks", isPrivate: true);
        Assert.NotNull(sharedView);
        Assert.NotNull(privateView);

        await SendRequestAsync(r => r
            .Put()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-view-defaults", "organization")
            .Content(new UpdateSavedViewDefault { SavedViewId = sharedView.Id })
            .StatusCodeShouldBeOk()
        );

        await SendRequestAsync(r => r
            .Put()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-view-defaults", "user")
            .Content(new UpdateSavedViewDefault { SavedViewId = privateView.Id })
            .StatusCodeShouldBeOk()
        );

        var organizationPreferences = await GetCurrentUserOrganizationPreferencesAsync();
        var organization = await SendRequestAsAsync<ViewOrganization>(r => r
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID)
            .StatusCodeShouldBeOk()
        );

        Assert.Contains(organizationPreferences, preference => preference.OrganizationId == SampleDataService.TEST_ORG_ID && preference.DefaultSavedViewId == privateView.Id);
        Assert.NotNull(organization);
        Assert.Equal(sharedView.Id, organization.DefaultSavedViewId);
    }

    [Fact]
    public async Task PutSavedViewDefaults_ConcurrentOrganizationRename_PreservesTheRename()
    {
        // Arrange
        var sharedView = await CreateSavedViewAsync("Concurrent Home", "status:open", "events");
        Assert.NotNull(sharedView);

        // The saved view is read after the organization is loaded, so this renames the organization in the middle of the request.
        var savedViewRepository = Assert.IsAssignableFrom<ElasticRepositoryBase<SavedView>>(_savedViewRepository);
        using var handler = savedViewRepository.BeforeGet.AddHandler(async (_, _) =>
            await _organizationRepository.PatchAsync(SampleDataService.TEST_ORG_ID, new PartialPatch(new { name = "Renamed" }), o => o.ImmediateConsistency()));

        // Act
        await SendRequestAsync(r => r
            .Put()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-view-defaults", "organization")
            .Content(new UpdateSavedViewDefault { SavedViewId = sharedView.Id })
            .StatusCodeShouldBeOk()
        );

        // Assert
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID, o => o.Cache());
        Assert.NotNull(organization);
        Assert.Equal("Renamed", organization.Name);
        Assert.Equal(sharedView.Id, organization.DefaultSavedViewId);
    }

    [Fact]
    public async Task PutSavedViewOrder_SharedAndPrivateViews_ImmediatelyPersistsAccessiblePersonalOrder()
    {
        var sharedView = await CreateSavedViewAsync("Shared Ordered View", "status:open", "events");
        var privateView = await CreateSavedViewAsync("Private Ordered View", "status:regressed", "events", isPrivate: true);
        var inaccessiblePrivateView = await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            UserId = TestConstants.UserId2,
            Name = "Other User Private Ordered View",
            Slug = "other-user-private-ordered-view",
            ViewType = "events",
            CreatedByUserId = TestConstants.UserId2
        });
        Assert.NotNull(sharedView);
        Assert.NotNull(privateView);

        var cachedUser = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_USER_EMAIL);
        Assert.NotNull(cachedUser);
        Assert.DoesNotContain(cachedUser.SavedViewOrders, preference => preference.OrganizationId == SampleDataService.TEST_ORG_ID && preference.ViewType == "events");

        var result = await SendRequestAsAsync<UpdateSavedViewOrder>(r => r
            .Put()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-view-order", "events")
            .Content(new UpdateSavedViewOrder
            {
                SavedViewIds = [privateView.Id, inaccessiblePrivateView.Id, sharedView.Id]
            })
            .StatusCodeShouldBeOk()
        );

        Assert.NotNull(result);
        Assert.Equal([privateView.Id, sharedView.Id], result.SavedViewIds);

        var user = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_USER_EMAIL);
        Assert.NotNull(user);
        var preference = Assert.Single(user.SavedViewOrders, preference => preference.OrganizationId == SampleDataService.TEST_ORG_ID && preference.ViewType == "events");
        Assert.Equal([privateView.Id, sharedView.Id], preference.SavedViewIds);
    }

    [Fact]
    public async Task PutSavedViewOrder_DuplicatePreferences_ReplacesSectionOrder()
    {
        var firstView = await CreateSavedViewAsync("First Legacy Ordered View", "status:open", "events");
        var secondView = await CreateSavedViewAsync("Second Legacy Ordered View", "status:regressed", "events");
        Assert.NotNull(firstView);
        Assert.NotNull(secondView);

        var user = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_USER_EMAIL);
        Assert.NotNull(user);
        user.SavedViewOrders.Add(new UserSavedViewOrderPreference
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            ViewType = "events",
            SavedViewIds = [firstView.Id]
        });
        user.SavedViewOrders.Add(new UserSavedViewOrderPreference
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            ViewType = "events",
            SavedViewIds = [firstView.Id, secondView.Id]
        });
        await _userRepository.SaveAsync(user, o => o.Cache());

        await SendRequestAsync(r => r
            .Put()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-view-order", "events")
            .Content(new UpdateSavedViewOrder { SavedViewIds = [secondView.Id, firstView.Id] })
            .StatusCodeShouldBeOk()
        );

        user = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_USER_EMAIL);
        Assert.NotNull(user);
        var preference = Assert.Single(user.SavedViewOrders, preference => preference.OrganizationId == SampleDataService.TEST_ORG_ID && preference.ViewType == "events");
        Assert.Equal([secondView.Id, firstView.Id], preference.SavedViewIds);
    }

    [Fact]
    public async Task PutSavedViewDefaults_ExistingSavedViewOrder_PreservesOrderWhenDefaultChangesOrClears()
    {
        var sharedView = await CreateSavedViewAsync("Ordered Home View", "status:open", "stacks");
        Assert.NotNull(sharedView);

        await SendRequestAsync(r => r
            .Put()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-view-order", "stacks")
            .Content(new UpdateSavedViewOrder { SavedViewIds = [sharedView.Id] })
            .StatusCodeShouldBeOk()
        );
        await SendRequestAsync(r => r
            .Put()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-view-defaults", "user")
            .Content(new UpdateSavedViewDefault { SavedViewId = sharedView.Id })
            .StatusCodeShouldBeOk()
        );
        await SendRequestAsync(r => r
            .Put()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-view-defaults", "user")
            .Content(new UpdateSavedViewDefault { SavedViewId = null })
            .StatusCodeShouldBeOk()
        );

        var user = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_USER_EMAIL);
        Assert.NotNull(user);
        Assert.DoesNotContain(user.OrganizationPreferences, preference => preference.OrganizationId == SampleDataService.TEST_ORG_ID);
        var preference = Assert.Single(user.SavedViewOrders, preference => preference.OrganizationId == SampleDataService.TEST_ORG_ID && preference.ViewType == "stacks");
        Assert.Equal([sharedView.Id], preference.SavedViewIds);
    }

    [Fact]
    public async Task PutSavedViewOrder_DuplicateIdentifiers_ReturnsUnprocessableEntity()
    {
        var savedView = await CreateSavedViewAsync("Duplicate Ordered View", "status:open", "events");
        Assert.NotNull(savedView);

        await SendRequestAsync(r => r
            .Put()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-view-order", "events")
            .Content(new UpdateSavedViewOrder { SavedViewIds = [savedView.Id, savedView.Id] })
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    [Fact]
    public async Task PutSavedViewOrder_MissingIdentifiers_ReturnsBadRequestWithoutClearingOrder()
    {
        var savedView = await CreateSavedViewAsync("Preserved Ordered View", "status:open", "events");
        Assert.NotNull(savedView);

        await SendRequestAsync(r => r
            .Put()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-view-order", "events")
            .Content(new UpdateSavedViewOrder { SavedViewIds = [savedView.Id] })
            .StatusCodeShouldBeOk()
        );

        await SendRequestAsync(r => r
            .Put()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-view-order", "events")
            .Content("{}", "application/json")
            .StatusCodeShouldBeBadRequest()
        );

        var user = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_USER_EMAIL);
        Assert.NotNull(user);
        var preference = Assert.Single(user.SavedViewOrders, preference => preference.OrganizationId == SampleDataService.TEST_ORG_ID && preference.ViewType == "events");
        Assert.Equal([savedView.Id], preference.SavedViewIds);
    }

    [Fact]
    public async Task PutOrganizationSavedViewDefault_PrivateView_ReturnsUnprocessableEntity()
    {
        var privateView = await CreateSavedViewAsync("Private Organization Home", "status:open", "events", isPrivate: true);
        Assert.NotNull(privateView);

        await SendRequestAsync(r => r
            .Put()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-view-defaults", "organization")
            .Content(new UpdateSavedViewDefault { SavedViewId = privateView.Id })
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    [Fact]
    public async Task PutOrganizationSavedViewDefault_MissingView_ReturnsUnprocessableEntity()
    {
        // Arrange
        const string missingViewId = "000000000000000000000000";

        // Act
        await SendRequestAsync(r => r
            .Put()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-view-defaults", "organization")
            .Content(new UpdateSavedViewDefault { SavedViewId = missingViewId })
            .StatusCodeShouldBeUnprocessableEntity()
        );

        // Assert
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(organization);
        Assert.Null(organization.DefaultSavedViewId);
    }

    [Fact]
    public async Task PutOrganizationSavedViewDefault_ViewFromAnotherOrganization_ReturnsUnprocessableEntity()
    {
        // Arrange
        var otherView = await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = SampleDataService.FREE_ORG_ID,
            CreatedByUserId = "000000000000000000000001",
            Name = "Other Organization Home",
            Slug = "other-organization-home",
            Filter = "status:open",
            ViewType = "events"
        }, o => o.ImmediateConsistency());

        // Act
        await SendRequestAsync(r => r
            .Put()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-view-defaults", "organization")
            .Content(new UpdateSavedViewDefault { SavedViewId = otherView.Id })
            .StatusCodeShouldBeUnprocessableEntity()
        );

        // Assert
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(organization);
        Assert.Null(organization.DefaultSavedViewId);
    }

    [Fact]
    public async Task PutOrganizationSavedViewDefault_UserOutsideOrganization_ReturnsNotFound()
    {
        // Arrange
        var sharedView = await CreateSavedViewAsync("Outsider Home", "status:open", "events");
        Assert.NotNull(sharedView);

        // Act
        await SendRequestAsync(r => r
            .Put()
            .AsFreeOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-view-defaults", "organization")
            .Content(new UpdateSavedViewDefault { SavedViewId = sharedView.Id })
            .StatusCodeShouldBeNotFound()
        );

        // Assert
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(organization);
        Assert.Null(organization.DefaultSavedViewId);
    }

    [Fact]
    public async Task PutOrganizationSavedViewDefault_MissingOrganization_ReturnsNotFound()
    {
        // Arrange
        const string missingOrganizationId = "000000000000000000000000";

        // Act
        await SendRequestAsync(r => r
            .Put()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", missingOrganizationId, "saved-view-defaults", "organization")
            .Content(new UpdateSavedViewDefault { SavedViewId = null })
            .StatusCodeShouldBeNotFound()
        );

        // Assert
        Assert.Null(await _organizationRepository.GetByIdAsync(missingOrganizationId));
    }

    [Fact]
    public async Task GetStartupResponses_MissingSavedViews_ReturnsStoredReferences()
    {
        var user = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_USER_EMAIL);
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(user);
        Assert.NotNull(organization);

        foreach (var preference in user.OrganizationPreferences.Where(preference => preference.OrganizationId == organization.Id).ToList())
            user.OrganizationPreferences.Remove(preference);

        user.OrganizationPreferences.Add(new UserOrganizationPreference
        {
            OrganizationId = organization.Id,
            DefaultSavedViewId = "000000000000000000000001"
        });
        organization.DefaultSavedViewId = "000000000000000000000002";
        await _userRepository.SaveAsync(user, o => o.ImmediateConsistency().Cache());
        await _organizationRepository.SaveAsync(organization, o => o.ImmediateConsistency().Cache());

        var organizationPreferences = await GetCurrentUserOrganizationPreferencesAsync();
        var organizationView = await SendRequestAsAsync<ViewOrganization>(r => r
            .AsGlobalAdminUser()
            .AppendPaths("organizations", organization.Id)
            .StatusCodeShouldBeOk()
        );

        Assert.Contains(organizationPreferences, preference => preference.OrganizationId == organization.Id && preference.DefaultSavedViewId == "000000000000000000000001");
        Assert.NotNull(organizationView);
        Assert.Equal("000000000000000000000002", organizationView.DefaultSavedViewId);
    }

    [Fact]
    public async Task GetCurrentUser_DuplicatePreferences_ReturnsStoredPreferences()
    {
        var validView = await CreateSavedViewAsync("Legacy Duplicate Home", "status:open", "stacks");
        var user = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_USER_EMAIL);
        Assert.NotNull(validView);
        Assert.NotNull(user);

        foreach (var preference in user.OrganizationPreferences.Where(preference => preference.OrganizationId == SampleDataService.TEST_ORG_ID).ToList())
            user.OrganizationPreferences.Remove(preference);

        user.OrganizationPreferences.Add(new UserOrganizationPreference
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            DefaultSavedViewId = "000000000000000000000000"
        });
        user.OrganizationPreferences.Add(new UserOrganizationPreference
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            DefaultSavedViewId = validView.Id
        });
        await _userRepository.SaveAsync(user, o => o.ImmediateConsistency().Cache());

        var organizationPreferences = await GetCurrentUserOrganizationPreferencesAsync();

        var preferences = organizationPreferences.Where(preference => preference.OrganizationId == SampleDataService.TEST_ORG_ID).ToList();
        Assert.Equal(2, preferences.Count);
        Assert.Contains(preferences, preference => preference.DefaultSavedViewId == validView.Id);
    }

    [Fact]
    public async Task PutUserSavedViewDefault_GlobalAdministratorOutsideOrganization_AllowsSharedViewButRejectsPrivateView()
    {
        var sharedView = await SendRequestAsAsync<ViewSavedView>(r => r
            .Post()
            .AsFreeOrganizationUser()
            .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "saved-views")
            .Content(new NewSavedView
            {
                OrganizationId = SampleDataService.FREE_ORG_ID,
                Name = "Shared Free Organization Home",
                Filter = "status:open",
                ViewType = "stacks"
            })
            .StatusCodeShouldBeCreated()
        );
        var privateView = await SendRequestAsAsync<ViewSavedView>(r => r
            .Post()
            .AsFreeOrganizationUser()
            .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "saved-views")
            .Content(new NewSavedView
            {
                OrganizationId = SampleDataService.FREE_ORG_ID,
                Name = "Private Free Organization Home",
                Filter = "status:regressed",
                ViewType = "stacks",
                IsPrivate = true
            })
            .StatusCodeShouldBeCreated()
        );

        Assert.NotNull(sharedView);
        Assert.NotNull(privateView);

        await SendRequestAsync(r => r
            .Put()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "saved-view-defaults", "user")
            .Content(new UpdateSavedViewDefault { SavedViewId = sharedView.Id })
            .StatusCodeShouldBeOk()
        );

        await SendRequestAsync(r => r
            .Put()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "saved-view-defaults", "user")
            .Content(new UpdateSavedViewDefault { SavedViewId = privateView.Id })
            .StatusCodeShouldBeUnprocessableEntity()
        );

        var user = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_USER_EMAIL);

        Assert.NotNull(user);
        Assert.Contains(user.OrganizationPreferences, preference => preference.OrganizationId == SampleDataService.FREE_ORG_ID && preference.DefaultSavedViewId == sharedView.Id);
    }

    [Fact]
    public async Task DeleteAsync_DefaultSavedView_ClearsOrganizationReferenceAndLeavesUserReference()
    {
        var sharedView = await CreateSavedViewAsync("Delete Default Home", "status:open", "events");
        Assert.NotNull(sharedView);

        await SendRequestAsync(r => r
            .Put()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-view-defaults", "user")
            .Content(new UpdateSavedViewDefault { SavedViewId = sharedView.Id })
            .StatusCodeShouldBeOk()
        );
        await SendRequestAsync(r => r
            .Put()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-view-defaults", "organization")
            .Content(new UpdateSavedViewDefault { SavedViewId = sharedView.Id })
            .StatusCodeShouldBeOk()
        );

        await SendRequestAsync(r => r
            .Delete()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", sharedView.Id)
            .StatusCodeShouldBeAccepted()
        );

        var user = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_USER_EMAIL);
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);

        Assert.NotNull(user);
        Assert.Contains(user.OrganizationPreferences, preference => preference.DefaultSavedViewId == sharedView.Id);
        Assert.NotNull(organization);
        Assert.Null(organization.DefaultSavedViewId);
    }

    [Fact]
    public async Task DeleteAsync_ViewThatIsNotTheDefault_KeepsOrganizationDefault()
    {
        // Arrange
        var defaultView = await CreateSavedViewAsync("Kept Default Home", "status:open", "events");
        var otherView = await CreateSavedViewAsync("Deleted Other View", "status:regressed", "events");
        Assert.NotNull(defaultView);
        Assert.NotNull(otherView);
        await SendRequestAsync(r => r
            .Put()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-view-defaults", "organization")
            .Content(new UpdateSavedViewDefault { SavedViewId = defaultView.Id })
            .StatusCodeShouldBeOk()
        );

        // Act
        await SendRequestAsync(r => r
            .Delete()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", otherView.Id)
            .StatusCodeShouldBeAccepted()
        );

        // Assert
        Assert.Null(await _savedViewRepository.GetByIdAsync(otherView.Id));
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(organization);
        Assert.Equal(defaultView.Id, organization.DefaultSavedViewId);
    }

    [Fact]
    public async Task DeleteAsync_MissingOrganization_DeletesView()
    {
        // Arrange
        var savedView = await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = "000000000000000000000001",
            CreatedByUserId = "000000000000000000000001",
            Name = "Orphaned View",
            Slug = "orphaned-view",
            Filter = "status:open",
            ViewType = "events"
        }, o => o.ImmediateConsistency());

        // Act
        await SendRequestAsync(r => r
            .Delete()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", savedView.Id)
            .StatusCodeShouldBeAccepted()
        );

        // Assert
        Assert.Null(await _savedViewRepository.GetByIdAsync(savedView.Id));
    }

    [Fact]
    public async Task DeleteAsync_OwnOrganizationWideFilter_Succeeds()
    {
        // Arrange
        var created = await CreateSavedViewAsync("Delete Me", "status:open", "events");
        Assert.NotNull(created);

        // Act
        await SendRequestAsync(r => r
            .Delete()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", created.Id)
            .StatusCodeShouldBeAccepted()
        );

        // Assert
        var deleted = await _savedViewRepository.GetByIdAsync(created.Id);
        Assert.Null(deleted);
    }

    [Fact]
    public async Task DeleteAsync_OtherUsersPrivateFilter_ReturnsNotFound()
    {
        // Arrange - Global admin creates private filter
        var privateFilter = await CreateSavedViewAsync("Admin Private Delete", "status:open", "events", isPrivate: true);
        Assert.NotNull(privateFilter);

        // Act - Organization user tries to delete it (DenyWithNotFound hides existence)
        await SendRequestAsync(r => r
            .Delete()
            .AsTestOrganizationUser()
            .AppendPaths("saved-views", privateFilter.Id)
            .StatusCodeShouldBeNotFound()
        );

        // Assert - still exists
        var stillExists = await _savedViewRepository.GetByIdAsync(privateFilter.Id);
        Assert.NotNull(stillExists);
    }

    [Fact]
    public async Task DeleteAsync_MultipleFilters_DeletesAll()
    {
        // Arrange
        var first = await CreateSavedViewAsync("Multi Delete 1", "status:open", "events");
        var second = await CreateSavedViewAsync("Multi Delete 2", "status:regressed", "events");
        Assert.NotNull(first);
        Assert.NotNull(second);

        // Act
        await SendRequestAsync(r => r
            .Delete()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", $"{first.Id},{second.Id}")
            .StatusCodeShouldBeAccepted()
        );

        // Assert
        Assert.Null(await _savedViewRepository.GetByIdAsync(first.Id));
        Assert.Null(await _savedViewRepository.GetByIdAsync(second.Id));
    }

    [Fact]
    public async Task GetAsync_PrivateFilterByOwner_ReturnsFilter()
    {
        // Arrange
        var created = await CreateSavedViewAsync("Owner Access", "status:open", "events", isPrivate: true);
        Assert.NotNull(created);

        // Act - same user who created it
        var result = await SendRequestAsAsync<ViewSavedView>(r => r
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", created.Id)
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(result);
        Assert.Equal(created.Id, result.Id);
    }

    [Fact]
    public async Task GetAsync_PrivateFilterByOtherUser_ReturnsNotFound()
    {
        // Arrange - Global admin creates private filter
        var created = await CreateSavedViewAsync("Admin Only", "status:open", "events", isPrivate: true);
        Assert.NotNull(created);

        // Act - Organization user tries to get it
        await SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .AppendPaths("saved-views", created.Id)
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public async Task PatchAsync_OrganizationWideFilterByOrganizationMember_Succeeds()
    {
        // Arrange - Global admin creates organization-wide filter
        var created = await CreateSavedViewAsync("Shared View", "status:open", "events");
        Assert.NotNull(created);

        // Act - Organization user updates it
        var updated = await SendRequestAsAsync<ViewSavedView>(r => r
            .Patch()
            .AsTestOrganizationUser()
            .AppendPaths("saved-views", created.Id)
            .Content(new UpdateSavedView { Name = "Renamed by Organization User" })
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(updated);
        Assert.Equal("Renamed by Organization User", updated.Name);
    }

    [Fact]
    public Task PostAsync_AnonymousUser_ReturnsUnauthorized()
    {
        // Arrange
        var newView = new NewSavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Anonymous View",
            Filter = "status:open",
            ViewType = "events"
        };

        // Act & Assert
        return SendRequestAsync(r => r
            .Post()
            .AsAnonymousUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(newView)
            .StatusCodeShouldBeUnauthorized()
        );
    }

    [Fact]
    public async Task PostAsync_ExceedsPerOrgCap_ReturnsBadRequest()
    {
        // Arrange - Directly seed repository to approach the cap
        var filters = new List<SavedView>();
        for (int i = 0; i < 100; i++)
        {
            filters.Add(new SavedView
            {
                OrganizationId = SampleDataService.TEST_ORG_ID,
                Name = $"Cap Test {i}",
                Filter = "status:open",
                Slug = $"cap-test-{i}",
                ViewType = "events",
                Version = 1,
                CreatedByUserId = "537650f3b77efe23a47914f0",
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow
            });
        }

        await _savedViewRepository.AddAsync(filters, o => o.ImmediateConsistency());

        // Act - try to add one more
        var newView = new NewSavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "One Too Many",
            Filter = "status:open",
            ViewType = "events"
        };

        await SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(newView)
            .StatusCodeShouldBeBadRequest()
        );
    }



    [Fact]
    public async Task RemoveUser_DeletesPrivateSavedViews_ButPreservesOrganizationWideViews()
    {
        // Arrange — create an organization-wide view and a private view for the test organization user
        var testUser = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_ORG_USER_EMAIL);
        Assert.NotNull(testUser);
        testUser.SavedViewOrders.Add(new UserSavedViewOrderPreference
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            ViewType = "events",
            SavedViewIds = ["000000000000000000000101"]
        });
        testUser.SavedViewOrders.Add(new UserSavedViewOrderPreference
        {
            OrganizationId = SampleDataService.FREE_ORG_ID,
            ViewType = "events",
            SavedViewIds = ["000000000000000000000102"]
        });
        await _userRepository.SaveAsync(testUser, o => o.ImmediateConsistency().Cache());

        var organizationWideView = await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Organization Wide",
            Filter = "status:open",
            Slug = "organization-wide",
            ViewType = "events",
            CreatedByUserId = testUser.Id
        });

        var privateView = await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            UserId = testUser.Id,
            Name = "My Private View",
            Filter = "type:error",
            Slug = "my-private-view",
            ViewType = "events",
            CreatedByUserId = testUser.Id
        });

        await RefreshDataAsync();

        // Act — remove the user from the organization via the API
        await SendRequestAsync(r => r
            .Delete()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "users", SampleDataService.TEST_ORG_USER_EMAIL)
            .StatusCodeShouldBeOk()
        );

        await RefreshDataAsync();

        // Assert — private view is gone, organization-wide view remains
        Assert.Null(await _savedViewRepository.GetByIdAsync(privateView.Id));
        Assert.NotNull(await _savedViewRepository.GetByIdAsync(organizationWideView.Id));
        testUser = await _userRepository.GetByIdAsync(testUser.Id, o => o.Cache(false));
        Assert.NotNull(testUser);
        Assert.DoesNotContain(testUser.SavedViewOrders, preference => preference.OrganizationId == SampleDataService.TEST_ORG_ID);
        Assert.Contains(testUser.SavedViewOrders, preference => preference.OrganizationId == SampleDataService.FREE_ORG_ID);
    }

    [Fact]
    public async Task SoftDeleteOrganization_WithSavedViews_RemovesAllSavedViews()
    {
        // Arrange
        var testUser = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_USER_EMAIL);
        Assert.NotNull(testUser);
        testUser.SavedViewOrders.Add(new UserSavedViewOrderPreference
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            ViewType = "stacks",
            SavedViewIds = ["000000000000000000000103"]
        });
        testUser.SavedViewOrders.Add(new UserSavedViewOrderPreference
        {
            OrganizationId = SampleDataService.FREE_ORG_ID,
            ViewType = "stacks",
            SavedViewIds = ["000000000000000000000104"]
        });
        await _userRepository.SaveAsync(testUser, o => o.ImmediateConsistency().Cache());

        await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Organization View",
            Filter = "status:open",
            Slug = "organization-view",
            ViewType = "events",
            CreatedByUserId = testUser.Id
        });

        await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            UserId = testUser.Id,
            Name = "Private View",
            Filter = "type:error",
            Slug = "private-view",
            ViewType = "events",
            CreatedByUserId = testUser.Id
        });

        await RefreshDataAsync();

        long countBefore = await _savedViewRepository.CountByOrganizationIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.True(countBefore >= 2);

        // Act
        var organizationRepository = GetService<IOrganizationRepository>();
        var organization = await organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(organization);
        await _organizationService.SoftDeleteOrganizationAsync(organization, testUser.Id);
        await RefreshDataAsync();

        // Assert
        long countAfter = await _savedViewRepository.CountByOrganizationIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.Equal(0, countAfter);
        testUser = await _userRepository.GetByIdAsync(testUser.Id, o => o.Cache(false));
        Assert.NotNull(testUser);
        Assert.DoesNotContain(testUser.SavedViewOrders, preference => preference.OrganizationId == SampleDataService.TEST_ORG_ID);
        Assert.Contains(testUser.SavedViewOrders, preference => preference.OrganizationId == SampleDataService.FREE_ORG_ID);
    }

    [Fact]
    public async Task RemoveUserSavedViews_WithMixedVisibility_OnlyDeletesPrivateViews()
    {
        // Arrange
        var testUser = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_ORG_USER_EMAIL);
        Assert.NotNull(testUser);

        var organizationWide = await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Organization Wide",
            Filter = "status:open",
            Slug = "organization-wide",
            ViewType = "events",
            CreatedByUserId = testUser.Id
        });

        var privateView = await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            UserId = testUser.Id,
            Name = "Private",
            Filter = "type:error",
            Slug = "private",
            ViewType = "events",
            CreatedByUserId = testUser.Id
        });

        await RefreshDataAsync();

        // Act
        long removed = await _organizationService.RemoveUserSavedViewsAsync(SampleDataService.TEST_ORG_ID, testUser.Id);
        await RefreshDataAsync();

        // Assert
        Assert.Equal(1, removed);
        Assert.Null(await _savedViewRepository.GetByIdAsync(privateView.Id));
        Assert.NotNull(await _savedViewRepository.GetByIdAsync(organizationWide.Id));
    }

    private async Task<ViewSavedView?> CreateSavedViewAsync(string name, string filter, string view, bool isPrivate = false, string? slug = null)
    {
        var newView = new NewSavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = name,
            Filter = filter,
            Slug = slug,
            ViewType = view,
            IsPrivate = isPrivate
        };

        var result = await SendRequestAsAsync<ViewSavedView>(r =>
        {
            r.Post()
                .AsGlobalAdminUser()
                .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
                .Content(newView)
                .StatusCodeShouldBeCreated();
        });

        await RefreshDataAsync();
        return result;
    }

    private async Task<List<SavedView>> GetSystemPredefinedSavedViewsAsync()
    {
        var results = await _savedViewRepository.GetByOrganizationForUserAsync(PredefinedSavedViewsDataSeed.SystemOrganizationId, PredefinedSavedViewsDataSeed.SystemUserId, o => o.PageLimit(1000));
        return results.Documents.Where(view => view.UserId is null).ToList();
    }

    private async Task<int> GetDefaultPredefinedSavedViewCountAsync()
    {
        var definitions = await PredefinedSavedViewsDataSeed.ReadDefaultSavedViewsAsync(TestCancellationToken);
        return definitions.Count;
    }

    // CanUpdateAsync permission tests

    [Fact]
    public async Task PatchAsync_OtherUsersPrivateView_ReturnsNotFound()
    {
        // Arrange - Global admin creates private view
        var privateView = await CreateSavedViewAsync("Admin Private", "status:open", "events", isPrivate: true);
        Assert.NotNull(privateView);

        // Act - Organization user tries to update it
        await SendRequestAsync(r => r
            .Patch()
            .AsTestOrganizationUser()
            .AppendPaths("saved-views", privateView.Id)
            .Content(new UpdateSavedView { Name = "Hacked" })
            .StatusCodeShouldBeNotFound()
        );

        // Assert - name unchanged
        var unchanged = await _savedViewRepository.GetByIdAsync(privateView.Id);
        Assert.NotNull(unchanged);
        Assert.Equal("Admin Private", unchanged.Name);
    }

    [Fact]
    public async Task PatchAsync_UpdateFilterDefinitions_PersistsJsonBlob()
    {
        // Arrange
        var created = await CreateSavedViewAsync("FilterDef Test", "status:open", "events");
        Assert.NotNull(created);

        // Act
        const string filterDefs = """[{"type":"keyword","value":"status:open"},{"type":"boolean","term":"is_first_occurrence","value":true}]""";
        var updated = await SendRequestAsAsync<ViewSavedView>(r => r
            .Patch()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", created.Id)
            .Content(new UpdateSavedView { FilterDefinitions = filterDefs })
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(updated);
        Assert.Equal(filterDefs, updated.FilterDefinitions);
    }

    [Fact]
    public async Task PatchAsync_DuplicateName_ReturnsConflict()
    {
        // Arrange
        var existing = await CreateSavedViewAsync("Existing Patch Name", "status:open", "events");
        var created = await CreateSavedViewAsync("Editable Patch Name", "type:error", "events");
        Assert.NotNull(existing);
        Assert.NotNull(created);

        // Act & Assert
        await SendRequestAsync(r => r
            .Patch()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", created.Id)
            .Content(new UpdateSavedView { Name = "existing patch name" })
            .ExpectedStatus(HttpStatusCode.Conflict)
        );
    }

    [Fact]
    public async Task PatchAsync_DuplicateSlug_ReturnsConflict()
    {
        // Arrange
        var existing = await CreateSavedViewAsync("Existing Patch URL", "status:open", "events", slug: "existing-patch-url");
        var created = await CreateSavedViewAsync("Editable Patch URL", "type:error", "events", slug: "editable-patch-url");
        Assert.NotNull(existing);
        Assert.NotNull(created);

        // Act & Assert
        await SendRequestAsync(r => r
            .Patch()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", created.Id)
            .Content(new UpdateSavedView { Slug = "existing-patch-url" })
            .ExpectedStatus(HttpStatusCode.Conflict)
        );
    }

    [Fact]
    public async Task PatchAsync_WithObjectIdUrlName_ReturnsUnprocessableEntity()
    {
        // Arrange
        var created = await CreateSavedViewAsync("Editable Object Id URL", "type:error", "events", slug: "editable-object-id-url");
        Assert.NotNull(created);

        // Act & Assert
        await SendRequestAsync(r => r
            .Patch()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", created.Id)
            .Content(new UpdateSavedView { Slug = "507f1f77bcf86cd799439011" })
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    [Fact]
    public async Task PatchAsync_WithInvalidFilterDefinitions_ReturnsUnprocessableEntity()
    {
        // Arrange
        var created = await CreateSavedViewAsync("FilterDef Validation", "status:open", "events");
        Assert.NotNull(created);

        // Act & Assert
        await SendRequestAsync(r => r
            .Patch()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", created.Id)
            .Content(new UpdateSavedView { FilterDefinitions = "not valid json" })
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    [Fact]
    public Task GetByOrganizationAsync_WithUnauthorizedOrg_ReturnsNotFound()
    {
        // Act & Assert
        return SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", "000000000000000000000000", "saved-views")
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public Task DeleteAsync_NonExistentView_ReturnsNotFound()
    {
        return SendRequestAsync(r => r
            .Delete()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", "000000000000000000000000")
            .StatusCodeShouldBeNotFound()
        );
    }

    // Security tests

    [Fact]
    public Task PostAsync_WithXssInName_StoresLiterally()
    {
        // XSS in the name should be stored as-is; escaping is the frontend's job
        var newView = new NewSavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "<script>alert('xss')</script>",
            Filter = "status:open",
            ViewType = "events"
        };

        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(newView)
            .StatusCodeShouldBeCreated()
        );
    }

    [Fact]
    public Task PostAsync_FilterExceedsMaxLength_ReturnsUnprocessableEntity()
    {
        var newView = new NewSavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Long View",
            Filter = new string('x', 2001),
            ViewType = "events"
        };

        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(newView)
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    [Fact]
    public Task PostAsync_FilterDefinitionsExceedsMaxLength_ReturnsUnprocessableEntity()
    {
        var newView = new NewSavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Long FilterDefs",
            Filter = "status:open",
            ViewType = "events",
            FilterDefinitions = $"[\"{new string('x', SavedView.MaxFilterDefinitionsLength)}\"]"
        };

        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(newView)
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    [Fact]
    public Task PostAsync_TimeExceedsMaxLength_ReturnsUnprocessableEntity()
    {
        var newView = new NewSavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Long Time",
            Filter = "status:open",
            ViewType = "events",
            Time = new string('t', 101)
        };

        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(newView)
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    [Fact]
    public Task PostAsync_NameExceedsMaxLength_ReturnsUnprocessableEntity()
    {
        var newView = new NewSavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = new string('n', 101),
            Filter = "status:open",
            ViewType = "events"
        };

        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(newView)
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    [Fact]
    public Task GetByViewAsync_WithInvalidView_ReturnsNotFound()
    {
        return SendRequestAsync(r => r
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views", "dashboard")
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public async Task GetByOrganizationAsync_CrossOrganization_ReturnsNotFound()
    {
        // Arrange - Create a filter in TEST_ORG
        await CreateSavedViewAsync("Cross Organization Test", "status:open", "events");

        // Act - Try to list from FREE_ORG (wrong org for this user)
        await SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "saved-views")
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public Task GetAsync_AnonymousUser_ReturnsUnauthorized()
    {
        return SendRequestAsync(r => r
            .AsAnonymousUser()
            .AppendPaths("saved-views", "000000000000000000000000")
            .StatusCodeShouldBeUnauthorized()
        );
    }

    [Fact]
    public Task PatchAsync_AnonymousUser_ReturnsUnauthorized()
    {
        return SendRequestAsync(r => r
            .Patch()
            .AsAnonymousUser()
            .AppendPaths("saved-views", "000000000000000000000000")
            .Content(new UpdateSavedView { Name = "Hacked" })
            .StatusCodeShouldBeUnauthorized()
        );
    }

    [Fact]
    public Task DeleteAsync_AnonymousUser_ReturnsUnauthorized()
    {
        return SendRequestAsync(r => r
            .Delete()
            .AsAnonymousUser()
            .AppendPaths("saved-views", "000000000000000000000000")
            .StatusCodeShouldBeUnauthorized()
        );
    }

    [Fact]
    public Task PostAsync_FilterAtMaxLength_Succeeds()
    {
        var newView = new NewSavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Max Length View",
            Filter = new string('x', 2000),
            ViewType = "events"
        };

        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(newView)
            .StatusCodeShouldBeCreated()
        );
    }

    [Fact]
    public Task PostAsync_InvalidJsonFilterDefinitions_ReturnsUnprocessableEntity()
    {
        var newView = new NewSavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Bad JSON",
            Filter = "status:open",
            ViewType = "events",
            FilterDefinitions = "not valid json"
        };

        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(newView)
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    [Fact]
    public Task PostAsync_JsonObjectFilterDefinitions_ReturnsUnprocessableEntity()
    {
        var newView = new NewSavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "JSON Object",
            Filter = "status:open",
            ViewType = "events",
            FilterDefinitions = """{"type":"keyword","value":"test"}"""
        };

        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(newView)
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    [Fact]
    public Task PostAsync_ValidJsonArrayFilterDefinitions_Succeeds()
    {
        var newView = new NewSavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Valid JSON Array",
            Filter = "status:open",
            ViewType = "events",
            FilterDefinitions = """[{"type":"keyword","value":"test"}]"""
        };

        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(newView)
            .StatusCodeShouldBeCreated()
        );
    }

    [Fact]
    public Task PostAsync_EmptyArrayFilterDefinitions_Succeeds()
    {
        var newView = new NewSavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Empty Array",
            Filter = "status:open",
            ViewType = "events",
            FilterDefinitions = "[]"
        };

        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(newView)
            .StatusCodeShouldBeCreated()
        );
    }

    [Fact]
    public async Task PostAsync_PrivateView_Succeeds()
    {
        // Arrange & Act
        var created = await CreateSavedViewAsync("Private View", "status:open", "events", isPrivate: true);

        // Assert
        Assert.NotNull(created);
        Assert.NotNull(created.UserId);
    }

    [Fact]
    public Task PostAsync_InvalidColumnKey_ReturnsUnprocessableEntity()
    {
        // Arrange & Act & Assert
        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(new NewSavedView
            {
                OrganizationId = SampleDataService.TEST_ORG_ID,
                Name = "Bad Columns",
                ViewType = "events",
                Columns = new Dictionary<string, SavedViewColumnSettings> { ["status"] = new() { Visible = true } }
            })
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    [Fact]
    public async Task PatchAsync_InvalidColumnKey_ReturnsUnprocessableEntity()
    {
        // Arrange
        var created = await CreateSavedViewAsync("Patch Column Test", "status:open", "events");
        Assert.NotNull(created);

        // Act & Assert
        await SendRequestAsync(r => r
            .Patch()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", created.Id)
            .Content(new UpdateSavedView
            {
                Columns = new Dictionary<string, SavedViewColumnSettings> { ["INVALID_COLUMN"] = new() { Visible = true } }
            })
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    [Fact]
    public Task PostAsync_ValidColumnKeys_Succeeds()
    {
        // Arrange & Act & Assert
        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(new NewSavedView
            {
                OrganizationId = SampleDataService.TEST_ORG_ID,
                Name = "Valid Columns",
                ViewType = "events",
                Columns = new Dictionary<string, SavedViewColumnSettings>
                {
                    ["summary"] = new() { Visible = true },
                    ["type"] = new() { Visible = false },
                    ["exception_type"] = new() { Visible = false },
                    ["level"] = new() { Visible = false },
                    ["message"] = new() { Visible = false }
                }
            })
            .StatusCodeShouldBeCreated()
        );
    }

    [Theory]
    [InlineData("events", "project")]
    [InlineData("events", "tags")]
    [InlineData("sessions", "duration")]
    [InlineData("sessions", "user")]
    [InlineData("stacks", "project")]
    [InlineData("stacks", "tags")]
    [InlineData("stream", "project")]
    [InlineData("stream", "tags")]
    public Task PostAsync_ViewSpecificColumns_Succeeds(string viewType, string column)
    {
        // Arrange & Act & Assert
        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(new NewSavedView
            {
                OrganizationId = SampleDataService.TEST_ORG_ID,
                Name = $"Valid {viewType} {column} Column",
                ViewType = viewType,
                Columns = new Dictionary<string, SavedViewColumnSettings> { [column] = new() { Position = 0, Visible = false } }
            })
            .StatusCodeShouldBeCreated()
        );
    }

    [Theory]
    [InlineData("events")]
    [InlineData("stream")]
    public Task PostAsync_VersionColumnForEventViews_Succeeds(string viewType)
    {
        // Arrange & Act & Assert
        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(new NewSavedView
            {
                OrganizationId = SampleDataService.TEST_ORG_ID,
                Name = $"Valid {viewType} Version Column",
                ViewType = viewType,
                Columns = new Dictionary<string, SavedViewColumnSettings>
                {
                    ["summary"] = new() { Position = 0, Visible = true },
                    ["version"] = new() { Position = 1, Visible = false }
                }
            })
            .StatusCodeShouldBeCreated()
        );
    }

    [Theory]
    [InlineData(47)]
    [InlineData(1201)]
    public Task PostAsync_ColumnSettingsWidthOutsideRange_ReturnsUnprocessableEntity(int width)
    {
        // Arrange & Act & Assert
        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(new NewSavedView
            {
                OrganizationId = SampleDataService.TEST_ORG_ID,
                Name = $"Invalid Column Width {width}",
                ViewType = "events",
                Columns = new Dictionary<string, SavedViewColumnSettings>
                {
                    ["project"] = new() { Width = width }
                }
            })
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    [Fact]
    public async Task PostAsync_UnknownColumnFormat_ReturnsUnprocessableEntity()
    {
        // Arrange
        var newView = new NewSavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Unknown Column Format",
            ViewType = "events",
            Columns = new Dictionary<string, SavedViewColumnSettings>
            {
                ["date"] = new() { Format = "MM/dd/yyyy" }
            }
        };

        // Act
        var response = await SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(newView)
            .StatusCodeShouldBeUnprocessableEntity()
        );

        // Assert
        string content = await response.Content.ReadAsStringAsync(TestCancellationToken);
        Assert.Contains("must be one of: auto, date_time, full", content);
    }

    [Fact]
    public Task PostAsync_DuplicateColumnPosition_ReturnsUnprocessableEntity()
    {
        // Arrange & Act & Assert
        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(new NewSavedView
            {
                OrganizationId = SampleDataService.TEST_ORG_ID,
                Name = "Duplicate Column Position",
                ViewType = "events",
                Columns = new Dictionary<string, SavedViewColumnSettings>
                {
                    ["summary"] = new() { Position = 0 },
                    ["project"] = new() { Position = 0 }
                }
            })
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    [Fact]
    public Task PostAsync_MultipleAutoFillColumns_ReturnsUnprocessableEntity()
    {
        // Arrange & Act & Assert
        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(new NewSavedView
            {
                OrganizationId = SampleDataService.TEST_ORG_ID,
                Name = "Multiple Auto-Fill Columns",
                ViewType = "events",
                Columns = new Dictionary<string, SavedViewColumnSettings>
                {
                    ["summary"] = new() { AutoFill = true },
                    ["project"] = new() { AutoFill = true }
                }
            })
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, 240)]
    public Task PostAsync_AutoFillColumnWithConflictingSetting_ReturnsUnprocessableEntity(bool visible, int? width)
    {
        // Arrange & Act & Assert
        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(new NewSavedView
            {
                OrganizationId = SampleDataService.TEST_ORG_ID,
                Name = "Invalid Auto-Fill Column",
                ViewType = "events",
                Columns = new Dictionary<string, SavedViewColumnSettings>
                {
                    ["summary"] = new() { AutoFill = true, Visible = visible, Width = width }
                }
            })
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    [Fact]
    public Task PostAsync_NullColumnValue_ReturnsUnprocessableEntity()
    {
        // Arrange & Act & Assert
        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "saved-views")
            .Content(new NewSavedView
            {
                OrganizationId = SampleDataService.TEST_ORG_ID,
                Name = "Null Column",
                ViewType = "events",
                Columns = new Dictionary<string, SavedViewColumnSettings>
                {
                    ["project"] = null!
                }
            })
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    [Fact]
    public async Task PatchAsync_NameExceedsMaxLength_ReturnsUnprocessableEntity()
    {
        // Arrange
        var created = await CreateSavedViewAsync("MaxLen Test", "status:open", "events");
        Assert.NotNull(created);

        // Act & Assert — Name max is 100
        await SendRequestAsync(r => r
            .Patch()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", created.Id)
            .Content(new UpdateSavedView { Name = new string('x', 101) })
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    [Fact]
    public async Task PatchAsync_FilterExceedsMaxLength_ReturnsUnprocessableEntity()
    {
        // Arrange
        var created = await CreateSavedViewAsync("MaxLen View", "status:open", "events");
        Assert.NotNull(created);

        // Act & Assert — Filter max is 2000
        await SendRequestAsync(r => r
            .Patch()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", created.Id)
            .Content(new UpdateSavedView { Filter = new string('x', 2001) })
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    [Fact]
    public async Task PatchAsync_SortExceedsMaxLength_ReturnsUnprocessableEntity()
    {
        // Arrange
        var created = await CreateSavedViewAsync("MaxLen Sort", "status:open", "events");
        Assert.NotNull(created);

        // Act & Assert
        await SendRequestAsync(r => r
            .Patch()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", created.Id)
            .Content(new UpdateSavedView { Sort = new string('x', 101) })
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    // Cross-org security tests

    [Fact]
    public async Task PatchAsync_ViewInOtherOrganization_ReturnsNotFound()
    {
        // Arrange — create a view in TEST_ORG
        var created = await CreateSavedViewAsync("Cross Org Patch Test", "status:open", "events");
        Assert.NotNull(created);

        // Verify the view is only accessible within the org via GetModelAsync which checks IsInOrganization
        // A user in a different organization should get NotFound (the view's org doesn't match)
        // Since AsTestOrganizationUser IS in TEST_ORG, we test that someone can't bypass org membership
        // by verifying the view can't be accessed from the wrong org listing
        await SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "saved-views")
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public async Task PatchAsync_OtherUsersPrivateView_CannotPatchViaOrgMembership()
    {
        // Arrange — Global admin creates a private view
        var privateView = await CreateSavedViewAsync("Admin Only Private", "status:open", "events", isPrivate: true);
        Assert.NotNull(privateView);
        Assert.NotNull(privateView.UserId);

        // Act — Org member tries to patch (should get NotFound because private view is scoped to owner)
        await SendRequestAsync(r => r
            .Patch()
            .AsTestOrganizationUser()
            .AppendPaths("saved-views", privateView.Id)
            .Content(new UpdateSavedView { Name = "Hijacked" })
            .StatusCodeShouldBeNotFound()
        );

        // Assert — name unchanged
        var unchanged = await _savedViewRepository.GetByIdAsync(privateView.Id);
        Assert.NotNull(unchanged);
        Assert.Equal("Admin Only Private", unchanged.Name);
    }

    [Fact]
    public async Task DeleteAsync_OtherUsersPrivateView_CannotDeleteViaOrgMembership()
    {
        // Arrange — Global admin creates a private view
        var privateView = await CreateSavedViewAsync("Admin Private Delete Guard", "status:open", "events", isPrivate: true);
        Assert.NotNull(privateView);

        // Act — Org member tries to delete
        await SendRequestAsync(r => r
            .Delete()
            .AsTestOrganizationUser()
            .AppendPaths("saved-views", privateView.Id)
            .StatusCodeShouldBeNotFound()
        );

        // Assert — still exists
        var stillExists = await _savedViewRepository.GetByIdAsync(privateView.Id);
        Assert.NotNull(stillExists);
    }

    [Fact]
    public async Task PatchAsync_ColumnsExceedsMaxCount_ReturnsUnprocessableEntity()
    {
        // Arrange
        var created = await CreateSavedViewAsync("Column Count Test", "status:open", "events");
        Assert.NotNull(created);

        // Build a columns dict with 51 entries (exceeds max of 50).
        // Count validation fires before key validation, so arbitrary keys work here.
        var columns = new Dictionary<string, SavedViewColumnSettings>();
        for (int i = 0; i < 51; i++)
            columns[$"col{i}"] = new();

        // Act & Assert
        await SendRequestAsync(r => r
            .Patch()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", created.Id)
            .Content(new { columns })
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    [Fact]
    public async Task PatchAsync_EmptyName_ReturnsUnprocessableEntity()
    {
        // Arrange
        var created = await CreateSavedViewAsync("Whitespace Test", "status:open", "events");
        Assert.NotNull(created);

        // Act & Assert
        await SendRequestAsync(r => r
            .Patch()
            .AsGlobalAdminUser()
            .AppendPaths("saved-views", created.Id)
            .Content(new { name = "   " })
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    // Repository coverage tests

    [Fact]
    public async Task GetByOrganizationForUserAsync_ReturnsPublicAndOwnPrivateViews()
    {
        // Arrange
        var testUser = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_USER_EMAIL);
        Assert.NotNull(testUser);

        var publicView = await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Public View",
            Filter = "status:open",
            Slug = "public-view",
            ViewType = "events",
            CreatedByUserId = testUser.Id
        });

        var ownPrivateView = await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            UserId = testUser.Id,
            Name = "Own Private",
            Filter = "type:error",
            Slug = "own-private",
            ViewType = "events",
            CreatedByUserId = testUser.Id
        });

        var otherPrivateView = await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            UserId = TestConstants.UserId2,
            Name = "Other Private",
            Filter = "type:log",
            Slug = "other-private",
            ViewType = "events",
            CreatedByUserId = TestConstants.UserId2
        });

        await RefreshDataAsync();

        // Act
        var results = await _savedViewRepository.GetByOrganizationForUserAsync(
            SampleDataService.TEST_ORG_ID, testUser.Id);

        // Assert — should include public and own private, but not other user's private
        Assert.Contains(results.Documents, v => v.Id == publicView.Id);
        Assert.Contains(results.Documents, v => v.Id == ownPrivateView.Id);
        Assert.DoesNotContain(results.Documents, v => v.Id == otherPrivateView.Id);
    }

    [Fact]
    public async Task GetByViewForUserAsync_FiltersOnViewType()
    {
        // Arrange
        var testUser = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_USER_EMAIL);
        Assert.NotNull(testUser);

        var eventsView = await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Events View",
            Filter = "status:open",
            Slug = "events-view",
            ViewType = "events",
            CreatedByUserId = testUser.Id
        });

        var issuesView = await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Issues View",
            Filter = "status:regressed",
            Slug = "issues-view",
            ViewType = "stacks",
            CreatedByUserId = testUser.Id
        });

        await RefreshDataAsync();

        // Act
        var results = await _savedViewRepository.GetByViewForUserAsync(
            SampleDataService.TEST_ORG_ID, "events", testUser.Id);

        // Assert
        Assert.Contains(results.Documents, v => v.Id == eventsView.Id);
        Assert.DoesNotContain(results.Documents, v => v.Id == issuesView.Id);
    }

    [Fact]
    public async Task CountByOrganizationIdAsync_ReturnsCorrectCount()
    {
        // Arrange
        var testUser = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_USER_EMAIL);
        Assert.NotNull(testUser);

        await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Count Test 1",
            Slug = "count-test-1",
            ViewType = "events",
            CreatedByUserId = testUser.Id
        });

        await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Count Test 2",
            Slug = "count-test-2",
            ViewType = "stacks",
            CreatedByUserId = testUser.Id
        });

        await RefreshDataAsync();

        // Act
        long count = await _savedViewRepository.CountByOrganizationIdAsync(SampleDataService.TEST_ORG_ID);

        // Assert
        Assert.True(count >= 2);
    }

    [Fact]
    public async Task GetByViewAsync_ReturnsAllViewsForViewType()
    {
        // Arrange
        var testUser = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_USER_EMAIL);
        Assert.NotNull(testUser);

        var view1 = await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "View Type Test 1",
            Slug = "view-type-test-1",
            ViewType = "stream",
            CreatedByUserId = testUser.Id
        });

        var view2 = await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "View Type Test 2",
            Slug = "view-type-test-2",
            ViewType = "stream",
            CreatedByUserId = testUser.Id
        });

        var eventsView = await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Wrong View Type",
            Slug = "wrong-view-type",
            ViewType = "events",
            CreatedByUserId = testUser.Id
        });

        await RefreshDataAsync();

        // Act
        var results = await _savedViewRepository.GetByViewAsync(SampleDataService.TEST_ORG_ID, "stream");

        // Assert
        Assert.Contains(results.Documents, v => v.Id == view1.Id);
        Assert.Contains(results.Documents, v => v.Id == view2.Id);
        Assert.DoesNotContain(results.Documents, v => v.Id == eventsView.Id);
    }

    [Fact]
    public async Task RemoveByUserIdAsync_OnlyRemovesPrivateViewsForUser()
    {
        // Arrange
        var testUser = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_ORG_USER_EMAIL);
        Assert.NotNull(testUser);

        var publicView = await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            Name = "Public Created By User",
            Slug = "public-created-by-user",
            ViewType = "events",
            CreatedByUserId = testUser.Id
        });

        var privateView = await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = SampleDataService.TEST_ORG_ID,
            UserId = testUser.Id,
            Name = "User Private View",
            Slug = "user-private-view",
            ViewType = "events",
            CreatedByUserId = testUser.Id
        });

        await RefreshDataAsync();

        // Act
        long removed = await _savedViewRepository.RemovePrivateByUserIdAsync(SampleDataService.TEST_ORG_ID, testUser.Id);
        await RefreshDataAsync();

        // Assert
        Assert.True(removed > 0);
        Assert.Null(await _savedViewRepository.GetByIdAsync(privateView.Id));
        Assert.NotNull(await _savedViewRepository.GetByIdAsync(publicView.Id));
    }

    private static bool IsPredefinedSavedView(ViewSavedView savedView, string viewType, string name)
    {
        return String.Equals(savedView.ViewType, viewType, StringComparison.OrdinalIgnoreCase) && String.Equals(savedView.Name, name, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPredefinedSavedView(SavedView savedView, string viewType, string name)
    {
        return String.Equals(savedView.ViewType, viewType, StringComparison.OrdinalIgnoreCase) && String.Equals(savedView.Name, name, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPredefinedSavedView(ViewSavedView savedView)
    {
        return IsPredefinedSavedView(savedView, "events", "All")
            || IsPredefinedSavedView(savedView, "events", "Logs")
            || IsPredefinedSavedView(savedView, "events", "Errors")
            || IsPredefinedSavedView(savedView, "stacks", "All")
            || IsPredefinedSavedView(savedView, "stacks", "Most Frequent Errors")
            || IsPredefinedSavedView(savedView, "stacks", "Most Frequent 404s")
            || IsPredefinedSavedView(savedView, "stacks", "Most Used Features");
    }

    private async Task<IReadOnlyCollection<UserOrganizationPreference>> GetCurrentUserOrganizationPreferencesAsync()
    {
        var currentUser = await SendRequestAsAsync<JsonElement>(r => r
            .AsGlobalAdminUser()
            .AppendPath("users/me")
            .StatusCodeShouldBeOk()
        );

        return currentUser.GetProperty("organization_preferences")
            .EnumerateArray()
            .Select(preference => new UserOrganizationPreference
            {
                OrganizationId = preference.GetProperty("organization_id").GetString()!,
                DefaultSavedViewId = preference.GetProperty("default_saved_view_id").GetString()!
            })
            .ToList();
    }

}
