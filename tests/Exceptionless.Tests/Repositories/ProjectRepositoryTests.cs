using Exceptionless.Core.Billing;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Repositories.Queries;
using Exceptionless.Core.Stacking;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Foundatio.Repositories;
using Foundatio.Repositories.Models;
using Foundatio.Repositories.Utility;
using Foundatio.Serializer;
using Xunit;

namespace Exceptionless.Tests.Repositories;

public sealed class ProjectRepositoryTests : IntegrationTestsBase
{
    private readonly ICacheClient _cache;
    private readonly OrganizationData _organizationData;
    private readonly ProjectData _projectData;
    private readonly IProjectRepository _repository;
    private readonly ITextSerializer _serializer;

    public ProjectRepositoryTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _organizationData = GetService<OrganizationData>();
        _projectData = GetService<ProjectData>();
        _cache = GetService<ICacheClient>();
        _repository = GetService<IProjectRepository>();
        _serializer = GetService<ITextSerializer>();
    }

    [Fact]
    public async Task AddAsync_WithoutStackingVersion_StartsOnTheLatestVersion()
    {
        // Arrange
        var project = _projectData.GenerateSampleProject();
        project.StackingVersion = null;
        var legacy = _projectData.GenerateProject(generateId: true, organizationId: project.OrganizationId);
        legacy.StackingVersion = StackingVersions.Legacy;

        // Act
        await _repository.AddAsync([project, legacy], o => o.ImmediateConsistency());

        // Assert
        Assert.Equal(StackingVersions.Latest, (await _repository.GetByIdAsync(project.Id))!.StackingVersion);
        Assert.Equal(StackingVersions.Legacy, (await _repository.GetByIdAsync(legacy.Id))!.StackingVersion);
    }

    [Fact]
    public async Task SetStackingSettingsAsync_RulesChange_SavesTheNewAndPreviousSettings()
    {
        // Arrange
        var project = _projectData.GenerateSampleProject();
        project.StackingVersion = StackingVersions.Platform;
        project.StackingRules = "type:A -> split a";
        project.DisabledStackingRules = ["dotnet/efcore"];
        project.Data!["UserNamespaces"] = "Acme.Orders";
        await _repository.AddAsync(project, o => o.ImmediateConsistency());
        var utcNow = TimeProvider.GetUtcNow().UtcDateTime;

        // Act
        bool modified = await _repository.SetStackingSettingsAsync(project, version: null, "type:B -> split b", disabledRules: []);

        // Assert
        Assert.True(modified);
        var saved = await _repository.GetByIdAsync(project.Id, o => o.Cache(false));
        Assert.NotNull(saved);
        Assert.Equal("type:B -> split b", saved.StackingRules);
        Assert.Null(saved.DisabledStackingRules);
        var previous = Assert.Single(saved.PreviousStackingSettings!);
        Assert.Equal("type:A -> split a", previous.Rules);
        Assert.Equal(["dotnet/efcore"], previous.DisabledRules);
        Assert.Equal("Acme.Orders", previous.UserNamespaces);
        Assert.Equal(utcNow, previous.ReplacedUtc, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task SetStackingSettingsAsync_VersionUpgrade_KeepsNoPreviousSettings()
    {
        // Arrange
        var project = _projectData.GenerateSampleProject();
        project.StackingVersion = StackingVersions.Legacy;
        await _repository.AddAsync(project, o => o.ImmediateConsistency());

        // Act
        await _repository.SetStackingSettingsAsync(project, StackingVersions.Platform, "type:B -> split b");

        // Assert
        var saved = await _repository.GetByIdAsync(project.Id, o => o.Cache(false));
        Assert.Equal(StackingVersions.Platform, saved?.StackingVersion);
        Assert.NotNull(saved?.StackingVersionChangedUtc);
        Assert.Null(saved.PreviousStackingSettings);
    }

    [Fact]
    public async Task IncrementNextSummaryEndOfDayTicksAsync()
    {
        Assert.Equal(0, await _repository.CountAsync());

        var project = await _repository.AddAsync(_projectData.GenerateSampleProject(), o => o.ImmediateConsistency());
        Assert.NotNull(project.Id);
        Assert.Equal(1, await _repository.CountAsync());
        Assert.Equal(1, await _repository.GetCountByOrganizationIdAsync(project.OrganizationId));

        await _repository.IncrementNextSummaryEndOfDayTicksAsync(new[] { project });
        await RefreshDataAsync();

        var updatedProject = await _repository.GetByIdAsync(project.Id);
        Assert.NotNull(updatedProject);
        // TODO: Modified date isn't currently updated in the update scripts.
        //Assert.NotEqual(project.ModifiedUtc, updatedProject.ModifiedUtc);
        Assert.Equal(project.NextSummaryEndOfDayTicks + TimeSpan.TicksPerDay, updatedProject.NextSummaryEndOfDayTicks);

        Assert.Equal(1, await _repository.CountAsync());
        Assert.Equal(1, await _repository.GetCountByOrganizationIdAsync(project.OrganizationId));

        var project2 = await _repository.AddAsync(_projectData.GenerateProject(organizationId: project.OrganizationId), o => o.ImmediateConsistency());
        Assert.NotNull(project2.Id);

        Assert.Equal(2, await _repository.CountAsync());
        Assert.Equal(2, await _repository.GetCountByOrganizationIdAsync(project.OrganizationId));

        await _repository.RemoveAsync(project2, o => o.Notifications(false).ImmediateConsistency());
        Assert.Equal(1, await _repository.CountAsync());
        Assert.Equal(1, await _repository.GetCountByOrganizationIdAsync(project.OrganizationId));
    }

    [Fact]
    public async Task EnvironmentEdits_FromTheSameStaleCopy_KeepEveryEdit()
    {
        // Arrange
        var stale = await _repository.AddAsync(_projectData.GenerateSampleProject(), o => o.ImmediateConsistency());
        var utcNow = DateTime.UtcNow;

        // Act
        bool[] results =
        [
            await _repository.AddEnvironmentAsync(stale, new ProjectEnvironment { Name = "Production", Notify = true, CreatedUtc = utcNow }),
            await _repository.AddEnvironmentAsync(stale, new ProjectEnvironment { Name = "Staging", Notify = true, CreatedUtc = utcNow }),
            await _repository.AddEnvironmentAsync(stale, new ProjectEnvironment { Name = "production", Notify = false, CreatedUtc = utcNow }),
            await _repository.SetEnvironmentNotifyAsync(stale, "STAGING", false),
            await _repository.SetEnvironmentSettingsAsync(stale, discardUnlistedEnvironments: true, discardEventsWithoutEnvironment: null, notifyOtherEnvironments: false),
            await _repository.SetEnvironmentSettingsAsync(stale, null, null, null),
            await _repository.RemoveEnvironmentAsync(stale, "staging"),
            await _repository.RemoveEnvironmentAsync(stale, "staging")
        ];

        // Assert
        // A duplicate name, an empty settings change and removing a missing name change nothing.
        Assert.Equal([true, true, false, true, true, false, true, false], results);
        var saved = await _repository.GetByIdAsync(stale.Id, o => o.Cache());
        Assert.NotNull(saved);
        var environment = Assert.Single(saved.Environments);
        Assert.Equal("Production", environment.Name);
        Assert.True(environment.Notify);
        Assert.True(saved.DiscardUnlistedEnvironments);
        Assert.False(saved.DiscardEventsWithoutEnvironment);
        Assert.False(saved.NotifyOtherEnvironments);
    }

    [Fact]
    public async Task GetByOrganizationIdsAsync()
    {
        var project1 = await _repository.AddAsync(_projectData.GenerateProject(id: TestConstants.ProjectId, organizationId: TestConstants.OrganizationId, name: "One"), o => o.ImmediateConsistency());
        var project2 = await _repository.AddAsync(_projectData.GenerateProject(id: TestConstants.SuspendedProjectId, organizationId: TestConstants.OrganizationId, name: "Two"), o => o.ImmediateConsistency());

        var results = await _repository.GetByOrganizationIdsAsync(new[] { project1.OrganizationId, TestConstants.OrganizationId2 });
        Assert.NotNull(results);
        Assert.Equal(2, results.Documents.Count);

        results = await _repository.GetByOrganizationIdsAsync(new[] { project1.OrganizationId });
        Assert.NotNull(results);
        Assert.Equal(2, results.Documents.Count);

        results = await _repository.GetByOrganizationIdsAsync(new[] { TestConstants.OrganizationId2 });
        Assert.NotNull(results);
        Assert.Empty(results.Documents);

        await _repository.RemoveAsync(project2.Id, o => o.Notifications(false).ImmediateConsistency());
        results = await _repository.GetByOrganizationIdsAsync(new[] { project1.OrganizationId });
        Assert.NotNull(results);
        Assert.Single(results.Documents);
        await _repository.RemoveAllAsync(o => o.Notifications(false));
    }

    [Fact]
    public async Task GetCountsByOrganizationIdsAsync_ManyOrganizations_ReturnsCountOfEach()
    {
        // Arrange
        // An aggregation returns 10 groups by default, so use more organizations than that.
        string[] organizationIds = Enumerable.Range(0, 11).Select(_ => ObjectId.GenerateNewId().ToString()).ToArray();
        string organizationIdWithoutProjects = ObjectId.GenerateNewId().ToString();
        string otherOrganizationId = ObjectId.GenerateNewId().ToString();
        await _repository.AddAsync(
            organizationIds.Append(organizationIds[0]).Append(otherOrganizationId)
                .Select(id => _projectData.GenerateProject(generateId: true, organizationId: id))
                .ToList(),
            o => o.ImmediateConsistency());

        // Act
        var counts = await _repository.GetCountsByOrganizationIdsAsync([.. organizationIds, organizationIdWithoutProjects]);

        // Assert
        Assert.Equal(organizationIds.ToDictionary(id => id, id => String.Equals(id, organizationIds[0], StringComparison.Ordinal) ? 2L : 1L), counts);
    }

    [Fact]
    public async Task GetCountsByOrganizationIdsAsync_NoOrganizations_ReturnsEmpty()
    {
        // Arrange
        await _repository.AddAsync(_projectData.GenerateSampleProject(), o => o.ImmediateConsistency());

        // Act
        var counts = await _repository.GetCountsByOrganizationIdsAsync([]);

        // Assert
        Assert.Empty(counts);
    }

    [Fact]
    public async Task GetByFilterAsyncAsync()
    {
        var organizations = _organizationData.GenerateSampleOrganizations(GetService<BillingManager>(), GetService<BillingPlans>());
        var organization1 = organizations.Single(o => String.Equals(o.Id, TestConstants.OrganizationId));
        var organization2 = organizations.Single(o => String.Equals(o.Id, TestConstants.OrganizationId2));

        var project1 = await _repository.AddAsync(_projectData.GenerateProject(id: TestConstants.ProjectId, organizationId: organization1.Id, name: "One"), o => o.ImmediateConsistency());
        var project2 = await _repository.AddAsync(_projectData.GenerateProject(id: TestConstants.SuspendedProjectId, organizationId: organization1.Id, name: "Two"), o => o.ImmediateConsistency());

        var results = await _repository.GetByFilterAsync(new AppFilter(organizations), null, null);
        Assert.NotNull(results);
        Assert.Equal(2, results.Documents.Count);

        results = await _repository.GetByFilterAsync(new AppFilter(organization1), null, null);
        Assert.NotNull(results);
        Assert.Equal(2, results.Documents.Count);

        results = await _repository.GetByFilterAsync(new AppFilter(organization2), null, null);
        Assert.NotNull(results);
        Assert.Empty(results.Documents);

        results = await _repository.GetByFilterAsync(new AppFilter(organization1), "name:one", null);
        Assert.NotNull(results);
        Assert.Single(results.Documents);
        Assert.Equal(project1.Name, results.Documents.Single().Name);

        await _repository.RemoveAsync(project2.Id, o => o.Notifications(false).ImmediateConsistency());
        results = await _repository.GetByFilterAsync(new AppFilter(organization1), null, null);
        Assert.NotNull(results);
        Assert.Single(results.Documents);
        await _repository.RemoveAllAsync(o => o.Notifications(false));
    }

    [Fact]
    public async Task CanRoundTripWithCaching()
    {
        var token = new SlackToken
        {
            AccessToken = "MY KEY",
            IncomingWebhook = new SlackToken.IncomingWebHook
            {
                Url = "MY Url"
            }
        };

        var project = _projectData.GenerateSampleProject();
        project.Data ??= new DataDictionary();
        project.Data[Project.KnownDataKeys.SlackToken] = token;

        await _repository.AddAsync(project, o => o.ImmediateConsistency());
        var actual = await _repository.GetByIdAsync(project.Id, o => o.Cache());
        Assert.NotNull(actual);
        Assert.Equal(project.Name, actual.Name);

        var actualToken = actual.GetSlackToken(_serializer);
        Assert.Equal(token.AccessToken, actualToken?.AccessToken);

        var actualCache = await _cache.GetAsync<ICollection<FindHit<Project>>>("Project:" + project.Id);
        Assert.True(actualCache.HasValue);
        Assert.NotNull(actualCache.Value);
        var cachedDocs = actualCache.Value;
        var cachedDoc = cachedDocs.Single();
        Assert.NotNull(cachedDoc.Document);
        Assert.Equal(project.Name, cachedDoc.Document.Name);
        var actualCacheToken = actual.GetSlackToken(_serializer);
        Assert.Equal(token.AccessToken, actualCacheToken?.AccessToken);
    }

    [Fact]
    public async Task GetByNextSummaryNotificationOffset_FilterExpression_FiltersCorrectly()
    {
        // Arrange
        var pastProject = _projectData.GenerateProject(generateId: true,
            organizationId: TestConstants.OrganizationId, name: "Past Project",
            nextSummaryEndOfDayTicks: DateTime.UtcNow.AddDays(-2).Ticks);

        var futureProject = _projectData.GenerateProject(generateId: true,
            organizationId: TestConstants.OrganizationId, name: "Future Project",
            nextSummaryEndOfDayTicks: DateTime.UtcNow.AddDays(2).Ticks);

        await _repository.AddAsync([pastProject, futureProject], o => o.ImmediateConsistency());

        // Act — with hourToSendNotificationsAfterUtcMidnight=0, threshold is current time
        var results = await _repository.GetByNextSummaryNotificationOffsetAsync(0, limit: 50);

        // Assert — pastProject should be returned (ticks < threshold), futureProject should not
        Assert.Contains(results.Documents, p => String.Equals(p.Id, pastProject.Id, StringComparison.Ordinal));
        Assert.DoesNotContain(results.Documents, p => String.Equals(p.Id, futureProject.Id, StringComparison.Ordinal));
    }
}
