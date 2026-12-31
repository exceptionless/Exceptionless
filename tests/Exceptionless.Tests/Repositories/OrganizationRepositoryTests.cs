using Exceptionless.Core.Billing;
using Exceptionless.Core.Messaging.Models;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Repositories.Queries;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Foundatio.Repositories;
using Foundatio.Repositories.Elasticsearch;
using Foundatio.Repositories.Models;
using Xunit;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace Exceptionless.Tests.Repositories;

public sealed class OrganizationRepositoryTests : IntegrationTestsBase
{
    private readonly InMemoryCacheClient _cache;
    private readonly IOrganizationRepository _repository;
    private readonly BillingPlans _plans;

    public OrganizationRepositoryTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        Log.SetLogLevel<OrganizationRepository>(LogLevel.Trace);
        _cache = GetService<ICacheClient>() as InMemoryCacheClient ?? throw new InvalidOperationException();
        _repository = GetService<IOrganizationRepository>();
        _plans = GetService<BillingPlans>();
    }

    [Fact]
    public async Task CanCreateUpdateRemoveAsync()
    {
        Assert.Equal(0, await _repository.CountAsync());

        var organization = new Organization { Name = "Test Organization", PlanId = _plans.FreePlan.Id };
        Assert.Null(organization.Id);

        await _repository.AddAsync(organization, o => o.ImmediateConsistency());
        Assert.NotNull(organization.Id);

        organization = await _repository.GetByIdAsync(organization.Id);
        Assert.NotNull(organization);

        organization.Name = "New organization";
        await _repository.SaveAsync(organization);
        await _repository.RemoveAsync(organization.Id);
    }

    [Fact]
    public async Task CanAddAndGetByCachedAsync()
    {
        var organization = new Organization { Name = "Test Organization", PlanId = _plans.FreePlan.Id };
        Assert.Null(organization.Id);

        Assert.Equal(0, _cache.Count);
        await _repository.AddAsync(organization, o => o.ImmediateConsistency().Cache());
        Assert.NotNull(organization.Id);
        Assert.Equal(1, _cache.Count);

        await _cache.RemoveAllAsync();
        Assert.Equal(0, _cache.Count);
        await _repository.GetByIdAsync(organization.Id, o => o.Cache());
        Assert.NotNull(organization.Id);
        Assert.Equal(1, _cache.Count);

        await _repository.RemoveAllAsync(o => o.ImmediateConsistency());
        Assert.Equal(0, _cache.Count);
    }

    [Fact]
    public async Task GetByIdAsync_IncludeWithoutIsDeleted_DoesNotReturnOrCacheDeletedOrganization()
    {
        // Arrange
        var organization = new Organization { Name = "Test Organization", PlanId = _plans.FreePlan.Id, IsDeleted = true };
        await _repository.AddAsync(organization, o => o.ImmediateConsistency());

        // Act
        var partialOrganization = await _repository.GetByIdAsync(organization.Id, o => o.Cache().Include(m => m.Name));
        var cachedOrganization = await _repository.GetByIdAsync(organization.Id, o => o.Cache());

        // Assert
        Assert.Null(partialOrganization);
        Assert.Null(cachedOrganization);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetByCriteriaAsync_SearchById_ReturnsMatchingOrganization(bool padCriteria)
    {
        // Arrange
        var organization = new Organization { Name = "Criteria Test Organization", PlanId = _plans.FreePlan.Id };
        await _repository.AddAsync(organization, o => o.ImmediateConsistency());

        // Act
        string criteria = padCriteria ? $"  {organization.Id}  " : organization.Id;
        var results = await _repository.GetByCriteriaAsync(criteria,
            o => o.PageLimit(10), OrganizationSortBy.Newest);

        // Assert
        Assert.Single(results.Documents);
        Assert.Equal(organization.Id, results.Documents.First().Id);
    }

    [Theory]
    [InlineData("NSW Planning Team")]
    [InlineData("NSW")]
    [InlineData("nsw")]
    [InlineData("planning")]
    [InlineData("NSW planning")]
    [InlineData("  NSW  ")]
    public async Task GetByCriteriaAsync_SearchByName_ReturnsMatchingOrganization(string criteria)
    {
        // Arrange
        var organization = new Organization { Name = "NSW Planning Team", PlanId = _plans.FreePlan.Id };
        var unrelatedOrganization = new Organization { Name = "Unrelated Company", PlanId = _plans.FreePlan.Id };
        await _repository.AddAsync([organization, unrelatedOrganization], o => o.ImmediateConsistency());

        // Act
        var results = await _repository.GetByCriteriaAsync(criteria,
            o => o.PageLimit(10), OrganizationSortBy.Newest);

        // Assert
        Assert.Single(results.Documents);
        Assert.Equal(organization.Id, results.Documents.First().Id);
    }

    [Fact]
    public async Task GetByCriteriaAsync_WithSymbolOnlyName_ReturnsMatchingOrganization()
    {
        var organization = new Organization { Name = "+++", PlanId = _plans.FreePlan.Id };
        await _repository.AddAsync(organization, options => options.ImmediateConsistency());

        var results = await _repository.GetByCriteriaAsync(organization.Name,
            options => options.PageLimit(10), OrganizationSortBy.Newest);

        Assert.Equal(organization.Id, Assert.Single(results.Documents).Id);
    }

    [Fact]
    public async Task GetByCriteriaAsync_WithNameAndPlanAndStatusFilters_ReturnsMatchingOrganization()
    {
        var organization = new Organization
        {
            Name = "NSW Planning Team",
            PlanId = _plans.SmallPlan.Id,
            BillingStatus = BillingStatus.Active
        };
        await _repository.AddAsync([
            organization,
            new Organization { Name = "NSW Free", PlanId = _plans.FreePlan.Id, BillingStatus = BillingStatus.Active },
            new Organization { Name = "NSW Past Due", PlanId = _plans.SmallPlan.Id, BillingStatus = BillingStatus.PastDue },
            new Organization { Name = "Unrelated Company", PlanId = _plans.SmallPlan.Id, BillingStatus = BillingStatus.Active }
        ], options => options.ImmediateConsistency());

        var results = await _repository.GetByCriteriaAsync("nsw", options => options.PageLimit(10),
            OrganizationSortBy.Newest, paid: true, suspended: false);

        Assert.Equal(organization.Id, Assert.Single(results.Documents).Id);
    }

    [Fact]
    public async Task GetByFilter_AppFilter_ReturnsOnlyAllowedOrganizations()
    {
        // Arrange
        var organization1 = new Organization { Name = "Allowed Organization", PlanId = _plans.FreePlan.Id };
        var organization2 = new Organization { Name = "Blocked Organization", PlanId = _plans.FreePlan.Id };
        await _repository.AddAsync([organization1, organization2], o => o.ImmediateConsistency());

        // Act
        var results = await _repository.GetByFilterAsync(new AppFilter(organization1), null, null);

        // Assert
        Assert.Single(results.Documents);
        Assert.Equal(organization1.Id, results.Documents.First().Id);
    }

    [Fact]
    public async Task GetByCriteria_PaidFilter_ExcludesFreeOrganizations()
    {
        // Arrange
        var freeOrganization = new Organization { Name = "Free Organization", PlanId = _plans.FreePlan.Id };
        var paidOrganization = new Organization { Name = "Paid Organization", PlanId = _plans.SmallPlan.Id };
        await _repository.AddAsync([freeOrganization, paidOrganization], o => o.ImmediateConsistency());

        // Act
        var paidResults = await _repository.GetByCriteriaAsync(null,
            o => o.PageLimit(10), OrganizationSortBy.Newest, paid: true);
        var freeResults = await _repository.GetByCriteriaAsync(null,
            o => o.PageLimit(10), OrganizationSortBy.Newest, paid: false);

        // Assert
        Assert.All(paidResults.Documents, d => Assert.NotEqual(_plans.FreePlan.Id, d.PlanId));
        Assert.All(freeResults.Documents, d => Assert.Equal(_plans.FreePlan.Id, d.PlanId));
    }

    [Fact]
    public async Task GetByCriteria_SuspendedFilter_ReturnsExpectedOrganizations()
    {
        // Arrange
        var activeOrganization = new Organization { Name = "Active Organization", PlanId = _plans.FreePlan.Id, BillingStatus = BillingStatus.Active };
        var trialingOrganization = new Organization { Name = "Trialing Organization", PlanId = _plans.FreePlan.Id, BillingStatus = BillingStatus.Trialing };
        var canceledOrganization = new Organization { Name = "Canceled Organization", PlanId = _plans.FreePlan.Id, BillingStatus = BillingStatus.Canceled };
        var pastDueOrganization = new Organization { Name = "Past Due Organization", PlanId = _plans.FreePlan.Id, BillingStatus = BillingStatus.PastDue };
        var unpaidOrganization = new Organization { Name = "Unpaid Organization", PlanId = _plans.FreePlan.Id, BillingStatus = BillingStatus.Unpaid };
        var manuallySuspendedOrganization = new Organization
        {
            Name = "Manual Suspension Organization",
            PlanId = _plans.FreePlan.Id,
            BillingStatus = BillingStatus.Active,
            IsSuspended = true,
            SuspensionCode = SuspensionCode.Abuse,
            SuspensionDate = DateTime.UtcNow,
            SuspendedByUserId = TestConstants.UserId
        };
        await _repository.AddAsync([
            activeOrganization,
            trialingOrganization,
            canceledOrganization,
            pastDueOrganization,
            unpaidOrganization,
            manuallySuspendedOrganization
        ], o => o.ImmediateConsistency());

        // Act
        var suspendedResults = await _repository.GetByCriteriaAsync(null,
            o => o.PageLimit(10), OrganizationSortBy.Newest, suspended: true);
        var activeResults = await _repository.GetByCriteriaAsync(null,
            o => o.PageLimit(10), OrganizationSortBy.Newest, suspended: false);

        // Assert
        Assert.Contains(suspendedResults.Documents, o => String.Equals(o.Id, pastDueOrganization.Id, StringComparison.Ordinal));
        Assert.Contains(suspendedResults.Documents, o => String.Equals(o.Id, unpaidOrganization.Id, StringComparison.Ordinal));
        Assert.Contains(suspendedResults.Documents, o => String.Equals(o.Id, manuallySuspendedOrganization.Id, StringComparison.Ordinal));
        Assert.DoesNotContain(suspendedResults.Documents, o => String.Equals(o.Id, activeOrganization.Id, StringComparison.Ordinal));
        Assert.DoesNotContain(suspendedResults.Documents, o => String.Equals(o.Id, trialingOrganization.Id, StringComparison.Ordinal));
        Assert.DoesNotContain(suspendedResults.Documents, o => String.Equals(o.Id, canceledOrganization.Id, StringComparison.Ordinal));

        Assert.Contains(activeResults.Documents, o => String.Equals(o.Id, activeOrganization.Id, StringComparison.Ordinal));
        Assert.Contains(activeResults.Documents, o => String.Equals(o.Id, trialingOrganization.Id, StringComparison.Ordinal));
        Assert.Contains(activeResults.Documents, o => String.Equals(o.Id, canceledOrganization.Id, StringComparison.Ordinal));
        Assert.DoesNotContain(activeResults.Documents, o => String.Equals(o.Id, pastDueOrganization.Id, StringComparison.Ordinal));
        Assert.DoesNotContain(activeResults.Documents, o => String.Equals(o.Id, unpaidOrganization.Id, StringComparison.Ordinal));
        Assert.DoesNotContain(activeResults.Documents, o => String.Equals(o.Id, manuallySuspendedOrganization.Id, StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetByCriteria_SortByName_ReturnsSortedResults()
    {
        // Arrange
        var organizationC = new Organization { Name = "Charlie Organization", PlanId = _plans.FreePlan.Id };
        var organizationA = new Organization { Name = "Alpha Organization", PlanId = _plans.FreePlan.Id };
        var organizationB = new Organization { Name = "Bravo Organization", PlanId = _plans.FreePlan.Id };
        await _repository.AddAsync([organizationC, organizationA, organizationB], o => o.ImmediateConsistency());

        // Act
        var results = await _repository.GetByCriteriaAsync(null,
            o => o.PageLimit(10), OrganizationSortBy.Alphabetical);

        // Assert
        var names = results.Documents.Select(d => d.Name).ToList();
        Assert.Equal(names.OrderBy(n => n), names);
    }

    [Theory]
    [InlineData(null, "billing_name", "Acme", "billing_name", "Acme")]
    [InlineData("Billing_Name", "billing_name", "Acme", "Billing_Name", "Acme")]
    [InlineData("Billing_Name", "billing_name", null, null, null)]
    [InlineData("other", "billing_name", null, "other", "Original")]
    public async Task SetDataAsync_WithStaleOrganization_ChangesOnlyMatchingKey(string? storedKey, string key, string? value, string? expectedKey, string? expectedValue)
    {
        // Arrange
        var organization = new Organization { Name = "Original name", PlanId = _plans.FreePlan.Id };
        if (storedKey is not null)
            organization.Data = new DataDictionary { [storedKey] = "Original" };
        await _repository.AddAsync(organization, o => o.ImmediateConsistency());
        var staleOrganization = await _repository.GetByIdAsync(organization.Id, o => o.Cache(false));
        Assert.NotNull(staleOrganization);
        organization.Name = "New name";
        await _repository.SaveAsync(organization, o => o.ImmediateConsistency().Cache());

        // Act
        await _repository.SetDataAsync(staleOrganization, key, value);

        // Assert
        var stored = await _repository.GetByIdAsync(organization.Id, o => o.Cache(false));
        var cached = await _repository.GetByIdAsync(organization.Id, o => o.Cache());
        Assert.All([stored, cached], actual =>
        {
            Assert.NotNull(actual);
            Assert.Equal("New name", actual.Name);
            if (expectedKey is null)
            {
                Assert.Empty(actual.Data ?? []);
                return;
            }

            var item = Assert.Single(actual.Data ?? []);
            Assert.Equal(expectedKey, item.Key);
            Assert.Equal(expectedValue, item.Value);
        });
    }

    [Theory]
    [InlineData("000000000000000000000001", null, true)]
    [InlineData("000000000000000000000002", "000000000000000000000002", false)]
    public async Task ClearDefaultSavedViewAsync_OrganizationChangedAfterLoad_ClearsOnlyTheGivenView(string storedDefaultId, string? expectedDefaultId, bool isCleared)
    {
        // Arrange
        const string deletedViewId = "000000000000000000000001";
        var loaded = await _repository.AddAsync(new Organization { Name = "Test Organization", PlanId = _plans.FreePlan.Id, DefaultSavedViewId = deletedViewId }, o => o.ImmediateConsistency().Cache());
        await _repository.PatchAsync(loaded.Id, new PartialPatch(new { name = "Renamed", default_saved_view_id = storedDefaultId }), o => o.ImmediateConsistency());

        var messages = new List<ExtendedEntityChanged>();
        var repository = Assert.IsAssignableFrom<ElasticRepositoryBase<Organization>>(_repository);
        using var handler = repository.BeforePublishEntityChanged.AddSyncHandler((_, args) => messages.Add(ExtendedEntityChanged.Create(args.Message, false)));

        // Act
        bool result = await _repository.ClearDefaultSavedViewAsync(loaded, [deletedViewId]);

        // Assert
        Assert.Equal(isCleared, result);
        var stored = await _repository.GetByIdAsync(loaded.Id, o => o.Cache());
        Assert.NotNull(stored);
        Assert.Equal("Renamed", stored.Name);
        Assert.Equal(expectedDefaultId, stored.DefaultSavedViewId);

        // The web socket broker drops entity changes without an organization id.
        Assert.Equal(isCleared ? [loaded.Id] : [], messages.Select(message => message.OrganizationId));
    }

    [Theory]
    [InlineData("000000000000000000000002")]
    [InlineData(null)]
    public async Task SetDefaultSavedViewAsync_OrganizationChangedAfterLoad_ChangesOnlyTheDefault(string? savedViewId)
    {
        // Arrange
        var organization = await _repository.AddAsync(new Organization { Name = "Test Organization", PlanId = _plans.FreePlan.Id, DefaultSavedViewId = "000000000000000000000001" }, o => o.ImmediateConsistency().Cache());
        await _repository.PatchAsync(organization.Id, new PartialPatch(new { name = "Renamed" }), o => o.ImmediateConsistency());

        // Act
        bool result = await _repository.SetDefaultSavedViewAsync(organization, savedViewId);

        // Assert
        Assert.True(result);
        var stored = await _repository.GetByIdAsync(organization.Id, o => o.Cache());
        Assert.NotNull(stored);
        Assert.Equal("Renamed", stored.Name);
        Assert.Equal(savedViewId, stored.DefaultSavedViewId);
    }

    [Fact]
    public async Task GetBillingPlanStatsAsync_MoreOrganizationsThanOnePage_CountsEveryOrganization()
    {
        // Arrange
        int trialCount = OrganizationRepository.BillingPlanStatsPageLimit + 1;
        var utcNow = TimeProvider.GetUtcNow().UtcDateTime;
        var organizations = Enumerable.Range(0, trialCount).Select(index => new Organization
        {
            Name = $"Trial Organization {index}",
            PlanId = _plans.TrialPlan.Id,
            PlanName = _plans.TrialPlan.Name,
            PlanDescription = _plans.TrialPlan.Description,
            HasPremiumFeatures = true,
            TrialEndsUtc = utcNow.AddDays(3)
        }).ToList();
        organizations.Add(new Organization { Name = "Expired Trial", PlanId = _plans.FreePlan.Id, PlanName = "Free", PlanDescription = "Free", TrialEndsUtc = utcNow.AddDays(-1) });
        await _repository.AddAsync(organizations, o => o.ImmediateConsistency());

        // Act
        var stats = await _repository.GetBillingPlanStatsAsync();

        // Assert
        Assert.Equal(trialCount, stats.TrialAccounts);
        Assert.Equal(1, stats.ExpiredTrialAccounts);
        Assert.Equal(0, stats.PaidAccounts);
    }
}
