using System.Net;
using Exceptionless.Core;
using Exceptionless.Core.Authorization;
using Exceptionless.Core.Billing;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Billing;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Exceptionless.Core.Utility;
using Exceptionless.DateTimeExtensions;
using Exceptionless.Tests.Extensions;
using Exceptionless.Tests.Utility;
using Exceptionless.Web.Api.Infrastructure;
using Exceptionless.Web.Models;
using Exceptionless.Web.Utility;
using FluentRest;
using Foundatio.Caching;
using Foundatio.Repositories;
using Foundatio.Repositories.Utility;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using Stripe;
using Xunit;
using WebInvoice = Exceptionless.Web.Models.Invoice;

namespace Exceptionless.Tests.Api.Endpoints;

public sealed class OrganizationEndpointTests : IntegrationTestsBase
{
    private readonly IOrganizationRepository _organizationRepository;
    private readonly IProjectRepository _projectRepository;
    private readonly IUserRepository _userRepository;
    private readonly BillingManager _billingManager;
    private readonly BillingPlans _plans;
    private readonly AppOptions _options;
    private FakeStripeBillingClient StripeBillingClient => (FakeStripeBillingClient)GetService<IStripeBillingClient>();

    public OrganizationEndpointTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _organizationRepository = GetService<IOrganizationRepository>();
        _projectRepository = GetService<IProjectRepository>();
        _userRepository = GetService<IUserRepository>();
        _billingManager = GetService<BillingManager>();
        _plans = GetService<BillingPlans>();
        _options = GetService<AppOptions>();
    }

    protected override void RegisterServices(IServiceCollection services)
    {
        base.RegisterServices(services);
        services.ReplaceSingleton<IStripeBillingClient, FakeStripeBillingClient>();
    }

    private async Task WithBillingEnabledAsync(Func<Task> action)
    {
        string? originalStripeApiKey = _options.StripeOptions.StripeApiKey;

        _options.StripeOptions.StripeApiKey = "sk_test_local";
        try
        {
            await action();
        }
        finally
        {
            _options.StripeOptions.StripeApiKey = originalStripeApiKey;
        }
    }

    private async Task<T> WithBillingEnabledAsync<T>(Func<Task<T>> action)
    {
        string? originalStripeApiKey = _options.StripeOptions.StripeApiKey;

        _options.StripeOptions.StripeApiKey = "sk_test_local";
        try
        {
            return await action();
        }
        finally
        {
            _options.StripeOptions.StripeApiKey = originalStripeApiKey;
        }
    }

    protected override async Task ResetDataAsync()
    {
        await base.ResetDataAsync();
        StripeBillingClient.Reset();
        var service = GetService<SampleDataService>();
        await service.CreateDataAsync();
    }

    [Theory]
    [InlineData("ApiSurfaceKey")]
    [InlineData("APISURFACEKEY")]
    public async Task DeleteDataAsync_WithExistingKey_RemovesDataKey(string key)
    {
        // Arrange
        await SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .Post()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "data", "ApiSurfaceKey")
            .Content(new ValueFromBody<string>("ApiSurfaceValue"))
            .StatusCodeShouldBeOk()
        );

        // Act
        await SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .Delete()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "data", key)
            .StatusCodeShouldBeOk()
        );

        // Assert
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(organization);
        Assert.False(organization.Data?.ContainsKey("ApiSurfaceKey") ?? false);
    }

    [Fact]
    public async Task DeleteDataAsync_WithMissingKey_DoesNotUpdateOrganization()
    {
        // Arrange
        var original = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(original);
        original.Data = new DataDictionary { ["ApiSurfaceKey"] = "ApiSurfaceValue" };
        original = await _organizationRepository.SaveAsync(original, o => o.Cache());
        TimeProvider.Advance(TimeSpan.FromMinutes(1));

        // Act
        await SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .Delete()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "data", "MissingKey")
            .StatusCodeShouldBeOk()
        );

        // Assert
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID, o => o.Cache(false));
        Assert.NotNull(organization);
        Assert.Equal(original.UpdatedUtc, organization.UpdatedUtc);
        Assert.Equal("ApiSurfaceKey", Assert.Single(organization.Data ?? []).Key);
    }

    [Fact]
    public async Task DeleteIconAsync_WithExistingIcon_RemovesIcon()
    {
        // Arrange
        using var content = CreateProfileImageContent();
        var organization = await SendRequestAsAsync<ViewOrganization>(r => r
            .AsGlobalAdminUser()
            .Post()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "icon")
            .Content(content)
            .StatusCodeShouldBeOk()
        );
        Assert.NotNull(organization);
        Assert.NotNull(organization.IconUrl);

        // Act
        var updatedOrganization = await SendRequestAsAsync<ViewOrganization>(r => r
            .AsGlobalAdminUser()
            .Delete()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "icon")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(updatedOrganization);
        Assert.Null(updatedOrganization.IconUrl);

        var storedOrganization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(storedOrganization);
        Assert.Null(storedOrganization.IconFileName);
    }

    [Fact]
    public async Task GetForAdminsAsync_AsGlobalAdmin_ReturnsOrganizations()
    {
        // Arrange
        string expectedOrganizationId = SampleDataService.TEST_ORG_ID;

        // Act
        var organizations = await SendRequestAsAsync<IReadOnlyCollection<ViewOrganization>>(r => r
            .AsGlobalAdminUser()
            .AppendPaths("admin", "organizations")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(organizations);
        Assert.Contains(organizations, organization => organization.Id == expectedOrganizationId);
    }

    [Theory]
    [InlineData("NSW")]
    [InlineData("nsw")]
    [InlineData("  NSW  ")]
    public async Task GetForAdminsAsync_WithNameCriteria_ReturnsMatchingOrganization(string criteria)
    {
        var organization = new Organization { Name = "NSW Planning Team", PlanId = _plans.FreePlan.Id };
        await _organizationRepository.AddAsync(organization, options => options.ImmediateConsistency());

        var organizations = await SendRequestAsAsync<IReadOnlyCollection<ViewOrganization>>(request => request
            .AsGlobalAdminUser()
            .AppendPaths("admin", "organizations")
            .QueryString("criteria", criteria)
            .StatusCodeShouldBeOk());

        Assert.NotNull(organizations);
        Assert.Equal(organization.Id, Assert.Single(organizations).Id);
    }

    [Fact]
    public async Task GetIconAsync_WithExistingIcon_ReturnsImage()
    {
        // Arrange
        using var content = CreateProfileImageContent();
        var organization = await SendRequestAsAsync<ViewOrganization>(r => r
            .AsGlobalAdminUser()
            .Post()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "icon")
            .Content(content)
            .StatusCodeShouldBeOk()
        );
        Assert.NotNull(organization);
        Assert.NotNull(organization.IconUrl);
        string iconPath = organization.IconUrl.TrimStart('/');

        // Act
        var response = await SendRequestAsync(r => r
            .BaseUri(_server.BaseAddress)
            .AppendPath(iconPath)
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.Public);
        Assert.Equal(TimeSpan.FromDays(365), response.Headers.CacheControl?.MaxAge);
    }

    [Fact]
    public async Task PlanStatsAsync_AsGlobalAdmin_ReturnsPlanStats()
    {
        // Arrange
        const string path = "stats";

        // Act
        var stats = await SendRequestAsAsync<BillingPlanStats>(r => r
            .AsGlobalAdminUser()
            .AppendPaths("admin", "organizations", path)
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(stats);
    }

    [Fact]
    public async Task PostDataAsync_WithDifferentKeyCasing_ReplacesExistingValue()
    {
        // Arrange
        await SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .Post()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "data", "ApiSurfaceKey")
            .Content(new ValueFromBody<string>("Original"))
            .StatusCodeShouldBeOk()
        );

        // Act
        await SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .Post()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "data", " APISURFACEKEY ")
            .Content(new ValueFromBody<string>(" Replaced "))
            .StatusCodeShouldBeOk()
        );

        // Assert
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID, o => o.Cache(false));
        var item = Assert.Single(organization?.Data ?? []);
        Assert.Equal("ApiSurfaceKey", item.Key);
        Assert.Equal("Replaced", item.Value);
    }

    [Theory]
    [InlineData(" ", "ApiSurfaceValue")]
    [InlineData("-ApiSurfaceKey", "ApiSurfaceValue")]
    [InlineData("ApiSurfaceKey", " ")]
    [InlineData("ApiSurfaceKey", null)]
    public async Task PostDataAsync_WithInvalidKeyOrValue_ReturnsBadRequest(string key, string? value)
    {
        // Arrange
        var content = new ValueFromBody<string?>(value);

        // Act
        await SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .Post()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "data", key)
            .Content(content)
            .StatusCodeShouldBeBadRequest()
        );

        // Assert
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID, o => o.Cache(false));
        Assert.NotNull(organization);
        Assert.Empty(organization.Data ?? []);
    }

    [Theory]
    [InlineData(false, false, HttpStatusCode.NotFound)]
    [InlineData(false, true, HttpStatusCode.NotFound)]
    [InlineData(true, false, HttpStatusCode.Forbidden)]
    [InlineData(true, true, HttpStatusCode.Forbidden)]
    public async Task SetDataAsync_WithoutOrganizationAccess_DoesNotChangeData(bool useProjectKey, bool isDelete, HttpStatusCode expectedStatus)
    {
        // Arrange
        const string key = "ApiSurfaceKey";
        await SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .Post()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "data", key)
            .Content(new ValueFromBody<string>("Original"))
            .StatusCodeShouldBeOk()
        );

        // Act
        await SendRequestAsync(r =>
        {
            r = useProjectKey ? r.AsTestOrganizationClientUser() : r.AsFreeOrganizationUser();
            r = isDelete ? r.Delete() : r.Post().Content(new ValueFromBody<string>("Other"));
            r.AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "data", key).ExpectedStatus(expectedStatus);
        });

        // Assert
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID, o => o.Cache(false));
        Assert.Equal("Original", organization?.Data?.GetValueOrDefault(key));
    }

    [Fact]
    public async Task PostDataAsync_WithValidKey_PersistsDataKey()
    {
        // Arrange
        const string key = "ApiSurfaceKey";
        const string value = "ApiSurfaceValue";

        // Act
        await SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .Post()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "data", key)
            .Content(new ValueFromBody<string>(value))
            .StatusCodeShouldBeOk()
        );

        // Assert
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(organization);
        Assert.NotNull(organization.Data);
        Assert.True(organization.Data.TryGetValue(key, out object? savedValue));
        Assert.Equal(value, savedValue);
    }

    private async Task SetStripeCustomerIdAsync(string organizationId, string stripeCustomerId)
    {
        var organization = await _organizationRepository.GetByIdAsync(organizationId);
        Assert.NotNull(organization);

        organization.StripeCustomerId = stripeCustomerId;
        await _organizationRepository.SaveAsync(organization, o => o.ImmediateConsistency().Cache());
    }

    private async Task SetPlanAndStripeCustomerIdAsync(string organizationId, string planId, string stripeCustomerId)
    {
        var organization = await _organizationRepository.GetByIdAsync(organizationId);
        Assert.NotNull(organization);

        var user = await _userRepository.GetByEmailAddressAsync(SampleDataService.FREE_USER_EMAIL);
        Assert.NotNull(user);

        var plan = _billingManager.GetBillingPlan(planId);
        Assert.NotNull(plan);

        _billingManager.ApplyBillingPlan(organization, plan, user);
        organization.StripeCustomerId = stripeCustomerId;
        organization.CardLast4 = "4242";
        organization.SubscribeDate = TimeProvider.GetUtcNow().UtcDateTime;
        organization.BillingStatus = BillingStatus.Active;
        await _organizationRepository.SaveAsync(organization, o => o.ImmediateConsistency().Cache().Originals());
    }

    private Stripe.Invoice CreateStripeInvoice(string id, string customerId, DateTime createdUtc)
    {
        var periodEndUtc = createdUtc.AddMonths(1);
        return new Stripe.Invoice
        {
            Id = id,
            CustomerId = customerId,
            Created = createdUtc,
            Status = "paid",
            Total = 1500,
            Subtotal = 1500,
            PeriodStart = createdUtc,
            PeriodEnd = periodEndUtc,
            Lines = new StripeList<Stripe.InvoiceLineItem>
            {
                Data =
                [
                    new Stripe.InvoiceLineItem
                    {
                        Amount = 1500,
                        Description = "Small plan",
                        Period = new InvoiceLineItemPeriod { Start = createdUtc, End = periodEndUtc },
                        Pricing = new InvoiceLineItemPricing
                        {
                            PriceDetails = new InvoiceLineItemPricingPriceDetails { PriceId = _plans.SmallPlan.Id }
                        }
                    }
                ]
            }
        };
    }

    private static Subscription CreateStripeSubscription(
        string id,
        string itemId,
        DateTime? canceledAtUtc = null,
        string? latestInvoiceId = null,
        string? status = null,
        string? priceId = null,
        DateTime? createdUtc = null)
        => new()
        {
            Id = id,
            CanceledAt = canceledAtUtc,
            Created = createdUtc ?? DateTime.MinValue,
            LatestInvoiceId = latestInvoiceId,
            Status = status,
            Items = new StripeList<SubscriptionItem>
            {
                Data =
                [
                    new SubscriptionItem
                    {
                        Id = itemId,
                        Price = priceId is null ? null : new Price { Id = priceId }
                    }
                ]
            }
        };

    private static Stripe.Invoice CreatePendingSubscriptionCreditInvoice(string id, string customerId, string subscriptionId)
        => new()
        {
            Id = id,
            CustomerId = customerId,
            Status = "draft",
            Total = -1000,
            AutoAdvance = false,
            Parent = new InvoiceParent
            {
                Type = "subscription_details",
                SubscriptionDetails = new InvoiceParentSubscriptionDetails { SubscriptionId = subscriptionId }
            }
        };

    [Fact]
    public async Task PostAsync_DuplicateOrganizationName_ReturnsCreated()
    {
        // Arrange
        var existingOrganization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(existingOrganization);

        // Act
        var createdOrganization = await SendRequestAsAsync<ViewOrganization>(r => r
            .AsTestOrganizationUser()
            .Post()
            .AppendPath("organizations")
            .Content(new NewOrganization { Name = existingOrganization.Name })
            .StatusCodeShouldBeCreated()
        );

        // Assert
        Assert.NotNull(createdOrganization);
        Assert.NotEqual(existingOrganization.Id, createdOrganization.Id);
        Assert.Equal(existingOrganization.Name, createdOrganization.Name);
    }

    [Fact]
    public async Task PostAsync_NewOrganization_MapsToOrganizationAndCreates()
    {
        // Arrange
        var newOrganization = new NewOrganization
        {
            Name = "Test Organization"
        };

        // Act
        var organizationView = await SendRequestAsAsync<ViewOrganization>(r => r
            .AsTestOrganizationUser()
            .Post()
            .AppendPath("organizations")
            .Content(newOrganization)
            .StatusCodeShouldBeCreated()
        );

        // Assert
        Assert.NotNull(organizationView);
        Assert.NotNull(organizationView.Id);
        Assert.Equal("Test Organization", organizationView.Name);
        Assert.True(organizationView.CreatedUtc > DateTime.MinValue);

        var organization = await _organizationRepository.GetByIdAsync(organizationView.Id);
        Assert.NotNull(organization);
        Assert.Equal("Test Organization", organization.Name);
    }

    [Fact]
    public async Task PostAsync_NewOrganization_ReturnsAbsoluteLocation()
    {
        // Arrange
        var organization = new NewOrganization { Name = "Absolute Location Organization" };

        // Act
        var response = await SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .Post()
            .AppendPath("organizations")
            .Content(organization)
            .StatusCodeShouldBeCreated());

        // Assert
        Assert.NotNull(response.Headers.Location);
        Assert.True(response.Headers.Location.IsAbsoluteUri);
        Assert.Equal("localhost", response.Headers.Location.Host);
    }

    [Theory]
    [InlineData(null, null, 0)]
    [InlineData(null, "stats", 1)]
    [InlineData("name:Ordering", null, 0)]
    [InlineData("name:Ordering", "stats", 1)]
    public async Task GetAllAsync_WithDuplicateOrganizationNames_ReturnsNameThenIdOrder(string? filter, string? mode, long expectedProjectCount)
    {
        // Arrange
        var zulu = new Organization { Name = "Zulu Ordering", PlanId = _plans.FreePlan.Id };
        var alpha = new Organization { Id = "650000000000000000000003", Name = "alpha Ordering", PlanId = _plans.FreePlan.Id };
        var duplicateAlphaHigh = new Organization { Id = "650000000000000000000002", Name = "Alpha Ordering", PlanId = _plans.FreePlan.Id };
        var duplicateAlphaLow = new Organization { Id = "650000000000000000000001", Name = "Alpha Ordering", PlanId = _plans.FreePlan.Id };
        var beta = new Organization { Name = "Beta Ordering", PlanId = _plans.FreePlan.Id };
        var unauthorized = new Organization { Name = "Aardvark Ordering", PlanId = _plans.FreePlan.Id };
        Organization[] authorizedOrganizations = [zulu, alpha, beta, duplicateAlphaHigh, duplicateAlphaLow];
        await _organizationRepository.AddAsync([.. authorizedOrganizations, unauthorized], options => options.ImmediateConsistency());

        var user = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_ORG_USER_EMAIL);
        Assert.NotNull(user);
        user.OrganizationIds.Clear();
        user.OrganizationIds.UnionWith(authorizedOrganizations.Select(organization => organization.Id));
        await _userRepository.SaveAsync(user, options => options.ImmediateConsistency().Cache());
        await _projectRepository.AddAsync(new Project
        {
            Name = "Ordering Project",
            OrganizationId = beta.Id,
            NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Date.AddDays(1).AddHours(1).Ticks
        }, options => options.ImmediateConsistency());
        string[] expectedIds = [duplicateAlphaLow.Id, duplicateAlphaHigh.Id, beta.Id, zulu.Id, alpha.Id];

        // Act
        var organizations = await SendRequestAsAsync<IReadOnlyCollection<ViewOrganization>>(request => request
            .AsTestOrganizationUser()
            .AppendPath("organizations")
            .QueryString("filter", filter)
            .QueryString("mode", mode)
            .StatusCodeShouldBeOk());

        // Assert
        Assert.NotNull(organizations);
        Assert.Equal(expectedIds, organizations.Select(organization => organization.Id));
        Assert.DoesNotContain(organizations, organization => String.Equals(organization.Id, unauthorized.Id, StringComparison.Ordinal));
        Assert.Equal(expectedProjectCount, organizations.Single(organization => String.Equals(organization.Id, beta.Id, StringComparison.Ordinal)).ProjectCount);
    }

    [Fact]
    public async Task GetAdminOrganizationsAsync_StatsMode_ReturnsCountsOfEachOrganization()
    {
        // Arrange
        var organizations = Enumerable.Range(1, 3).Select(i => new Organization { Name = $"Counting {i}", PlanId = _plans.FreePlan.Id }).ToList();
        await _organizationRepository.AddAsync(organizations, o => o.ImmediateConsistency());
        var projectData = GetService<ProjectData>();
        await _projectRepository.AddAsync([
            projectData.GenerateProject(generateId: true, organizationId: organizations[0].Id),
            projectData.GenerateProject(generateId: true, organizationId: organizations[0].Id),
            projectData.GenerateProject(generateId: true, organizationId: organizations[1].Id)
        ], o => o.ImmediateConsistency());
        var eventData = GetService<Exceptionless.Tests.Utility.EventData>();
        var eventRepository = GetService<IEventRepository>();
        await eventRepository.AddAsync([
            eventData.GenerateEvent(organizations[0].Id, TestConstants.ProjectId, TestConstants.StackId, occurrenceDate: TimeProvider.GetUtcNow()),
            eventData.GenerateEvent(organizations[0].Id, TestConstants.ProjectId, TestConstants.StackId, occurrenceDate: TimeProvider.GetUtcNow()),
            eventData.GenerateEvent(organizations[0].Id, TestConstants.ProjectId, TestConstants.StackId2, occurrenceDate: TimeProvider.GetUtcNow())
        ], o => o.ImmediateConsistency());

        // Act
        var results = await SendRequestAsAsync<List<ViewOrganization>>(r => r
            .AsGlobalAdminUser()
            .AppendPaths("admin", "organizations")
            .QueryString("criteria", "Counting")
            .QueryString("mode", "stats")
            .StatusCodeShouldBeOk());

        // Assert
        Assert.NotNull(results);
        Assert.Equal([("Counting 1", 2L, 2L, 3L), ("Counting 2", 1L, 0L, 0L), ("Counting 3", 0L, 0L, 0L)],
            results.Select(o => (o.Name, o.ProjectCount, o.StackCount, o.EventCount)).OrderBy(o => o.Name, StringComparer.Ordinal));
    }

    [Fact]
    public async Task GetAdminOrganizationsAsync_StatsModeWithoutMatch_ReturnsEmpty()
    {
        // Arrange
        const string criteria = "does-not-exist";

        // Act
        var results = await SendRequestAsAsync<List<ViewOrganization>>(r => r
            .AsGlobalAdminUser()
            .AppendPaths("admin", "organizations")
            .QueryString("criteria", criteria)
            .QueryString("mode", "stats")
            .StatusCodeShouldBeOk());

        // Assert
        Assert.NotNull(results);
        Assert.Empty(results);
    }

    [Fact]
    public async Task GetAsync_ExistingOrganization_MapsToViewOrganization()
    {
        // Act
        var organizationView = await SendRequestAsAsync<ViewOrganization>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID)
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(organizationView);
        Assert.Equal(SampleDataService.TEST_ORG_ID, organizationView.Id);
        Assert.False(String.IsNullOrEmpty(organizationView.Name));
        Assert.NotNull(organizationView.PlanId);
        Assert.NotNull(organizationView.PlanName);
    }

    [Fact]
    public async Task GetAsync_WithStatsMode_ReturnsPopulatedViewOrganization()
    {
        // Act
        var organizationView = await SendRequestAsAsync<ViewOrganization>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID)
            .QueryString("mode", "stats")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(organizationView);
        Assert.Equal(SampleDataService.TEST_ORG_ID, organizationView.Id);
        Assert.NotNull(organizationView.Usage);
        Assert.NotNull(organizationView.UsageHours);
    }

    [Fact]
    public async Task UploadIconAsync_ImageOverGlobalRequestLimit_ReturnsUpdatedOrganization()
    {
        // Arrange
        using var content = CreateProfileImageContent();

        // Act
        var organization = await SendRequestAsAsync<ViewOrganization>(r => r
            .AsGlobalAdminUser()
            .Post()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "icon")
            .Content(content)
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(organization);
        Assert.Contains($"/organizations/{SampleDataService.TEST_ORG_ID}/icon/", organization.IconUrl);

        var storedOrganization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(storedOrganization);
        Assert.Equal(organization.IconUrl?.Split('/').Last(), storedOrganization.IconFileName);
        Assert.DoesNotContain("/", storedOrganization.IconFileName!);
    }

    [Fact]
    public async Task UploadIconAsync_NonExistentOrganizationWithoutFile_ReturnsNotFound()
    {
        // Arrange
        using var content = new MultipartFormDataContent();

        // Act
        using var response = await SendRequestAsync(r => r
            .AsGlobalAdminUser()
            .Post()
            .AppendPaths("organizations", "000000000000000000000000", "icon")
            .Content(content)
            .ExpectedStatus(HttpStatusCode.NotFound));

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GetAllAsync_ReturnsViewOrganizationCollection()
    {
        // Act
        var organizationViews = await SendRequestAsAsync<List<ViewOrganization>>(r => r
            .AsTestOrganizationUser()
            .AppendPath("organizations")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(organizationViews);
        Assert.True(organizationViews.Count > 0);
        Assert.All(organizationViews, organizationView =>
        {
            Assert.NotNull(organizationView.Id);
            Assert.NotNull(organizationView.Name);
            Assert.NotNull(organizationView.PlanId);
        });
    }

    [Fact]
    public async Task GetAllAsync_WithFilter_ReturnsMatchingViewOrganizations()
    {
        // Act
        var organizationViews = await SendRequestAsAsync<List<ViewOrganization>>(r => r
            .AsTestOrganizationUser()
            .AppendPath("organizations")
            .QueryString("filter", "Acme")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(organizationViews);
        var organizationView = Assert.Single(organizationViews);
        Assert.Equal("Acme", organizationView.Name);
    }

    [Fact]
    public async Task GetAllAsync_WithFilter_ReturnsOnlyAssociatedOrganizations()
    {
        // Act
        var organizationViews = await SendRequestAsAsync<List<ViewOrganization>>(r => r
            .AsTestOrganizationUser()
            .AppendPath("organizations")
            .QueryString("filter", "Free")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(organizationViews);
        Assert.Empty(organizationViews);
    }

    [Fact]
    public async Task PostAsync_NewOrganization_AssignsDefaultPlan()
    {
        // Arrange
        var newOrganization = new NewOrganization
        {
            Name = "Organization With Default Plan"
        };

        // Act
        var organizationView = await SendRequestAsAsync<ViewOrganization>(r => r
            .AsTestOrganizationUser()
            .Post()
            .AppendPath("organizations")
            .Content(newOrganization)
            .StatusCodeShouldBeCreated()
        );

        // Assert
        Assert.NotNull(organizationView);
        Assert.NotNull(organizationView.PlanId);
        Assert.NotNull(organizationView.PlanName);
    }

    [Fact]
    public async Task GetAsync_ViewOrganization_IncludesIsOverMonthlyLimit()
    {
        // Act
        var organizationView = await SendRequestAsAsync<ViewOrganization>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID)
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(organizationView);
        Assert.False(organizationView.IsOverMonthlyLimit);
    }

    [Fact]
    public async Task GetAllAsync_OrganizationsWithPendingUsage_ReturnsUsageForEachOrganization()
    {
        // Arrange
        TimeProvider.SetUtcNow(DateTimeOffset.UtcNow.StartOfMonth());
        var user = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_USER_EMAIL);
        Assert.NotNull(user);
        var throttledOrganization = new Organization { Name = "Throttled", CreatedByUserId = user.Id };
        _billingManager.ApplyBillingPlan(throttledOrganization, _plans.FreePlan, user);
        throttledOrganization.MaxEventsPerMonth = 10_000;
        var overLimitOrganization = new Organization { Name = "Over Limit", CreatedByUserId = user.Id };
        _billingManager.ApplyBillingPlan(overLimitOrganization, _plans.FreePlan, user);
        overLimitOrganization.MaxEventsPerMonth = 5;
        await _organizationRepository.AddAsync([throttledOrganization, overLimitOrganization], o => o.ImmediateConsistency());
        user.OrganizationIds.Add(throttledOrganization.Id);
        user.OrganizationIds.Add(overLimitOrganization.Id);
        await _userRepository.SaveAsync(user, o => o.ImmediateConsistency().Cache());

        // The throttle marker belongs to the current five minute bucket, while totals include every bucket that has not been saved.
        var usageService = GetService<UsageService>();
        string throttledProjectId = ObjectId.GenerateNewId().ToString();
        string overLimitProjectId = ObjectId.GenerateNewId().ToString();
        await usageService.IncrementTotalAsync(SampleDataService.TEST_ORG_ID, SampleDataService.TEST_PROJECT_ID, 7);
        await usageService.IncrementTotalAsync(overLimitOrganization.Id, overLimitProjectId, 8);
        TimeProvider.Advance(TimeSpan.FromMinutes(5));
        await usageService.IncrementTotalAsync(throttledOrganization.Id, throttledProjectId, 5_000);
        await usageService.IncrementBlockedAsync(throttledOrganization.Id, throttledProjectId, 3);

        // Act
        var organizations = await SendRequestAsAsync<List<ViewOrganization>>(r => r
            .AsGlobalAdminUser()
            .AppendPath("organizations")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(organizations);
        AssertUsage(SampleDataService.TEST_ORG_ID, total: 7, blocked: 0, isThrottled: false, isOverMonthlyLimit: false);
        AssertUsage(throttledOrganization.Id, total: 5_000, blocked: 3, isThrottled: true, isOverMonthlyLimit: false);
        AssertUsage(overLimitOrganization.Id, total: 8, blocked: 0, isThrottled: false, isOverMonthlyLimit: true);

        void AssertUsage(string organizationId, int total, int blocked, bool isThrottled, bool isOverMonthlyLimit)
        {
            var organization = Assert.Single(organizations, o => String.Equals(o.Id, organizationId, StringComparison.Ordinal));
            var month = organization.GetCurrentUsage(TimeProvider);
            var hour = organization.GetCurrentHourlyUsage(TimeProvider);
            Assert.Equal((total, blocked), (month.Total, month.Blocked));
            Assert.Equal((total, blocked), (hour.Total, hour.Blocked));
            Assert.Equal((isThrottled, isOverMonthlyLimit), (organization.IsThrottled, organization.IsOverMonthlyLimit));
        }
    }

    [Fact]
    public async Task GetAllAsync_OneOrganizationOverRequestLimit_OnlyFlagsThatOrganization()
    {
        // Arrange
        TimeProvider.SetUtcNow(DateTimeOffset.UtcNow);
        const int requestLimit = 100;
        int originalRequestLimit = _options.ApiThrottleLimit;
        var user = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_USER_EMAIL);
        Assert.NotNull(user);
        user.OrganizationIds.Add(SampleDataService.FREE_ORG_ID);
        await _userRepository.SaveAsync(user, o => o.ImmediateConsistency().Cache());

        var cache = GetService<ICacheClient>();
        await cache.SetAsync(OrganizationExtensions.GetRequestLimitCacheKey(SampleDataService.TEST_ORG_ID, TimeProvider), requestLimit);
        await cache.SetAsync(OrganizationExtensions.GetRequestLimitCacheKey(SampleDataService.FREE_ORG_ID, TimeProvider), requestLimit - 1);

        // Act
        List<ViewOrganization>? organizations;
        _options.ApiThrottleLimit = requestLimit;
        try
        {
            organizations = await SendRequestAsAsync<List<ViewOrganization>>(r => r
                .AsGlobalAdminUser()
                .AppendPath("organizations")
                .StatusCodeShouldBeOk()
            );
        }
        finally
        {
            _options.ApiThrottleLimit = originalRequestLimit;
        }

        // Assert
        Assert.NotNull(organizations);
        Assert.Contains(organizations, o => String.Equals(o.Id, SampleDataService.FREE_ORG_ID, StringComparison.Ordinal));
        var limitedOrganization = Assert.Single(organizations, o => o.IsOverRequestLimit);
        Assert.Equal(SampleDataService.TEST_ORG_ID, limitedOrganization.Id);
    }

    [Fact]
    public async Task GetAsync_WithPendingUsageAtMonthlyLimit_ReturnsRealTimeOverageState()
    {
        // Arrange
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(organization);

        organization.MaxEventsPerMonth = 1;
        organization.Usage.Clear();
        organization.UsageHours.Clear();
        await _organizationRepository.SaveAsync(organization, o => o.ImmediateConsistency().Cache().Originals());

        var usageService = GetService<UsageService>();
        await usageService.IncrementTotalAsync(organization.Id, SampleDataService.TEST_PROJECT_ID);

        // Act
        var viewOrganization = await SendRequestAsAsync<ViewOrganization>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", organization.Id)
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(viewOrganization);
        Assert.Equal(1, viewOrganization.GetCurrentUsage(TimeProvider).Total);
        Assert.True(viewOrganization.IsOverMonthlyLimit);
    }

    [Fact]
    public async Task GetAsync_WithExpiredBonusAndStaleUsageLimit_ReturnsLiveOverageState()
    {
        // Arrange
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(organization);

        organization.MaxEventsPerMonth = 1;
        organization.BonusEventsPerMonth = 10;
        organization.BonusExpiration = TimeProvider.GetUtcNow().UtcDateTime.Subtract(TimeSpan.FromMinutes(1));
        organization.Usage.Clear();
        organization.UsageHours.Clear();
        var currentUsage = organization.GetCurrentUsage(TimeProvider);
        currentUsage.Limit = organization.MaxEventsPerMonth + organization.BonusEventsPerMonth;
        currentUsage.Total = 2;
        await _organizationRepository.SaveAsync(organization, o => o.ImmediateConsistency().Cache().Originals());

        // Act
        var viewOrganization = await SendRequestAsAsync<ViewOrganization>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", organization.Id)
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(viewOrganization);
        Assert.Equal(organization.MaxEventsPerMonth, viewOrganization.GetCurrentUsage(TimeProvider).Limit);
        Assert.Equal(2, viewOrganization.GetCurrentUsage(TimeProvider).Total);
        Assert.True(viewOrganization.IsOverMonthlyLimit);
    }

    [Fact]
    public async Task PostAsync_NewOrganization_SetsCreatedAndUpdatedDates()
    {
        // Arrange
        var newOrganization = new NewOrganization
        {
            Name = "Organization With Dates"
        };

        // Act
        var organizationView = await SendRequestAsAsync<ViewOrganization>(r => r
            .AsTestOrganizationUser()
            .Post()
            .AppendPath("organizations")
            .Content(newOrganization)
            .StatusCodeShouldBeCreated()
        );

        // Assert
        Assert.NotNull(organizationView);
        Assert.True(organizationView.CreatedUtc > DateTime.MinValue);
        Assert.True(organizationView.UpdatedUtc > DateTime.MinValue);
    }

    [Fact]
    public Task PostAsync_EmptyName_ReturnsValidationError()
    {
        // Arrange
        var newOrganization = new NewOrganization
        {
            Name = String.Empty
        };

        // Act & Assert
        return SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .Post()
            .AppendPath("organizations")
            .Content(newOrganization)
            .StatusCodeShouldBeUnprocessableEntity()
        );
    }

    [Fact]
    public Task GetAsync_NonExistentOrganization_ReturnsNotFound()
    {
        // Act & Assert
        return SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", "nonexistent-organization-id")
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public async Task SetFeatureAsync_AsGlobalAdmin_EnablesFeature()
    {
        // Act
        await SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "features", "feature-saved-views")
            .StatusCodeShouldBeOk()
        );

        // Assert - feature is stored on the organization
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(organization);
        Assert.Contains("feature-saved-views", organization.Features);
    }

    [Fact]
    public Task SetFeatureAsync_AsRegularUser_ReturnsForbidden()
    {
        // Act & Assert
        return SendRequestAsync(r => r
            .Post()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "features", "feature-saved-views")
            .StatusCodeShouldBeForbidden()
        );
    }

    [Fact]
    public Task SetFeatureAsync_NonExistentOrganization_ReturnsNotFound()
    {
        // Act & Assert
        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", "000000000000000000000001", "features", "feature-saved-views")
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public async Task RemoveFeatureAsync_AsGlobalAdmin_DisablesFeature()
    {
        // Arrange - enable the feature first
        await SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "features", "feature-saved-views")
            .StatusCodeShouldBeOk()
        );

        var afterEnable = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(afterEnable);
        Assert.Contains("feature-saved-views", afterEnable.Features);

        // Act - disable the feature
        await SendRequestAsync(r => r
            .Delete()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "features", "feature-saved-views")
            .StatusCodeShouldBeOk()
        );

        // Assert - feature is removed
        var afterRemove = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(afterRemove);
        Assert.DoesNotContain("feature-saved-views", afterRemove.Features);
    }

    [Fact]
    public Task RemoveFeatureAsync_AsRegularUser_ReturnsForbidden()
    {
        // Act & Assert
        return SendRequestAsync(r => r
            .Delete()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "features", "feature-saved-views")
            .StatusCodeShouldBeForbidden()
        );
    }

    [Fact]
    public async Task SetFeatureAsync_IsCaseInsensitive()
    {
        // Act - enable with different casing (controller normalizes to lowercase)
        await SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "features", "Feature-Saved-Views")
            .StatusCodeShouldBeOk()
        );

        // Assert - stored normalized to lowercase
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(organization);
        Assert.Contains("feature-saved-views", organization.Features);
        Assert.DoesNotContain("Feature-Saved-Views", organization.Features);
    }

    [Fact]
    public async Task GetAsync_ViewOrganization_IncludesFeaturesCollection()
    {
        // Arrange - enable a feature
        await SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "features", "feature-saved-views")
            .StatusCodeShouldBeOk()
        );

        // Act
        var organizationView = await SendRequestAsAsync<ViewOrganization>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID)
            .StatusCodeShouldBeOk()
        );

        // Assert - Features is included in the ViewOrganization DTO
        Assert.NotNull(organizationView);
        Assert.NotNull(organizationView.Features);
        Assert.Contains("feature-saved-views", organizationView.Features);
    }

    [Fact]
    public Task SetFeatureAsync_WhitespaceOnly_ReturnsBadRequest()
    {
        // Act & Assert
        return SendRequestAsync(r => r
            .Post()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "features", "  ")
            .StatusCodeShouldBeBadRequest()
        );
    }

    [Fact]
    public Task RemoveFeatureAsync_WhitespaceOnly_ReturnsBadRequest()
    {
        // Act & Assert
        return SendRequestAsync(r => r
            .Delete()
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "features", "  ")
            .StatusCodeShouldBeBadRequest()
        );
    }

    [Fact]
    public async Task DeleteAsync_ExistingOrganization_RemovesOrganization()
    {
        // Arrange
        var newOrganization = new NewOrganization
        {
            Name = "Organization To Delete"
        };

        var organizationView = await SendRequestAsAsync<ViewOrganization>(r => r
            .AsTestOrganizationUser()
            .Post()
            .AppendPath("organizations")
            .Content(newOrganization)
            .StatusCodeShouldBeCreated()
        );

        Assert.NotNull(organizationView);

        // Act
        await SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .Delete()
            .AppendPaths("organizations", organizationView.Id)
            .StatusCodeShouldBeAccepted()
        );

        // Assert
        await SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", organizationView.Id)
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public async Task DeleteAsync_SuspendedOrganization_PreservesSuspensionState()
    {
        // Arrange
        var newOrganization = new NewOrganization
        {
            Name = "Legacy Billing Organization"
        };

        var organizationView = await SendRequestAsAsync<ViewOrganization>(r => r
            .AsTestOrganizationUser()
            .Post()
            .AppendPath("organizations")
            .Content(newOrganization)
            .StatusCodeShouldBeCreated()
        );

        var organization = await _organizationRepository.GetByIdAsync(organizationView!.Id);
        Assert.NotNull(organization);
        organization.IsSuspended = true;
        organization.SuspensionCode = SuspensionCode.Billing;
        organization.SuspensionDate = DateTime.UtcNow;
        organization.SuspensionNotes = "Synthetic legacy billing suspension.";
        organization.SuspendedByUserId = StripeConstants.SystemUserId;
        await _organizationRepository.SaveAsync(organization, o => o.ImmediateConsistency());

        // Act
        await SendRequestAsync(r => r
            .AsGlobalAdminUser()
            .Delete()
            .AppendPaths("organizations", organizationView.Id)
            .StatusCodeShouldBeAccepted()
        );

        // Assert
        await SendRequestAsync(r => r
            .AsGlobalAdminUser()
            .AppendPaths("organizations", organizationView.Id)
            .StatusCodeShouldBeNotFound()
        );

        var deletedOrganization = await _organizationRepository.GetByIdAsync(organizationView.Id, o => o.SoftDeleteMode(SoftDeleteQueryMode.All));
        Assert.NotNull(deletedOrganization);
        Assert.True(deletedOrganization.IsDeleted);
        Assert.True(deletedOrganization.IsSuspended);
        Assert.Equal(SuspensionCode.Billing, deletedOrganization.SuspensionCode);
        Assert.Equal(StripeConstants.SystemUserId, deletedOrganization.SuspendedByUserId);
        Assert.Equal("Synthetic legacy billing suspension.", deletedOrganization.SuspensionNotes);

        deletedOrganization.IsDeleted = false;
        await _organizationRepository.SaveAsync(deletedOrganization, o => o.ImmediateConsistency());

        var undeletedOrganization = await _organizationRepository.GetByIdAsync(organizationView.Id);
        Assert.NotNull(undeletedOrganization);
        Assert.True(undeletedOrganization.IsSuspended);
        Assert.Equal(SuspensionCode.Billing, undeletedOrganization.SuspensionCode);
        Assert.Equal(StripeConstants.SystemUserId, undeletedOrganization.SuspendedByUserId);
        Assert.Equal("Synthetic legacy billing suspension.", undeletedOrganization.SuspensionNotes);
    }

    [Fact]
    public async Task DeleteAsync_OrganizationWithProjects_ReturnsBadRequest()
    {
        // Arrange
        const string organizationId = SampleDataService.TEST_ORG_ID;

        // Act
        using var response = await SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .Delete()
            .AppendPaths("organizations", organizationId)
            .StatusCodeShouldBeBadRequest()
        );

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task SuspendAsync_WithUnsupportedContentType_ReturnsUnsupportedMediaType()
    {
        // Arrange
        const string payload = "not json";

        // Act
        using var response = await SendRequestAsync(r => r
            .AsGlobalAdminUser()
            .Post()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "suspend")
            .Content(payload, "text/plain")
            .ExpectedStatus(HttpStatusCode.UnsupportedMediaType));

        // Assert
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(organization);
        Assert.False(organization.IsSuspended);
    }

    [Fact]
    public async Task AddUserAsync_NewEmail_AddsInvite()
    {
        // Arrange
        const string emailAddress = "New.Member+Invite@localhost";

        // Act
        var user = await SendRequestAsAsync<User>(r => r
            .AsTestOrganizationUser()
            .Post()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "users", emailAddress)
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(user);
        Assert.Equal(emailAddress, user.EmailAddress);

        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(organization);

        var invite = Assert.Single(organization.Invites, i => String.Equals(i.EmailAddress, emailAddress.ToLowerInvariant(), StringComparison.Ordinal));
        Assert.False(String.IsNullOrEmpty(invite.Token));
        Assert.True(invite.DateAdded > DateTime.MinValue);
        Assert.NotNull(await _organizationRepository.GetByInviteTokenAsync(invite.Token));
    }

    [Fact]
    public async Task AddUserAsync_ExistingInvite_DoesNotDuplicateInvite()
    {
        // Arrange
        const string emailAddress = "pending.member@localhost";
        const string token = "existing-invite-token";
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(organization);
        organization.Invites.Add(new Invite
        {
            Token = token,
            EmailAddress = emailAddress,
            DateAdded = TimeProvider.GetUtcNow().UtcDateTime
        });
        await _organizationRepository.SaveAsync(organization, o => o.ImmediateConsistency().Cache());

        // Act
        var user = await SendRequestAsAsync<User>(r => r
            .AsTestOrganizationUser()
            .Post()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "users", emailAddress.ToUpperInvariant())
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(user);
        Assert.Equal(emailAddress.ToUpperInvariant(), user.EmailAddress);

        organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(organization);

        var invite = Assert.Single(organization.Invites, i => String.Equals(i.EmailAddress, emailAddress, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(token, invite.Token);
    }

    [Fact]
    public async Task AddUserAsync_ExistingUserWithoutMembership_AddsOrganizationMembership()
    {
        // Arrange
        var existingUser = await _userRepository.GetByEmailAddressAsync(SampleDataService.FREE_USER_EMAIL);
        Assert.NotNull(existingUser);
        Assert.DoesNotContain(SampleDataService.TEST_ORG_ID, existingUser.OrganizationIds);
        existingUser.AuthenticationVersion = "private-authentication-version";
        existingUser.PasswordResetToken = "private-password-reset-token";
        await _userRepository.SaveAsync(existingUser, o => o.ImmediateConsistency().Cache());

        // Act
        var user = await SendRequestAsAsync<User>(r => r
            .AsTestOrganizationUser()
            .Post()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "users", SampleDataService.FREE_USER_EMAIL)
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(user);
        Assert.Equal(SampleDataService.FREE_USER_EMAIL, user.EmailAddress);
        Assert.Null(user.AuthenticationVersion);
        Assert.Null(user.Password);
        Assert.Null(user.Salt);
        Assert.Null(user.PasswordResetToken);
        Assert.Null(user.VerifyEmailAddressToken);

        existingUser = await _userRepository.GetByEmailAddressAsync(SampleDataService.FREE_USER_EMAIL);
        Assert.NotNull(existingUser);
        Assert.Contains(SampleDataService.TEST_ORG_ID, existingUser.OrganizationIds);
        Assert.Contains(SampleDataService.FREE_ORG_ID, existingUser.OrganizationIds);
    }

    [Fact]
    public async Task AddUserAsync_ExistingUserWithMembership_DoesNotDuplicateOrganizationMembership()
    {
        // Act
        var user = await SendRequestAsAsync<User>(r => r
            .AsTestOrganizationUser()
            .Post()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "users", SampleDataService.TEST_ORG_USER_EMAIL)
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(user);
        Assert.Equal(SampleDataService.TEST_ORG_USER_EMAIL, user.EmailAddress);

        var existingUser = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_ORG_USER_EMAIL);
        Assert.NotNull(existingUser);
        Assert.Single(existingUser.OrganizationIds, id => String.Equals(id, SampleDataService.TEST_ORG_ID, StringComparison.Ordinal));
    }

    [Fact]
    public Task AddUserAsync_UnauthorizedOrganization_ReturnsNotFound()
    {
        // Act & Assert
        return SendRequestAsync(r => r
            .AsFreeOrganizationUser()
            .Post()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "users", "new.member@localhost")
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public Task AddUserAsync_NonExistentOrganization_ReturnsNotFound()
    {
        // Act & Assert
        return SendRequestAsync(r => r
            .AsGlobalAdminUser()
            .Post()
            .AppendPaths("organizations", "000000000000000000000000", "users", "new.member@localhost")
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public async Task AddUserAsync_PlanLimitReached_ReturnsUpgradeRequired()
    {
        // Arrange
        const string email = "new.member@localhost";

        // Act
        using var response = await SendRequestAsync(request => request.AsFreeOrganizationUser().Post()
            .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "users", email).StatusCodeShouldBeUpgradeRequired());
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID);

        // Assert
        Assert.Equal(HttpStatusCode.UpgradeRequired, response.StatusCode);
        Assert.NotNull(organization);
        Assert.Equal(_plans.FreePlan.Id, organization.PlanId);
        Assert.Null(organization.TrialEndsUtc);
        Assert.Empty(organization.Invites);
    }

    [Fact]
    public async Task RemoveUserAsync_UserWithNotificationSettings_CleansUpNotificationSettings()
    {
        // Arrange
        var organizationAdminUser = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_ORG_USER_EMAIL);
        Assert.NotNull(organizationAdminUser);
        Assert.Contains(SampleDataService.TEST_ORG_ID, organizationAdminUser.OrganizationIds);

        var project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID);
        Assert.NotNull(project);
        project.NotificationSettings[organizationAdminUser.Id] = new NotificationSettings
        {
            SendDailySummary = true,
            ReportNewErrors = true,
            ReportCriticalErrors = true
        };
        await _projectRepository.SaveAsync(project, o => o.ImmediateConsistency());

        project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID);
        Assert.NotNull(project);
        Assert.True(project.NotificationSettings.ContainsKey(organizationAdminUser.Id));

        // Act
        await SendRequestAsync(r => r
            .AsGlobalAdminUser()
            .Delete()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "users", SampleDataService.TEST_ORG_USER_EMAIL)
            .StatusCodeShouldBeOk()
        );

        await RefreshDataAsync();

        // Assert
        project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID);
        Assert.NotNull(project);
        Assert.False(project.NotificationSettings.ContainsKey(organizationAdminUser.Id));

        organizationAdminUser = await _userRepository.GetByIdAsync(organizationAdminUser.Id);
        Assert.NotNull(organizationAdminUser);
        Assert.DoesNotContain(SampleDataService.TEST_ORG_ID, organizationAdminUser.OrganizationIds);
    }

    [Fact]
    public async Task RemoveUserAsync_WithExistingOrphanedNotificationSettings_CleansTargetAndHistoricalOrphans()
    {
        // Arrange
        var organizationAdminUser = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_ORG_USER_EMAIL);
        Assert.NotNull(organizationAdminUser);

        var project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID);
        Assert.NotNull(project);
        string orphanedUserId = ObjectId.GenerateNewId().ToString();
        project.NotificationSettings[organizationAdminUser.Id] = new NotificationSettings
        {
            SendDailySummary = true,
            ReportNewErrors = true,
            ReportCriticalErrors = true
        };
        project.NotificationSettings[orphanedUserId] = new NotificationSettings { ReportNewErrors = true };
        await _projectRepository.SaveAsync(project, o => o.ImmediateConsistency());

        Assert.Null(await _userRepository.GetByIdAsync(orphanedUserId));

        // Act
        await SendRequestAsync(r => r
            .AsGlobalAdminUser()
            .Delete()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "users", SampleDataService.TEST_ORG_USER_EMAIL)
            .StatusCodeShouldBeOk()
        );

        await RefreshDataAsync();

        project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID);
        Assert.NotNull(project);

        // Assert
        Assert.DoesNotContain(organizationAdminUser.Id, project.NotificationSettings.Keys);
        Assert.DoesNotContain(orphanedUserId, project.NotificationSettings.Keys);
    }

    [Fact]
    public async Task RemoveUserAsync_UserWithNotificationSettings_PreservesOtherUsersAndIntegrations()
    {
        // Arrange
        var organizationAdminUser = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_ORG_USER_EMAIL);
        Assert.NotNull(organizationAdminUser);

        var globalAdmin = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_USER_EMAIL);
        Assert.NotNull(globalAdmin);

        var project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID);
        Assert.NotNull(project);
        project.NotificationSettings[organizationAdminUser.Id] = new NotificationSettings { ReportNewErrors = true };
        project.NotificationSettings[globalAdmin.Id] = new NotificationSettings { ReportCriticalErrors = true };
        project.NotificationSettings[Project.NotificationIntegrations.Slack] = new NotificationSettings { SendDailySummary = true };
        await _projectRepository.SaveAsync(project, o => o.ImmediateConsistency());

        // Act
        await SendRequestAsync(r => r
            .AsGlobalAdminUser()
            .Delete()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "users", SampleDataService.TEST_ORG_USER_EMAIL)
            .StatusCodeShouldBeOk()
        );

        await RefreshDataAsync();

        // Assert
        project = await _projectRepository.GetByIdAsync(SampleDataService.TEST_PROJECT_ID);
        Assert.NotNull(project);
        Assert.DoesNotContain(organizationAdminUser.Id, project.NotificationSettings.Keys);
        Assert.Contains(globalAdmin.Id, project.NotificationSettings.Keys);
        Assert.Contains(Project.NotificationIntegrations.Slack, project.NotificationSettings.Keys);
    }

    [Fact]
    public async Task GetPlansAsync_UnlimitedPlanOrg_ReturnsPlansWithCurrentPlanOverlay()
    {
        // Act
        var plans = await SendRequestAsAsync<List<BillingPlan>>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "plans")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(plans);
        Assert.True(plans.Count > 0);
        var unlimitedPlan = plans.SingleOrDefault(p => String.Equals(p.Id, _plans.UnlimitedPlan.Id, StringComparison.Ordinal));
        Assert.NotNull(unlimitedPlan);
        Assert.False(unlimitedPlan.IsHidden);
    }

    [Fact]
    public async Task GetPlansAsync_FreePlanOrg_ExcludesHiddenPlans()
    {
        // Act
        var plans = await SendRequestAsAsync<List<BillingPlan>>(r => r
            .AsFreeOrganizationUser()
            .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "plans")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(plans);
        Assert.True(plans.Count > 0);

        Assert.DoesNotContain(plans, p => p.IsHidden);
        var freePlan = plans.SingleOrDefault(p => String.Equals(p.Id, _plans.FreePlan.Id, StringComparison.Ordinal));
        Assert.NotNull(freePlan);
        Assert.Equal(_plans.FreePlan.Name, freePlan.Name);
    }

    [Fact]
    public async Task GetPlansAsync_AdminUser_ReturnsAllPlansIncludingHidden()
    {
        // Act
        var plans = await SendRequestAsAsync<List<BillingPlan>>(r => r
            .AsGlobalAdminUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "plans")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(plans);
        Assert.Equal(_plans.Plans.Count, plans.Count);
    }

    [Fact]
    public async Task GetPlansAsync_CurrentPlanOverlay_ReflectsOrgValues()
    {
        // Arrange
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(organization);

        // Act
        var plans = await SendRequestAsAsync<List<BillingPlan>>(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "plans")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(plans);
        var currentPlan = plans.SingleOrDefault(p => String.Equals(p.Id, organization.PlanId, StringComparison.Ordinal));
        Assert.NotNull(currentPlan);
        Assert.Equal(organization.PlanName, currentPlan.Name);
        Assert.Equal(organization.BillingPrice, currentPlan.Price);
        Assert.Equal(organization.MaxProjects, currentPlan.MaxProjects);
        Assert.Equal(organization.MaxUsers, currentPlan.MaxUsers);
        Assert.Equal(organization.RetentionDays, currentPlan.RetentionDays);
        Assert.Equal(organization.MaxEventsPerMonth, currentPlan.MaxEventsPerMonth);
        Assert.Equal(organization.HasPremiumFeatures, currentPlan.HasPremiumFeatures);
    }

    [Fact]
    public Task GetPlansAsync_NonExistentOrg_ReturnsNotFound()
    {
        // Act & Assert
        return SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", "000000000000000000000000", "plans")
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public Task ChangePlanAsync_BillingDisabled_ReturnsNotFound()
    {
        // Act & Assert
        return SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .Post()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "change-plan")
            .Content(new ChangePlanRequest { PlanId = _plans.FreePlan.Id })
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public Task ChangePlanAsync_LegacyQueryParams_BillingDisabled_ReturnsNotFound()
    {
        // Act & Assert
        return SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .Post()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "change-plan")
            .QueryString("planId", _plans.FreePlan.Id)
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public Task ChangePlanAsync_NonExistentOrg_ReturnsNotFound()
    {
        // Act & Assert
        return SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .Post()
            .AppendPaths("organizations", "000000000000000000000000", "change-plan")
            .Content(new ChangePlanRequest { PlanId = _plans.FreePlan.Id })
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public Task ChangePlanAsync_UnauthorizedOrg_ReturnsNotFound()
    {
        // Act & Assert — free user should not be able to change plan for the test organization they don't belong to
        return SendRequestAsync(r => r
            .AsFreeOrganizationUser()
            .Post()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "change-plan")
            .Content(new ChangePlanRequest { PlanId = _plans.FreePlan.Id })
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public Task ChangePlanAsync_EmptyBody_BillingDisabled_ReturnsNotFound()
    {
        // Act & Assert — empty body falls back to query params; billing disabled returns 404
        return SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .Post()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "change-plan")
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public Task ChangePlanAsync_InvalidPlan_ReturnsValidationError()
    {
        return WithBillingEnabledAsync(() =>
            SendRequestAsync(r => r
                .AsTestOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest { PlanId = "missing-plan" })
                .StatusCodeShouldBeUnprocessableEntity()
            ));
    }

    [Fact]
    public async Task ChangePlanAsync_HiddenPlanTarget_ReturnsValidationError()
    {
        // Arrange
        await SetPlanAndStripeCustomerIdAsync(SampleDataService.FREE_ORG_ID, _plans.SmallPlan.Id, "cus_existing");

        // Act
        var problemDetails = await WithBillingEnabledAsync<Microsoft.AspNetCore.Mvc.ValidationProblemDetails?>(() =>
            SendRequestAsAsync<Microsoft.AspNetCore.Mvc.ValidationProblemDetails>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest { PlanId = _plans.UnlimitedPlan.Id })
                .StatusCodeShouldBeUnprocessableEntity()
            ));

        // Assert
        Assert.NotNull(problemDetails);
        Assert.Collection(problemDetails.Errors,
            error =>
            {
                Assert.Equal("general", error.Key);
                Assert.Equal(["Invalid plan. Please select a valid plan."], error.Value);
            });

        Assert.Empty(StripeBillingClient.UpdatedSubscriptions);
        Assert.Empty(StripeBillingClient.CreatedSubscriptionOptions);

        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID);
        Assert.NotNull(organization);
        Assert.Equal(_plans.SmallPlan.Id, organization.PlanId);
        Assert.Equal("cus_existing", organization.StripeCustomerId);
        Assert.Equal(BillingStatus.Active, organization.BillingStatus);
    }

    [Fact]
    public async Task ChangePlanAsync_SameFreePlan_ReturnsSuccess()
    {
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest { PlanId = _plans.FreePlan.Id })
                .StatusCodeShouldBeOk()
            ));

        Assert.NotNull(result);
        Assert.True(result.Success);
        Assert.Contains("already on the free plan", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ChangePlanAsync_LegacyQueryParamsSameFreePlan_ReturnsSuccess()
    {
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .QueryString("planId", _plans.FreePlan.Id)
                .StatusCodeShouldBeOk()
            ));

        Assert.NotNull(result);
        Assert.True(result.Success);
        Assert.Contains("already on the free plan", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ChangePlanAsync_PaidPlanWithoutBillingInformation_ReturnsFailure()
    {
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest { PlanId = _plans.SmallPlan.Id })
                .StatusCodeShouldBeOk()
            ));

        Assert.NotNull(result);
        Assert.False(result.Success);
        Assert.Equal("Billing information was not set.", result.Message);
    }

    [Fact]
    public async Task ChangePlanAsync_WithNewCustomer_CreatesStripeCustomerAndSubscription()
    {
        // Arrange
        StripeBillingClient.CustomerToReturn = new Customer { Id = "cus_created" };

        // Act
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest
                {
                    PlanId = _plans.SmallPlan.Id,
                    StripeToken = "tok_visa",
                    Last4 = "4242",
                    CouponId = "coupon_10"
                })
                .StatusCodeShouldBeOk()
            ));

        // Assert
        Assert.NotNull(result);
        Assert.True(result.Success, result.Message);
        Assert.NotNull(StripeBillingClient.LastCustomerCreateOptions);
        Assert.Equal("tok_visa", StripeBillingClient.LastCustomerCreateOptions.Source);
        Assert.Equal(SampleDataService.FREE_USER_EMAIL, StripeBillingClient.LastCustomerCreateOptions.Email);

        var subscription = Assert.Single(StripeBillingClient.CreatedSubscriptionOptions);
        Assert.Equal("cus_created", subscription.Customer);
        var item = Assert.Single(subscription.Items);
        Assert.Equal(_plans.SmallPlan.Id, item.Price);
        Assert.Equal("coupon_10", Assert.Single(subscription.Discounts).Coupon);

        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID);
        Assert.NotNull(organization);
        Assert.Equal("cus_created", organization.StripeCustomerId);
        Assert.Equal("sub_created", organization.StripeSubscriptionId);
        Assert.Equal("4242", organization.CardLast4);
        Assert.Equal(_plans.SmallPlan.Id, organization.PlanId);
        Assert.Equal(BillingStatus.Active, organization.BillingStatus);
    }

    [Fact]
    public async Task ChangePlanAsync_WithExistingCustomer_UpdatesPaymentMethodAndSubscription()
    {
        // Arrange
        var subscribeDate = new DateTime(2026, 5, 22, 14, 30, 0, DateTimeKind.Utc);
        TimeProvider.SetUtcNow(subscribeDate);
        await SetStripeCustomerIdAsync(SampleDataService.FREE_ORG_ID, "cus_existing");
        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription("sub_active", "si_active"));

        // Act
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest
                {
                    PlanId = _plans.SmallPlan.Id,
                    StripeToken = "pm_card_visa",
                    Last4 = "4242",
                    CouponId = "coupon_10"
                })
                .StatusCodeShouldBeOk()
            ));

        // Assert
        Assert.NotNull(result);
        Assert.True(result.Success, result.Message);

        var attachedPaymentMethod = Assert.Single(StripeBillingClient.AttachedPaymentMethods);
        Assert.Equal("pm_card_visa", attachedPaymentMethod.PaymentMethodId);
        Assert.Equal("cus_existing", attachedPaymentMethod.Options.Customer);

        var updatedCustomer = Assert.Single(StripeBillingClient.UpdatedCustomers);
        Assert.Equal("cus_existing", updatedCustomer.CustomerId);
        Assert.Equal(SampleDataService.FREE_USER_EMAIL, updatedCustomer.Options.Email);
        Assert.Equal("pm_card_visa", updatedCustomer.Options.InvoiceSettings?.DefaultPaymentMethod);

        var updatedSubscription = Assert.Single(StripeBillingClient.UpdatedSubscriptions);
        Assert.Equal("sub_active", updatedSubscription.SubscriptionId);
        var item = Assert.Single(updatedSubscription.Options.Items);
        Assert.Equal("si_active", item.Id);
        Assert.Equal(_plans.SmallPlan.Id, item.Price);
        Assert.Equal("coupon_10", Assert.Single(updatedSubscription.Options.Discounts).Coupon);
        Assert.Empty(StripeBillingClient.CreatedSubscriptionOptions);

        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID);
        Assert.NotNull(organization);
        Assert.Equal("4242", organization.CardLast4);
        Assert.Equal("sub_active", organization.StripeSubscriptionId);
        Assert.Equal(subscribeDate, organization.SubscribeDate);
        Assert.Equal(_plans.SmallPlan.Id, organization.PlanId);
        Assert.Equal(BillingStatus.Active, organization.BillingStatus);
    }

    [Fact]
    public async Task ChangePlanAsync_WithFreePlan_CancelsActiveStripeSubscriptions()
    {
        // Arrange
        var canceledAtUtc = TimeProvider.GetUtcNow().UtcDateTime;
        await SetPlanAndStripeCustomerIdAsync(SampleDataService.FREE_ORG_ID, _plans.SmallPlan.Id, "cus_existing");
        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription("sub_active", "si_active", latestInvoiceId: "in_original", status: "active"));
        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription("sub_canceled", "si_canceled", canceledAtUtc: canceledAtUtc, status: "canceled"));
        StripeBillingClient.CanceledSubscriptionResults["sub_active"] = CreateStripeSubscription("sub_active", "si_active", canceledAtUtc, "in_credit");
        StripeBillingClient.Invoices.Add(CreateStripeInvoice("in_original", "cus_existing", TimeProvider.GetUtcNow().UtcDateTime));
        StripeBillingClient.Invoice = CreatePendingSubscriptionCreditInvoice("in_credit", "cus_existing", "sub_active");

        // Act
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest { PlanId = _plans.FreePlan.Id })
                .StatusCodeShouldBeOk()
            ));

        // Assert
        Assert.NotNull(result);
        Assert.True(result.Success);
        Assert.Equal("cus_existing", StripeBillingClient.LastAutoPagingSubscriptionListOptions?.Customer);
        Assert.Null(StripeBillingClient.LastAutoPagingSubscriptionListOptions?.Status);
        Assert.Equal(100, StripeBillingClient.LastAutoPagingSubscriptionListOptions?.Limit);
        var canceledSubscription = Assert.Single(StripeBillingClient.CanceledSubscriptions);
        Assert.Equal("sub_active", canceledSubscription.SubscriptionId);
        Assert.True(canceledSubscription.Options.Prorate);
        Assert.True(canceledSubscription.Options.InvoiceNow);
        var finalizedInvoice = Assert.Single(StripeBillingClient.FinalizedInvoices);
        Assert.Equal("in_credit", finalizedInvoice.InvoiceId);
        Assert.True(finalizedInvoice.Options.AutoAdvance);
        Assert.Equal("exceptionless-cancellation-invoice-in_credit", finalizedInvoice.IdempotencyKey);

        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID);
        Assert.NotNull(organization);
        Assert.Equal(_plans.FreePlan.Id, organization.PlanId);
        Assert.Null(organization.StripeSubscriptionId);
        Assert.Equal(BillingStatus.Trialing, organization.BillingStatus);
    }

    [Fact]
    public async Task ChangePlanAsync_DuplicateCancellationFailure_KeepsPrimaryPaidSubscriptionOwned()
    {
        // Arrange
        await SetPlanAndStripeCustomerIdAsync(SampleDataService.FREE_ORG_ID, _plans.SmallPlan.Id, "cus_existing");
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID);
        Assert.NotNull(organization);
        organization.StripeSubscriptionId = "sub_primary";
        await _organizationRepository.SaveAsync(organization, o => o.ImmediateConsistency().Cache());

        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription(
            "sub_duplicate", "si_duplicate", status: "active", priceId: _plans.SmallPlan.Id, createdUtc: TimeProvider.GetUtcNow().UtcDateTime.AddDays(-1)));
        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription(
            "sub_primary", "si_primary", status: "active", priceId: _plans.SmallPlan.Id, createdUtc: TimeProvider.GetUtcNow().UtcDateTime));
        StripeBillingClient.CancelSubscriptionException = new StripeException("Stripe unavailable");

        // Act
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest { PlanId = _plans.FreePlan.Id })
                .StatusCodeShouldBeOk()
            ));

        // Assert
        Assert.NotNull(result);
        Assert.False(result.Success);
        Assert.Equal("sub_duplicate", Assert.Single(StripeBillingClient.CanceledSubscriptions).SubscriptionId);

        organization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID, o => o.Cache(false));
        Assert.NotNull(organization);
        Assert.Equal(_plans.SmallPlan.Id, organization.PlanId);
        Assert.Equal("sub_primary", organization.StripeSubscriptionId);
    }

    [Fact]
    public async Task ChangePlanAsync_InterruptedCancellation_FinalizesDraftInvoiceBeforeDowngrade()
    {
        // Arrange
        await SetPlanAndStripeCustomerIdAsync(SampleDataService.FREE_ORG_ID, _plans.SmallPlan.Id, "cus_existing");
        StripeBillingClient.Invoices.Add(CreatePendingSubscriptionCreditInvoice("in_credit", "cus_existing", "sub_canceled"));
        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription("sub_canceled", "si_canceled", canceledAtUtc: TimeProvider.GetUtcNow().UtcDateTime, status: "canceled"));

        // Act
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest { PlanId = _plans.FreePlan.Id })
                .StatusCodeShouldBeOk()
            ));

        // Assert
        Assert.NotNull(result);
        Assert.True(result.Success, result.Message);
        Assert.Empty(StripeBillingClient.CanceledSubscriptions);
        Assert.Equal("in_credit", Assert.Single(StripeBillingClient.FinalizedInvoices).InvoiceId);

        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID);
        Assert.NotNull(organization);
        Assert.Equal(_plans.FreePlan.Id, organization.PlanId);
    }

    [Fact]
    public async Task ChangePlanAsync_CancellationInvoiceFinalizationFails_KeepsPaidPlanForRetry()
    {
        // Arrange
        await SetPlanAndStripeCustomerIdAsync(SampleDataService.FREE_ORG_ID, _plans.SmallPlan.Id, "cus_existing");
        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription("sub_active", "si_active", latestInvoiceId: "in_original", status: "active"));
        StripeBillingClient.CanceledSubscriptionResults["sub_active"] = CreateStripeSubscription(
            "sub_active", "si_active", TimeProvider.GetUtcNow().UtcDateTime, "in_credit");
        StripeBillingClient.Invoices.Add(CreateStripeInvoice("in_original", "cus_existing", TimeProvider.GetUtcNow().UtcDateTime));
        StripeBillingClient.Invoice = CreatePendingSubscriptionCreditInvoice("in_credit", "cus_existing", "sub_active");
        StripeBillingClient.FinalizeInvoiceException = new StripeException("Stripe unavailable");

        // Act
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest { PlanId = _plans.FreePlan.Id })
                .StatusCodeShouldBeOk()
            ));

        // Assert
        Assert.NotNull(result);
        Assert.False(result.Success);
        Assert.Single(StripeBillingClient.CanceledSubscriptions);
        Assert.Single(StripeBillingClient.FinalizedInvoices);

        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID);
        Assert.NotNull(organization);
        Assert.Equal(_plans.SmallPlan.Id, organization.PlanId);
    }

    [Fact]
    public async Task ChangePlanAsync_CancellationCreatesNoNewInvoice_DoesNotFinalizePreviousInvoice()
    {
        // Arrange
        await SetPlanAndStripeCustomerIdAsync(SampleDataService.FREE_ORG_ID, _plans.SmallPlan.Id, "cus_existing");
        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription("sub_active", "si_active", latestInvoiceId: "in_original", status: "active"));
        StripeBillingClient.CanceledSubscriptionResults["sub_active"] = CreateStripeSubscription(
            "sub_active", "si_active", TimeProvider.GetUtcNow().UtcDateTime, "in_original");
        StripeBillingClient.Invoices.Add(CreateStripeInvoice("in_original", "cus_existing", TimeProvider.GetUtcNow().UtcDateTime));

        // Act
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest { PlanId = _plans.FreePlan.Id })
                .StatusCodeShouldBeOk()
            ));

        // Assert
        Assert.NotNull(result);
        Assert.True(result.Success, result.Message);
        Assert.Equal("in_original", StripeBillingClient.LastGetInvoiceId);
        Assert.Empty(StripeBillingClient.FinalizedInvoices);
    }

    [Fact]
    public async Task ChangePlanAsync_ExistingCustomerWithPendingCredit_FinalizesCreditBeforeCreatingSubscription()
    {
        // Arrange
        await SetStripeCustomerIdAsync(SampleDataService.FREE_ORG_ID, "cus_existing");
        StripeBillingClient.Invoices.Add(CreatePendingSubscriptionCreditInvoice("in_credit", "cus_existing", "sub_canceled"));
        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription("sub_canceled", "si_canceled", canceledAtUtc: TimeProvider.GetUtcNow().UtcDateTime, status: "canceled"));

        // Act
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest
                {
                    PlanId = _plans.SmallPlan.Id,
                    StripeToken = "pm_card_visa",
                    Last4 = "4242"
                })
                .StatusCodeShouldBeOk()
            ));

        // Assert
        Assert.NotNull(result);
        Assert.True(result.Success, result.Message);
        Assert.Null(StripeBillingClient.LastAutoPagingSubscriptionListOptions?.Status);
        Assert.Equal(100, StripeBillingClient.LastAutoPagingSubscriptionListOptions?.Limit);
        Assert.Equal("cus_existing", StripeBillingClient.LastAutoPagingInvoiceListOptions?.Customer);
        Assert.Equal("draft", StripeBillingClient.LastAutoPagingInvoiceListOptions?.Status);
        Assert.Equal(100, StripeBillingClient.LastAutoPagingInvoiceListOptions?.Limit);
        Assert.Equal(["finalize:in_credit", "create-subscription"], StripeBillingClient.Calls);

        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID);
        Assert.NotNull(organization);
        Assert.Equal("sub_created", organization.StripeSubscriptionId);
    }

    [Fact]
    public async Task ChangePlanAsync_ExistingCustomerWithManualDraftCredit_DoesNotFinalizeUnrelatedInvoice()
    {
        // Arrange
        await SetStripeCustomerIdAsync(SampleDataService.FREE_ORG_ID, "cus_existing");
        StripeBillingClient.Invoices.Add(new Stripe.Invoice
        {
            Id = "in_manual_credit",
            CustomerId = "cus_existing",
            BillingReason = "manual",
            Status = "draft",
            Total = -1000
        });

        // Act
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest
                {
                    PlanId = _plans.SmallPlan.Id,
                    StripeToken = "pm_card_visa",
                    Last4 = "4242"
                })
                .StatusCodeShouldBeOk()
            ));

        // Assert
        Assert.NotNull(result);
        Assert.True(result.Success, result.Message);
        Assert.Empty(StripeBillingClient.FinalizedInvoices);
        Assert.Single(StripeBillingClient.CreatedSubscriptionOptions);
    }

    [Fact]
    public async Task ChangePlanAsync_AutoAdvancingSubscriptionCredit_FinalizesBeforeCreatingSubscription()
    {
        // Arrange
        await SetStripeCustomerIdAsync(SampleDataService.FREE_ORG_ID, "cus_existing");
        var invoice = CreatePendingSubscriptionCreditInvoice("in_credit", "cus_existing", "sub_existing");
        invoice.AutoAdvance = true;
        StripeBillingClient.Invoices.Add(invoice);
        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription("sub_existing", "si_existing", canceledAtUtc: TimeProvider.GetUtcNow().UtcDateTime, status: "canceled"));

        // Act
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest
                {
                    PlanId = _plans.SmallPlan.Id,
                    StripeToken = "pm_card_visa",
                    Last4 = "4242"
                })
                .StatusCodeShouldBeOk()
            ));

        // Assert
        Assert.NotNull(result);
        Assert.True(result.Success, result.Message);
        Assert.Equal("in_credit", Assert.Single(StripeBillingClient.FinalizedInvoices).InvoiceId);
        Assert.Single(StripeBillingClient.CreatedSubscriptionOptions);
        Assert.Equal(["finalize:in_credit", "create-subscription"], StripeBillingClient.Calls);
    }

    [Fact]
    public async Task ChangePlanAsync_PendingCreditNotAppliedToBalance_DoesNotCreateSubscription()
    {
        // Arrange
        await SetStripeCustomerIdAsync(SampleDataService.FREE_ORG_ID, "cus_existing");
        StripeBillingClient.Invoices.Add(CreatePendingSubscriptionCreditInvoice("in_credit", "cus_existing", "sub_canceled"));
        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription("sub_canceled", "si_canceled", canceledAtUtc: TimeProvider.GetUtcNow().UtcDateTime, status: "canceled"));
        StripeBillingClient.FinalizedInvoiceToReturn = new Stripe.Invoice
        {
            Id = "in_credit",
            Status = "open",
            EndingBalance = null
        };

        // Act
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest
                {
                    PlanId = _plans.SmallPlan.Id,
                    StripeToken = "pm_card_visa",
                    Last4 = "4242"
                })
                .StatusCodeShouldBeOk()
            ));

        // Assert
        Assert.NotNull(result);
        Assert.False(result.Success);
        Assert.Equal(["finalize:in_credit"], StripeBillingClient.Calls);
        Assert.Empty(StripeBillingClient.CreatedSubscriptionOptions);
    }

    [Fact]
    public async Task ChangePlanAsync_ConcurrentBillingChange_DoesNotCreateAnotherSubscription()
    {
        // Arrange
        await SetStripeCustomerIdAsync(SampleDataService.FREE_ORG_ID, "cus_existing");
        await using var planChangeLock = await _billingManager.TryAcquireOrganizationLockAsync(SampleDataService.FREE_ORG_ID);
        Assert.NotNull(planChangeLock);

        // Act
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest { PlanId = _plans.SmallPlan.Id })
                .StatusCodeShouldBeOk()
            ));

        // Assert
        Assert.NotNull(result);
        Assert.False(result.Success);
        Assert.Equal("Another billing change is already in progress. Please try again.", result.Message);
        Assert.Empty(StripeBillingClient.CreatedSubscriptionOptions);
    }

    [Fact]
    public async Task ChangePlanAsync_WithDuplicateCredit_FinalizesCreditBeforePrimaryUpdate()
    {
        // Arrange
        await SetStripeCustomerIdAsync(SampleDataService.FREE_ORG_ID, "cus_existing");
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID);
        Assert.NotNull(organization);
        organization.StripeSubscriptionId = "sub_new";
        await _organizationRepository.SaveAsync(organization, o => o.ImmediateConsistency().Cache());

        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription(
            "sub_old", "si_old", latestInvoiceId: "in_old_paid", status: "active", priceId: _plans.SmallPlan.Id, createdUtc: TimeProvider.GetUtcNow().UtcDateTime.AddDays(-1)));
        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription(
            "sub_new", "si_new", status: "active", priceId: _plans.MediumPlan.Id, createdUtc: TimeProvider.GetUtcNow().UtcDateTime));
        StripeBillingClient.Invoices.Add(new Stripe.Invoice { Id = "in_old_paid", CustomerId = "cus_existing", Status = "paid" });
        StripeBillingClient.Invoices.Add(CreatePendingSubscriptionCreditInvoice("in_duplicate_credit", "cus_existing", "sub_old"));
        StripeBillingClient.CanceledSubscriptionResults["sub_old"] = CreateStripeSubscription(
            "sub_old", "si_old", latestInvoiceId: "in_duplicate_credit", status: "canceled", priceId: _plans.SmallPlan.Id);

        // Act
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest { PlanId = _plans.SmallPlan.Id, StripeToken = "pm_card_visa", Last4 = "4242" })
                .StatusCodeShouldBeOk()
            ));

        // Assert
        Assert.NotNull(result);
        Assert.True(result.Success, result.Message);
        Assert.Empty(StripeBillingClient.CreatedSubscriptionOptions);
        Assert.Equal("sub_old", Assert.Single(StripeBillingClient.CanceledSubscriptions).SubscriptionId);
        Assert.Equal("sub_new", Assert.Single(StripeBillingClient.UpdatedSubscriptions).SubscriptionId);
        Assert.Equal(["cancel-subscription:sub_old", "finalize:in_duplicate_credit", "update-subscription:sub_new"], StripeBillingClient.Calls);

        organization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID);
        Assert.NotNull(organization);
        Assert.Equal(_plans.SmallPlan.Id, organization.PlanId);
        Assert.Equal("sub_new", organization.StripeSubscriptionId);
    }

    [Fact]
    public async Task ChangePlanAsync_CustomerUpdateFails_PreservesDuplicateSubscriptions()
    {
        // Arrange
        await SetPlanAndStripeCustomerIdAsync(SampleDataService.FREE_ORG_ID, _plans.MediumPlan.Id, "cus_existing");
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID);
        Assert.NotNull(organization);
        organization.StripeSubscriptionId = "sub_unhealthy";
        organization.StripeSubscriptionEventDate = TimeProvider.GetUtcNow().UtcDateTime;
        organization.BillingStatus = BillingStatus.Unpaid;
        organization.IsSuspended = true;
        organization.SuspensionDate = TimeProvider.GetUtcNow().UtcDateTime;
        organization.SuspensionCode = SuspensionCode.Billing;
        organization.SuspensionNotes = "The previous Stripe subscription is unpaid.";
        organization.SuspendedByUserId = "000000000000000000000000";
        await _organizationRepository.SaveAsync(organization, o => o.ImmediateConsistency().Cache());

        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription(
            "sub_unhealthy", "si_unhealthy", status: "past_due", priceId: _plans.MediumPlan.Id, createdUtc: TimeProvider.GetUtcNow().UtcDateTime.AddDays(-1)));
        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription(
            "sub_healthy", "si_healthy", status: "active", priceId: _plans.SmallPlan.Id, createdUtc: TimeProvider.GetUtcNow().UtcDateTime));
        StripeBillingClient.UpdateCustomerException = new StripeException("Stripe unavailable");

        // Act
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest { PlanId = _plans.SmallPlan.Id })
                .StatusCodeShouldBeOk()
            ));

        // Assert
        Assert.NotNull(result);
        Assert.False(result.Success);
        Assert.Empty(StripeBillingClient.CanceledSubscriptions);

        organization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID, o => o.Cache(false));
        Assert.NotNull(organization);
        Assert.Equal("sub_healthy", organization.StripeSubscriptionId);
        Assert.Null(organization.StripeSubscriptionEventDate);
        Assert.Equal(BillingStatus.Active, organization.BillingStatus);
        Assert.False(organization.IsSuspended);
        Assert.Equal(_plans.MediumPlan.Id, organization.PlanId);
    }

    [Fact]
    public async Task ChangePlanAsync_DeferredDuplicateCancellationFails_CompletesPlanChange()
    {
        // Arrange
        await SetStripeCustomerIdAsync(SampleDataService.FREE_ORG_ID, "cus_existing");
        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription(
            "sub_old", "si_old", status: "active", priceId: _plans.SmallPlan.Id, createdUtc: TimeProvider.GetUtcNow().UtcDateTime.AddDays(-1)));
        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription(
            "sub_new", "si_new", status: "active", priceId: _plans.SmallPlan.Id, createdUtc: TimeProvider.GetUtcNow().UtcDateTime));
        StripeBillingClient.CancelSubscriptionException = new StripeException("Stripe unavailable");

        // Act
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest { PlanId = _plans.SmallPlan.Id, StripeToken = "pm_card_visa", Last4 = "4242" })
                .StatusCodeShouldBeOk()
            ));

        // Assert
        Assert.NotNull(result);
        Assert.True(result.Success, result.Message);
        Assert.Equal("sub_new", Assert.Single(StripeBillingClient.CanceledSubscriptions).SubscriptionId);

        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID, o => o.Cache(false));
        Assert.NotNull(organization);
        Assert.Equal(_plans.SmallPlan.Id, organization.PlanId);
        Assert.Equal("sub_old", organization.StripeSubscriptionId);
    }

    [Fact]
    public async Task ChangePlanAsync_MultipleLiveSubscriptions_PrefersTargetPlanAndCancelsDuplicate()
    {
        // Arrange
        await SetStripeCustomerIdAsync(SampleDataService.FREE_ORG_ID, "cus_existing");
        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription(
            "sub_medium", "si_medium", status: "active", priceId: _plans.MediumPlan.Id, createdUtc: TimeProvider.GetUtcNow().UtcDateTime.AddDays(-1)));
        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription(
            "sub_small", "si_small", status: "active", priceId: _plans.SmallPlan.Id, createdUtc: TimeProvider.GetUtcNow().UtcDateTime));

        // Act
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest { PlanId = _plans.SmallPlan.Id, StripeToken = "pm_card_visa", Last4 = "4242" })
                .StatusCodeShouldBeOk()
            ));

        // Assert
        Assert.NotNull(result);
        Assert.True(result.Success, result.Message);
        Assert.Equal("sub_medium", Assert.Single(StripeBillingClient.CanceledSubscriptions).SubscriptionId);
        Assert.Empty(StripeBillingClient.UpdatedSubscriptions);

        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID);
        Assert.NotNull(organization);
        Assert.Equal(_plans.SmallPlan.Id, organization.PlanId);
        Assert.Equal("sub_small", organization.StripeSubscriptionId);
    }

    [Fact]
    public async Task ChangePlanAsync_EquivalentLiveSubscriptions_KeepsOldestHealthySubscription()
    {
        // Arrange
        await SetStripeCustomerIdAsync(SampleDataService.FREE_ORG_ID, "cus_existing");
        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription(
            "sub_old", "si_old", status: "active", priceId: _plans.SmallPlan.Id, createdUtc: TimeProvider.GetUtcNow().UtcDateTime.AddDays(-1)));
        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription(
            "sub_new", "si_new", status: "active", priceId: _plans.SmallPlan.Id, createdUtc: TimeProvider.GetUtcNow().UtcDateTime));

        // Act
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest { PlanId = _plans.SmallPlan.Id, StripeToken = "pm_card_visa", Last4 = "4242" })
                .StatusCodeShouldBeOk()
            ));

        // Assert
        Assert.NotNull(result);
        Assert.True(result.Success, result.Message);
        Assert.Equal("sub_new", Assert.Single(StripeBillingClient.CanceledSubscriptions).SubscriptionId);
        Assert.Empty(StripeBillingClient.UpdatedSubscriptions);

        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID);
        Assert.NotNull(organization);
        Assert.Equal(_plans.SmallPlan.Id, organization.PlanId);
        Assert.Equal("sub_old", organization.StripeSubscriptionId);
    }

    [Fact]
    public async Task ChangePlanAsync_CouponUpdateFails_PreservesDuplicateSubscriptions()
    {
        // Arrange
        await SetStripeCustomerIdAsync(SampleDataService.FREE_ORG_ID, "cus_existing");
        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription(
            "sub_old", "si_old", status: "active", priceId: _plans.SmallPlan.Id, createdUtc: TimeProvider.GetUtcNow().UtcDateTime.AddDays(-1)));
        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription(
            "sub_new", "si_new", status: "active", priceId: _plans.SmallPlan.Id, createdUtc: TimeProvider.GetUtcNow().UtcDateTime));
        StripeBillingClient.UpdateSubscriptionException = new StripeException("Stripe unavailable");

        // Act
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest { PlanId = _plans.SmallPlan.Id, CouponId = "coupon" })
                .StatusCodeShouldBeOk()
            ));

        // Assert
        Assert.NotNull(result);
        Assert.False(result.Success);
        Assert.Empty(StripeBillingClient.CanceledSubscriptions);
        Assert.Equal("sub_old", Assert.Single(StripeBillingClient.UpdatedSubscriptions).SubscriptionId);

        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID, o => o.Cache(false));
        Assert.NotNull(organization);
        Assert.Equal(_plans.FreePlan.Id, organization.PlanId);
        Assert.Equal("sub_old", organization.StripeSubscriptionId);
    }

    [Fact]
    public async Task ChangePlanAsync_ItemlessPrimaryUpdateFails_PreservesDuplicateSubscription()
    {
        // Arrange
        await SetStripeCustomerIdAsync(SampleDataService.FREE_ORG_ID, "cus_existing");
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID);
        Assert.NotNull(organization);
        organization.StripeSubscriptionId = "sub_empty";
        await _organizationRepository.SaveAsync(organization, o => o.ImmediateConsistency().Cache());

        var itemlessSubscription = CreateStripeSubscription(
            "sub_empty", "si_empty", status: "active", createdUtc: TimeProvider.GetUtcNow().UtcDateTime.AddDays(-1));
        itemlessSubscription.Items.Data.Clear();
        StripeBillingClient.Subscriptions.Add(itemlessSubscription);
        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription(
            "sub_valid", "si_valid", status: "active", priceId: _plans.SmallPlan.Id, createdUtc: TimeProvider.GetUtcNow().UtcDateTime));
        StripeBillingClient.UpdateSubscriptionException = new StripeException("Stripe unavailable");

        // Act
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest { PlanId = _plans.SmallPlan.Id })
                .StatusCodeShouldBeOk()
            ));

        // Assert
        Assert.NotNull(result);
        Assert.False(result.Success);
        Assert.Empty(StripeBillingClient.CanceledSubscriptions);
        Assert.Equal("sub_empty", Assert.Single(StripeBillingClient.UpdatedSubscriptions).SubscriptionId);

        organization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID, o => o.Cache(false));
        Assert.NotNull(organization);
        Assert.Equal(_plans.FreePlan.Id, organization.PlanId);
        Assert.Equal("sub_empty", organization.StripeSubscriptionId);
    }

    [Fact]
    public async Task ChangePlanAsync_IncompleteExpiredSubscription_CreatesReplacementSubscription()
    {
        // Arrange
        await SetStripeCustomerIdAsync(SampleDataService.FREE_ORG_ID, "cus_existing");
        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription(
            "sub_expired", "si_expired", status: "incomplete_expired"));

        // Act
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest
                {
                    PlanId = _plans.SmallPlan.Id,
                    StripeToken = "pm_card_visa",
                    Last4 = "4242"
                })
                .StatusCodeShouldBeOk()
            ));

        // Assert
        Assert.NotNull(result);
        Assert.True(result.Success, result.Message);
        Assert.Empty(StripeBillingClient.UpdatedSubscriptions);
        Assert.Single(StripeBillingClient.CreatedSubscriptionOptions);

        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID);
        Assert.NotNull(organization);
        Assert.Equal("sub_created", organization.StripeSubscriptionId);
    }

    [Fact]
    public async Task ChangePlanAsync_StripeBillingClientThrows_ReturnsFailure()
    {
        // Arrange
        StripeBillingClient.CreateCustomerException = new InvalidOperationException("Stripe unavailable");

        // Act
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest
                {
                    PlanId = _plans.SmallPlan.Id,
                    StripeToken = "tok_visa",
                    Last4 = "4242"
                })
                .StatusCodeShouldBeOk()
            ));

        // Assert
        Assert.NotNull(result);
        Assert.False(result.Success);
        Assert.Equal("An error occurred while changing plans. Please try again.", result.Message);
        Assert.Empty(StripeBillingClient.CreatedSubscriptionOptions);
    }

    [Fact]
    public async Task ChangePlanAsync_StripeException_ReturnsFailureWithSupportMessage()
    {
        // Arrange
        StripeBillingClient.CreateCustomerException = new StripeException("Stripe unavailable");

        // Act
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest
                {
                    PlanId = _plans.SmallPlan.Id,
                    StripeToken = "tok_visa",
                    Last4 = "4242"
                })
                .StatusCodeShouldBeOk()
            ));

        // Assert
        Assert.NotNull(result);
        Assert.False(result.Success);
        Assert.Equal("An error occurred while changing plans. Please try again or contact support.", result.Message);
        Assert.Empty(StripeBillingClient.CreatedSubscriptionOptions);
    }

    [Fact]
    public async Task ChangePlanAsync_NewCustomerSubscriptionFails_PreservesStripeCustomerForRetry()
    {
        // Arrange
        StripeBillingClient.CustomerToReturn = new Customer { Id = "cus_created" };
        StripeBillingClient.CreateSubscriptionException = new InvalidOperationException("Stripe unavailable");

        // Act
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest
                {
                    PlanId = _plans.SmallPlan.Id,
                    StripeToken = "tok_visa",
                    Last4 = "4242"
                })
                .StatusCodeShouldBeOk()
            ));

        // Assert
        Assert.NotNull(result);
        Assert.False(result.Success);
        Assert.Equal("An error occurred while changing plans. Please try again.", result.Message);

        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID);
        Assert.NotNull(organization);
        Assert.Equal("cus_created", organization.StripeCustomerId);
        Assert.Equal("4242", organization.CardLast4);
        Assert.Equal(_plans.FreePlan.Id, organization.PlanId);
        Assert.Equal(BillingStatus.Trialing, organization.BillingStatus);
    }

    [Fact]
    public async Task ChangePlanAsync_ExistingCustomerSubscriptionFails_DoesNotPersistPlanOrCardChange()
    {
        // Arrange
        await SetStripeCustomerIdAsync(SampleDataService.FREE_ORG_ID, "cus_existing");
        StripeBillingClient.Subscriptions.Add(CreateStripeSubscription("sub_active", "si_active"));
        StripeBillingClient.UpdateSubscriptionException = new InvalidOperationException("Stripe unavailable");

        // Act
        var result = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<ChangePlanResult>(r => r
                .AsFreeOrganizationUser()
                .Post()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "change-plan")
                .Content(new ChangePlanRequest
                {
                    PlanId = _plans.SmallPlan.Id,
                    StripeToken = "pm_card_visa",
                    Last4 = "4242"
                })
                .StatusCodeShouldBeOk()
            ));

        // Assert
        Assert.NotNull(result);
        Assert.False(result.Success);
        Assert.Equal("An error occurred while changing plans. Please try again.", result.Message);
        Assert.NotEmpty(StripeBillingClient.UpdatedSubscriptions);

        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID);
        Assert.NotNull(organization);
        Assert.Equal("cus_existing", organization.StripeCustomerId);
        Assert.Null(organization.CardLast4);
        Assert.Equal(_plans.FreePlan.Id, organization.PlanId);
        Assert.Equal(BillingStatus.Trialing, organization.BillingStatus);
    }

    [Fact]
    public async Task CanDownGradeAsync_TooManyUsers_ReturnsFailure()
    {
        // Arrange — test organization has 2 users (global admin + organization user); free plan allows max 1
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(organization);

        var user = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_ORG_USER_EMAIL);
        Assert.NotNull(user);

        // Act
        var result = await _billingManager.CanDownGradeAsync(organization, _plans.FreePlan, user);

        // Assert
        Assert.False(result.Success);
        Assert.Contains("remove", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("user", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CanDownGradeAsync_TooManyProjects_ReturnsFailure()
    {
        // Arrange — free organization has 1 user and 1 project; add a second project so project check fails
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID);
        Assert.NotNull(organization);

        var extraProject = new Project
        {
            Name = "Extra Project",
            OrganizationId = organization.Id,
            NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Date.AddDays(1).AddHours(1).Ticks
        };
        await _projectRepository.AddAsync(extraProject, o => o.ImmediateConsistency());

        var user = await _userRepository.GetByEmailAddressAsync(SampleDataService.FREE_USER_EMAIL);
        Assert.NotNull(user);

        // Act
        var result = await _billingManager.CanDownGradeAsync(organization, _plans.FreePlan, user);

        // Assert
        Assert.False(result.Success);
        Assert.Contains("remove", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("project", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CanDownGradeAsync_AlreadyHasFreePlan_ReturnsFailure()
    {
        // Arrange — create a second organization for the free user, so they already have 1 free organization
        var freeUser = await _userRepository.GetByEmailAddressAsync(SampleDataService.FREE_USER_EMAIL);
        Assert.NotNull(freeUser);

        var secondOrganization = new Organization { Name = "Second Organization" };
        _billingManager.ApplyBillingPlan(secondOrganization, _plans.Plans.First(p => p.Id == "EX_SMALL"), freeUser);
        secondOrganization.StripeCustomerId = "cus_test";
        secondOrganization.CardLast4 = "4242";
        secondOrganization.SubscribeDate = TimeProvider.GetUtcNow().UtcDateTime;
        secondOrganization = await _organizationRepository.AddAsync(secondOrganization, o => o.ImmediateConsistency());

        freeUser.OrganizationIds.Add(secondOrganization.Id);
        await _userRepository.SaveAsync(freeUser, o => o.ImmediateConsistency());

        // Act — try to downgrade the second organization to free plan (user already has FREE_ORG on free plan)
        var result = await _billingManager.CanDownGradeAsync(secondOrganization, _plans.FreePlan, freeUser);

        // Assert
        Assert.False(result.Success);
        Assert.Contains("free account", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CanDownGradeAsync_ValidDowngrade_ReturnsSuccess()
    {
        // Arrange — the free organization (1 user, 1 project) should be able to "downgrade" to small plan
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID);
        Assert.NotNull(organization);

        var smallPlan = _plans.Plans.FirstOrDefault(p => p.Id == "EX_SMALL");
        Assert.NotNull(smallPlan);

        var user = await _userRepository.GetByEmailAddressAsync(SampleDataService.FREE_USER_EMAIL);
        Assert.NotNull(user);

        // Act — "upgrading" from free to small, downgrade check should succeed
        var result = await _billingManager.CanDownGradeAsync(organization, smallPlan, user);

        // Assert
        Assert.True(result.Success);
    }

    [Fact]
    public Task GetInvoiceAsync_BillingDisabled_ReturnsNotFound()
    {
        // Act & Assert
        return SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", "invoice", "in_test_invoice_id")
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public async Task GetInvoiceAsync_StripeInvoice_ReturnsMappedInvoice()
    {
        // Arrange
        await SetStripeCustomerIdAsync(SampleDataService.TEST_ORG_ID, "cus_test");
        var createdUtc = new DateTime(2025, 1, 15, 12, 0, 0, DateTimeKind.Utc);
        StripeBillingClient.Invoice = CreateStripeInvoice("in_abc1234567", "cus_test", createdUtc);

        // Act
        var invoice = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<WebInvoice>(r => r
                .AsTestOrganizationUser()
                .AppendPaths("organizations", "invoice", "abc1234567")
                .StatusCodeShouldBeOk()
            ));

        // Assert
        Assert.NotNull(invoice);
        Assert.Equal("in_abc1234567", StripeBillingClient.LastGetInvoiceId);
        Assert.Equal("abc1234567", invoice.Id);
        Assert.Equal(SampleDataService.TEST_ORG_ID, invoice.OrganizationId);
        Assert.Equal(createdUtc, invoice.Date);
        Assert.True(invoice.Paid);
        Assert.Equal("paid", invoice.Status);
        Assert.Equal(15.00m, invoice.Total);
        var item = Assert.Single(invoice.Items);
        Assert.Equal(15.00m, item.Amount);
        Assert.Contains("Small Plan", item.Description, StringComparison.Ordinal);
    }

    [Fact]
    public Task GetInvoiceAsync_StripeBillingClientThrows_ReturnsNotFound()
    {
        // Arrange
        StripeBillingClient.GetInvoiceException = new InvalidOperationException("Stripe unavailable");

        // Act & Assert
        return WithBillingEnabledAsync(() =>
            SendRequestAsync(r => r
                .AsTestOrganizationUser()
                .AppendPaths("organizations", "invoice", "abc1234567")
                .StatusCodeShouldBeNotFound()
            ));
    }

    [Fact]
    public async Task GetInvoiceAsync_StripeException_ReturnsNotFound()
    {
        // Arrange
        StripeBillingClient.GetInvoiceException = new StripeException("Stripe unavailable");

        // Act
        using var response = await WithBillingEnabledAsync(() =>
            SendRequestAsync(r => r
                .AsTestOrganizationUser()
                .AppendPaths("organizations", "invoice", "abc1234567")
                .StatusCodeShouldBeNotFound()
            ));

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public Task GetInvoicesAsync_BillingDisabled_ReturnsNotFound()
    {
        // Act & Assert
        return SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "invoices")
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public async Task GetInvoicesAsync_MoreInvoicesThanOnePage_LinksReachEveryInvoiceInBothDirections()
    {
        // Arrange
        await SetStripeCustomerIdAsync(SampleDataService.TEST_ORG_ID, "cus_test");
        for (int month = 5; month >= 1; month--)
            StripeBillingClient.Invoices.Add(CreateStripeInvoice($"in_{month}", "cus_test", new DateTime(2025, month, 1, 0, 0, 0, DateTimeKind.Utc)));

        // Act
        var firstPage = await GetInvoicePageAsync("?limit=2");
        var secondPage = await GetInvoicePageAsync(firstPage.Next);
        var lastPage = await GetInvoicePageAsync(secondPage.Next);
        var previousPage = await GetInvoicePageAsync(lastPage.Previous);
        var newestPage = await GetInvoicePageAsync(previousPage.Previous);
        var stripeCursorPage = await GetInvoicePageAsync("?limit=2&after=in_4");

        // Assert
        Assert.Equal(["5", "4"], firstPage.Ids);
        Assert.Null(firstPage.Previous);
        Assert.Equal(["3", "2"], secondPage.Ids);
        Assert.NotNull(secondPage.Previous);
        Assert.Equal(["1"], lastPage.Ids);
        Assert.Null(lastPage.Next);
        Assert.Equal(["3", "2"], previousPage.Ids);
        Assert.NotNull(previousPage.Next);
        Assert.Equal(["5", "4"], newestPage.Ids);
        Assert.Null(newestPage.Previous);
        Assert.NotNull(newestPage.Next);
        Assert.Equal(["3", "2"], stripeCursorPage.Ids);
        Assert.Equal("cus_test", StripeBillingClient.LastInvoiceListOptions?.Customer);

        async Task<(string[] Ids, string? Previous, string? Next)> GetInvoicePageAsync(string? query)
        {
            var parameters = QueryHelpers.ParseQuery(query);
            var response = await WithBillingEnabledAsync(() => SendRequestAsync(r =>
            {
                r.AsTestOrganizationUser().AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "invoices").StatusCodeShouldBeOk();
                foreach (var parameter in parameters)
                    r.QueryString(parameter.Key, parameter.Value.ToString());
            }));

            var invoices = await response.DeserializeAsync<List<InvoiceGridModel>>();
            return (invoices!.Select(i => i.Id).ToArray(), GetLinkQuery(response, "previous"), GetLinkQuery(response, "next"));
        }

        static string? GetLinkQuery(HttpResponseMessage response, string relation)
        {
            if (!response.Headers.TryGetValues(HeaderNames.Link, out var links))
                return null;

            string? link = links.SingleOrDefault(l => l.EndsWith($"rel=\"{relation}\"", StringComparison.Ordinal));
            return link?[link.IndexOf('?')..link.IndexOf('>')];
        }
    }

    [Theory]
    [InlineData(100, 100)]
    [InlineData(500, 100)]
    [InlineData(0, Pagination.DefaultLimit)]
    public async Task GetInvoicesAsync_LimitOutsideStripeRange_RequestsLimitStripeAccepts(int limit, int expectedLimit)
    {
        // Arrange
        await SetStripeCustomerIdAsync(SampleDataService.TEST_ORG_ID, "cus_test");

        // Act
        await WithBillingEnabledAsync(() => SendRequestAsync(r => r
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID, "invoices")
            .QueryString("limit", limit)
            .StatusCodeShouldBeOk()));

        // Assert
        Assert.Equal(expectedLimit, StripeBillingClient.LastInvoiceListOptions?.Limit);
    }

    [Fact]
    public async Task GetInvoicesAsync_BillingEnabledOrganizationWithoutStripeCustomer_ReturnsEmptyCollection()
    {
        var invoices = await WithBillingEnabledAsync(() =>
            SendRequestAsAsync<List<InvoiceGridModel>>(r => r
                .AsFreeOrganizationUser()
                .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "invoices")
                .StatusCodeShouldBeOk()
            ));

        Assert.NotNull(invoices);
        Assert.Empty(invoices);
    }

    [Fact]
    public Task GetInvoicesAsync_BillingEnabledNonExistentOrganization_ReturnsNotFound()
    {
        return WithBillingEnabledAsync(() =>
            SendRequestAsync(r => r
                .AsGlobalAdminUser()
                .AppendPaths("organizations", "000000000000000000000000", "invoices")
                .StatusCodeShouldBeNotFound()
            ));
    }

    [Fact]
    public Task PatchAsync_AnonymousUser_ReturnsUnauthorized()
    {
        // Act & Assert
        return SendRequestAsync(r => r
            .Patch()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID)
            .Content(new NewOrganization { Name = "Unauthorized Update" })
            .StatusCodeShouldBeUnauthorized()
        );
    }

    [Fact]
    public async Task PatchAsync_CurrentOrganizationName_ReturnsUpdatedOrganization()
    {
        // Arrange
        var existingOrganization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(existingOrganization);

        // Act
        var updatedOrganization = await SendRequestAsAsync<ViewOrganization>(r => r
            .Patch()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", existingOrganization.Id)
            .Content(new NewOrganization { Name = existingOrganization.Name })
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(updatedOrganization);
        Assert.Equal(existingOrganization.Name, updatedOrganization.Name);
    }

    [Fact]
    public async Task PatchAsync_DuplicateOrganizationName_ReturnsUpdatedOrganization()
    {
        // Arrange
        var otherOrganization = await _organizationRepository.GetByIdAsync(SampleDataService.FREE_ORG_ID);
        Assert.NotNull(otherOrganization);

        // Act
        var updatedOrganization = await SendRequestAsAsync<ViewOrganization>(r => r
            .Patch()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID)
            .Content(new NewOrganization { Name = otherOrganization.Name })
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(updatedOrganization);
        Assert.Equal(otherOrganization.Name, updatedOrganization.Name);
    }

    [Fact]
    public async Task PatchAsync_EmptyName_ReturnsValidationError()
    {
        // Arrange
        var originalOrg = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(originalOrg);
        string originalName = originalOrg.Name;

        // Act
        await SendRequestAsync(r => r
            .Patch()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID)
            .Content(new NewOrganization { Name = "" })
            .StatusCodeShouldBeBadRequest()
        );

        // Assert
        var unchangedOrg = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(unchangedOrg);
        Assert.Equal(originalName, unchangedOrg.Name);
    }

    [Fact]
    public Task PatchAsync_NonExistentOrganization_ReturnsNotFound()
    {
        // Act & Assert
        return SendRequestAsync(r => r
            .Patch()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", "000000000000000000000000")
            .Content(new NewOrganization { Name = "Nope" })
            .StatusCodeShouldBeNotFound()
        );
    }

    [Fact]
    public async Task PatchAsync_UpdateName_ReturnsUpdatedOrganization()
    {
        // Arrange
        var originalOrg = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(originalOrg);

        // Act
        var updated = await SendRequestAsAsync<ViewOrganization>(r => r
            .Patch()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID)
            .Content(new NewOrganization { Name = "Updated Acme" })
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(updated);
        Assert.Equal(SampleDataService.TEST_ORG_ID, updated.Id);
        Assert.Equal("Updated Acme", updated.Name);
        Assert.True(updated.UpdatedUtc >= originalOrg.UpdatedUtc);

        var persisted = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(persisted);
        Assert.Equal("Updated Acme", persisted.Name);
    }

    [Fact]
    public async Task PatchAsync_EmptyJsonBody_ReturnsOriginalOrganizationUnchanged()
    {
        // Arrange
        var originalOrganization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.NotNull(originalOrganization);

        // Act
        var updated = await SendRequestAsAsync<ViewOrganization>(r => r
            .Patch()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID)
            .Content("{}", "application/json")
            .StatusCodeShouldBeOk()
        );

        // Assert
        Assert.NotNull(updated);
        Assert.Equal(originalOrganization.Name, updated.Name);
        Assert.Equal(originalOrganization.UpdatedUtc, updated.UpdatedUtc);
    }

    [Fact]
    public async Task PatchAsync_BudgetAlertThresholds_ChangesThemOnlyWhenGivenAList()
    {
        // Arrange
        var set = await PatchAsync(/* language=json */ """{"budget_alert_thresholds":[80,50,80]}""");

        // Act
        var renamed = await PatchAsync(/* language=json */ """{"name":"Renamed Organization"}""");
        var setToNull = await PatchAsync(/* language=json */ """{"budget_alert_thresholds":null}""");
        var cleared = await PatchAsync(/* language=json */ """{"budget_alert_thresholds":[]}""");

        // Assert
        Assert.Equal([50, 80], set?.BudgetAlertThresholds);
        Assert.Equal([50, 80], renamed?.BudgetAlertThresholds);
        Assert.Equal([50, 80], setToNull?.BudgetAlertThresholds);
        Assert.Equal([], cleared?.BudgetAlertThresholds);
        Assert.Equal("Renamed Organization", cleared?.Name);

        Task<ViewOrganization?> PatchAsync(string json) => SendRequestAsAsync<ViewOrganization>(r => r
            .Patch()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID)
            .Content(json, "application/json")
            .StatusCodeShouldBeOk());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("100")]
    [InlineData("10,20,30,40,50,60")]
    public async Task PatchAsync_InvalidBudgetAlertThresholds_ReturnsValidationError(string thresholds)
    {
        // Arrange
        string json = $$"""{"budget_alert_thresholds":[{{thresholds}}]}""";

        // Act
        var problem = await SendRequestAsAsync<HttpValidationProblemDetails>(r => r
            .Patch()
            .AsTestOrganizationUser()
            .AppendPaths("organizations", SampleDataService.TEST_ORG_ID)
            .Content(json, "application/json")
            .StatusCodeShouldBeUnprocessableEntity()
        );

        // Assert
        Assert.Equal("budget_alert_thresholds", Assert.Single(problem!.Errors).Key);
        var organization = await _organizationRepository.GetByIdAsync(SampleDataService.TEST_ORG_ID);
        Assert.Empty(organization!.BudgetAlertThresholds);
    }

    [Fact]
    public async Task PostAsync_FirstOrganizationWithBillingEnabled_StartsTrialAndAllowsOnlyOne()
    {
        // Arrange
        const string password = "Trial password";
        var user = await CreateUserAsync("trial-owner@exceptionless.test", password, isEmailAddressVerified: true);
        var utcNow = TimeProvider.GetUtcNow().UtcDateTime;

        // Act
        (ViewOrganization? organizationView, Microsoft.AspNetCore.Mvc.ProblemDetails? secondOrganizationProblem) = await WithBillingEnabledAsync(async () =>
        {
            var created = await SendRequestAsAsync<ViewOrganization>(r => r
                .BasicAuthorization(user.EmailAddress, password)
                .Post()
                .AppendPath("organizations")
                .Content(new NewOrganization { Name = "Trial Organization" })
                .StatusCodeShouldBeCreated()
            );

            var problem = await SendRequestAsAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>(r => r
                .BasicAuthorization(user.EmailAddress, password)
                .Post()
                .AppendPath("organizations")
                .Content(new NewOrganization { Name = "Second Organization" })
                .StatusCodeShouldBeUpgradeRequired()
            );

            return ((ViewOrganization?)created, (Microsoft.AspNetCore.Mvc.ProblemDetails?)problem);
        });

        // Assert
        Assert.NotNull(organizationView);
        Assert.Equal(_plans.TrialPlan.Id, organizationView.PlanId);
        Assert.True(organizationView.HasPremiumFeatures);
        Assert.Equal(_plans.MediumPlan.MaxEventsPerMonth, organizationView.MaxEventsPerMonth);
        Assert.NotNull(organizationView.TrialEndsUtc);
        Assert.InRange(organizationView.TrialEndsUtc.Value, utcNow.AddDays(14).AddMinutes(-1), utcNow.AddDays(14).AddMinutes(1));
        Assert.NotNull(secondOrganizationProblem);

        var updatedUser = await _userRepository.GetByIdAsync(user.Id);
        Assert.NotNull(updatedUser);
        Assert.NotNull(updatedUser.TrialStartedUtc);
    }

    [Fact]
    public async Task PostAsync_ConcurrentFirstOrganizations_StartsOnlyOneTrial()
    {
        // Arrange
        const string password = "Trial password";
        var user = await CreateUserAsync("concurrent-trial@exceptionless.test", password, isEmailAddressVerified: true);

        // Act
        var statusCodes = await WithBillingEnabledAsync(async () =>
        {
            using var client = CreateHttpClient();
            client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{user.EmailAddress}:{password}")));
            var responses = await Task.WhenAll(Enumerable.Range(0, 3).Select(index => client.PostAsync("organizations",
                System.Net.Http.Json.JsonContent.Create(new { name = $"Concurrent Organization {index}" }), TestCancellationToken)));

            return responses.Select(response => response.StatusCode).ToList();
        });

        // Assert
        Assert.Single(statusCodes, HttpStatusCode.Created);
        Assert.Equal(2, statusCodes.Count(statusCode => statusCode is HttpStatusCode.UpgradeRequired));

        await RefreshDataAsync();
        var updatedUser = await _userRepository.GetByIdAsync(user.Id);
        Assert.NotNull(updatedUser);
        var organizationId = Assert.Single(updatedUser.OrganizationIds);
        var organization = await _organizationRepository.GetByIdAsync(organizationId);
        Assert.NotNull(organization);
        Assert.Equal(_plans.TrialPlan.Id, organization.PlanId);
        Assert.Equal(user.Id, organization.CreatedByUserId);
    }

    [Fact]
    public async Task PostAsync_AfterMemberDowngradesCreatorsTrial_CreatorStillOwnsFreeOrganization()
    {
        // Arrange
        const string ownerPassword = "Owner password";
        var owner = await CreateUserAsync("downgraded-trial-owner@exceptionless.test", ownerPassword, isEmailAddressVerified: true);
        var trialOrganization = await CreateTrialOrganizationAsync(owner);
        const string memberPassword = "Member password";
        var member = await CreateUserAsync("downgrading-member@exceptionless.test", memberPassword, isEmailAddressVerified: true);
        member.OrganizationIds.Add(trialOrganization.Id);
        await _userRepository.SaveAsync(member, o => o.ImmediateConsistency());

        // Act
        var (ownerStatusCode, memberOrganization) = await WithBillingEnabledAsync(async () =>
        {
            await SendRequestAsync(r => r
                .BasicAuthorization(member.EmailAddress, memberPassword)
                .Post()
                .AppendPaths("organizations", trialOrganization.Id, "change-plan")
                .Content(new ChangePlanRequest { PlanId = _plans.FreePlan.Id })
                .StatusCodeShouldBeOk()
            );

            var ownerResponse = await SendRequestAsync(r => r
                .BasicAuthorization(owner.EmailAddress, ownerPassword)
                .Post()
                .AppendPath("organizations")
                .Content(new NewOrganization { Name = "Second Owner Organization" })
                .StatusCodeShouldBeUpgradeRequired()
            );

            var created = await SendRequestAsAsync<ViewOrganization>(r => r
                .BasicAuthorization(member.EmailAddress, memberPassword)
                .Post()
                .AppendPath("organizations")
                .Content(new NewOrganization { Name = "Member Organization" })
                .StatusCodeShouldBeCreated()
            );

            return (ownerResponse.StatusCode, created);
        });

        // Assert
        Assert.Equal(HttpStatusCode.UpgradeRequired, ownerStatusCode);
        Assert.NotNull(memberOrganization);
        Assert.Equal(_plans.FreePlan.Id, memberOrganization.PlanId);
    }

    [Fact]
    public async Task PostAsync_CreatorWhoLeftTheirTrialOrganization_CannotCreateAnotherFreeOrganization()
    {
        // Arrange
        const string password = "Owner password";
        var owner = await CreateUserAsync("departed-trial-owner@exceptionless.test", password, isEmailAddressVerified: true);
        var trialOrganization = await CreateTrialOrganizationAsync(owner);
        owner.OrganizationIds.Remove(trialOrganization.Id);
        await _userRepository.SaveAsync(owner, o => o.ImmediateConsistency());

        // Act
        using var response = await WithBillingEnabledAsync(() => SendRequestAsync(r => r
            .BasicAuthorization(owner.EmailAddress, password)
            .Post()
            .AppendPath("organizations")
            .Content(new NewOrganization { Name = "Another Free Organization" })
            .StatusCodeShouldBeUpgradeRequired()
        ));

        // Assert
        Assert.Equal(HttpStatusCode.UpgradeRequired, response.StatusCode);
    }

    [Fact]
    public async Task PostAsync_OwnerWithManyPaidOrganizationsAndOneFree_CannotCreateAnotherFreeOrganization()
    {
        // Arrange
        const string password = "Owner password";
        var owner = await CreateUserAsync("many-organizations-owner@exceptionless.test", password, isEmailAddressVerified: true);
        var organizations = Enumerable.Range(0, 101).Select(index =>
        {
            var paidOrganization = new Organization { Name = $"Paid Organization {index}", CreatedByUserId = owner.Id, StripeCustomerId = $"cus_{index}", CardLast4 = "4242", SubscribeDate = TimeProvider.GetUtcNow().UtcDateTime };
            _billingManager.ApplyBillingPlan(paidOrganization, _plans.SmallPlan, owner);
            return paidOrganization;
        }).ToList();
        var freeOrganization = new Organization { Name = "Only Free Organization", CreatedByUserId = owner.Id };
        _billingManager.ApplyBillingPlan(freeOrganization, _plans.FreePlan, owner);
        organizations.Add(freeOrganization);
        await _organizationRepository.AddAsync(organizations, o => o.ImmediateConsistency());

        // Act
        using var response = await WithBillingEnabledAsync(() => SendRequestAsync(r => r
            .BasicAuthorization(owner.EmailAddress, password)
            .Post()
            .AppendPath("organizations")
            .Content(new NewOrganization { Name = "Second Free Organization" })
            .StatusCodeShouldBeUpgradeRequired()
        ));

        // Assert
        Assert.Equal(HttpStatusCode.UpgradeRequired, response.StatusCode);
    }

    [Fact]
    public async Task ChangePlanAsync_ConcurrentDowngradesOfTwoOwnedOrganizations_AllowsOnlyOneFree()
    {
        // Arrange
        const string password = "Owner password";
        var owner = await CreateUserAsync("concurrent-downgrade-owner@exceptionless.test", password, isEmailAddressVerified: true);
        var organizationIds = new List<string>();
        for (int index = 0; index < 2; index++)
        {
            var paidOrganization = new Organization { Name = $"Concurrent Paid Organization {index}", CreatedByUserId = owner.Id, StripeCustomerId = $"cus_concurrent_{index}", CardLast4 = "4242", SubscribeDate = TimeProvider.GetUtcNow().UtcDateTime };
            _billingManager.ApplyBillingPlan(paidOrganization, _plans.SmallPlan, owner);
            var organization = await AddMemberOrganizationAsync(owner, paidOrganization);
            organizationIds.Add(organization.Id);
        }

        // Act
        var results = await WithBillingEnabledAsync(async () =>
        {
            using var client = CreateHttpClient();
            client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{owner.EmailAddress}:{password}")));
            var responses = await Task.WhenAll(organizationIds.Select(organizationId => client.PostAsync($"organizations/{organizationId}/change-plan",
                System.Net.Http.Json.JsonContent.Create(new { plan_id = _plans.FreePlan.Id }), TestCancellationToken)));

            var results = await Task.WhenAll(responses.Select(response => response.DeserializeAsync<ChangePlanResult>()));
            return results;
        });

        // Assert
        Assert.Single(results, result => result?.Success is true);
        await RefreshDataAsync();
        var organizations = await _organizationRepository.GetByIdsAsync(organizationIds);
        Assert.Single(organizations, organization => String.Equals(organization.PlanId, _plans.FreePlan.Id, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ChangePlanAsync_MemberDowngradesOwnersSecondOrganizationToFree_ReturnsFailure()
    {
        // Arrange
        var owner = await CreateUserAsync("two-organization-owner@exceptionless.test", "Owner password", isEmailAddressVerified: true);
        var freeOrganization = new Organization { Name = "Owner Free Organization", CreatedByUserId = owner.Id };
        _billingManager.ApplyBillingPlan(freeOrganization, _plans.FreePlan, owner);
        await AddMemberOrganizationAsync(owner, freeOrganization);

        var paidOrganization = new Organization { Name = "Owner Paid Organization", CreatedByUserId = owner.Id, StripeCustomerId = "cus_owner", CardLast4 = "4242", SubscribeDate = TimeProvider.GetUtcNow().UtcDateTime };
        _billingManager.ApplyBillingPlan(paidOrganization, _plans.SmallPlan, owner);
        paidOrganization = await AddMemberOrganizationAsync(owner, paidOrganization);

        const string memberPassword = "Member password";
        var member = await CreateUserAsync("downgrading-paid-member@exceptionless.test", memberPassword, isEmailAddressVerified: true);
        member.OrganizationIds.Add(paidOrganization.Id);
        await _userRepository.SaveAsync(member, o => o.ImmediateConsistency());

        // Act
        var result = await WithBillingEnabledAsync<ChangePlanResult?>(() => SendRequestAsAsync<ChangePlanResult>(r => r
            .BasicAuthorization(member.EmailAddress, memberPassword)
            .Post()
            .AppendPaths("organizations", paidOrganization.Id, "change-plan")
            .Content(new ChangePlanRequest { PlanId = _plans.FreePlan.Id })
            .StatusCodeShouldBeOk()
        ));

        // Assert
        Assert.NotNull(result);
        Assert.False(result.Success);
        Assert.Contains("free account", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PostAsync_UserWhoAlreadyStartedTrial_GetsFreePlan()
    {
        // Arrange
        const string password = "Trial password";
        var user = await CreateUserAsync("already-trialed@exceptionless.test", password, isEmailAddressVerified: true, trialStartedUtc: TimeProvider.GetUtcNow().UtcDateTime.AddMonths(-1));

        // Act
        var organizationView = await WithBillingEnabledAsync<ViewOrganization?>(() => SendRequestAsAsync<ViewOrganization>(r => r
            .BasicAuthorization(user.EmailAddress, password)
            .Post()
            .AppendPath("organizations")
            .Content(new NewOrganization { Name = "No Second Trial" })
            .StatusCodeShouldBeCreated()
        ));

        // Assert
        Assert.NotNull(organizationView);
        Assert.Equal(_plans.FreePlan.Id, organizationView.PlanId);
        Assert.Null(organizationView.TrialEndsUtc);
    }

    [Fact]
    public async Task PostAsync_OwnerOfPaidOrganization_GetsFreePlan()
    {
        // Arrange
        const string password = "Trial password";
        var user = await CreateUserAsync("paid-owner@exceptionless.test", password, isEmailAddressVerified: true);
        var paidOrganization = new Organization { Name = "Paid Organization", CreatedByUserId = user.Id, StripeCustomerId = "cus_paid", CardLast4 = "4242", SubscribeDate = TimeProvider.GetUtcNow().UtcDateTime };
        _billingManager.ApplyBillingPlan(paidOrganization, _plans.SmallPlan, user);
        await AddMemberOrganizationAsync(user, paidOrganization);

        // Act
        var organizationView = await WithBillingEnabledAsync<ViewOrganization?>(() => SendRequestAsAsync<ViewOrganization>(r => r
            .BasicAuthorization(user.EmailAddress, password)
            .Post()
            .AppendPath("organizations")
            .Content(new NewOrganization { Name = "Existing Owner Organization" })
            .StatusCodeShouldBeCreated()
        ));

        // Assert
        Assert.NotNull(organizationView);
        Assert.Equal(_plans.FreePlan.Id, organizationView.PlanId);
    }

    [Fact]
    public async Task PostAsync_MemberOfSomeoneElsesOrganization_GetsFreePlanInsteadOfTrial()
    {
        // Arrange
        var owner = await CreateUserAsync("trial-team-owner@exceptionless.test", "Owner password", isEmailAddressVerified: true);
        var trialOrganization = await CreateTrialOrganizationAsync(owner);
        const string password = "Member password";
        var member = await CreateUserAsync("trial-team-member@exceptionless.test", password, isEmailAddressVerified: true);
        member.OrganizationIds.Add(trialOrganization.Id);
        await _userRepository.SaveAsync(member, o => o.ImmediateConsistency());

        // Act
        var organizationView = await WithBillingEnabledAsync<ViewOrganization?>(() => SendRequestAsAsync<ViewOrganization>(r => r
            .BasicAuthorization(member.EmailAddress, password)
            .Post()
            .AppendPath("organizations")
            .Content(new NewOrganization { Name = "Member Organization" })
            .StatusCodeShouldBeCreated()
        ));

        // Assert
        Assert.NotNull(organizationView);
        Assert.Equal(_plans.FreePlan.Id, organizationView.PlanId);
    }

    [Fact]
    public async Task ChangePlanAsync_TrialToPaidPlan_StartsBillingAndEndsTrial()
    {
        // Arrange
        const string password = "Trial password";
        var user = await CreateUserAsync("trial-upgrade@exceptionless.test", password, isEmailAddressVerified: true);
        var organization = await CreateTrialOrganizationAsync(user);
        StripeBillingClient.CustomerToReturn = new Customer { Id = "cus_trial" };

        // Act
        var result = await WithBillingEnabledAsync<ChangePlanResult?>(() => SendRequestAsAsync<ChangePlanResult>(r => r
            .BasicAuthorization(user.EmailAddress, password)
            .Post()
            .AppendPaths("organizations", organization.Id, "change-plan")
            .Content(new ChangePlanRequest { PlanId = _plans.MediumPlan.Id, StripeToken = "tok_visa", Last4 = "4242" })
            .StatusCodeShouldBeOk()
        ));

        // Assert
        Assert.NotNull(result);
        Assert.True(result.Success, result.Message);
        var subscription = Assert.Single(StripeBillingClient.CreatedSubscriptionOptions);
        Assert.Equal(_plans.MediumPlan.Id, Assert.Single(subscription.Items).Price);
        Assert.Null(subscription.TrialEnd);

        var updated = await _organizationRepository.GetByIdAsync(organization.Id);
        Assert.NotNull(updated);
        Assert.Equal(_plans.MediumPlan.Id, updated.PlanId);
        Assert.Equal(BillingStatus.Active, updated.BillingStatus);
    }

    [Fact]
    public async Task ChangePlanAsync_TrialToFreePlan_EndsTrialWithoutStripe()
    {
        // Arrange
        const string password = "Trial password";
        var user = await CreateUserAsync("trial-downgrade@exceptionless.test", password, isEmailAddressVerified: true);
        var organization = await CreateTrialOrganizationAsync(user);

        // Act
        var result = await WithBillingEnabledAsync<ChangePlanResult?>(() => SendRequestAsAsync<ChangePlanResult>(r => r
            .BasicAuthorization(user.EmailAddress, password)
            .Post()
            .AppendPaths("organizations", organization.Id, "change-plan")
            .Content(new ChangePlanRequest { PlanId = _plans.FreePlan.Id })
            .StatusCodeShouldBeOk()
        ));

        // Assert
        Assert.NotNull(result);
        Assert.True(result.Success, result.Message);
        Assert.Empty(StripeBillingClient.CreatedSubscriptionOptions);

        var updated = await _organizationRepository.GetByIdAsync(organization.Id);
        Assert.NotNull(updated);
        Assert.Equal(_plans.FreePlan.Id, updated.PlanId);
        Assert.False(updated.HasPremiumFeatures);
    }

    [Fact]
    public async Task AddUserAsync_UnverifiedInviterWithBillingEnabled_ReturnsForbidden()
    {
        // Arrange
        const string emailAddress = "new.member@localhost";

        // Act
        using var response = await WithBillingEnabledAsync(() => SendRequestAsync(r => r
            .AsFreeOrganizationUser()
            .Post()
            .AppendPaths("organizations", SampleDataService.FREE_ORG_ID, "users", emailAddress)
            .StatusCodeShouldBeForbidden()
        ));

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AddUserAsync_DailyInviteLimitReached_ReturnsTooManyRequests()
    {
        // Arrange
        const string password = "Trial password";
        var user = await CreateUserAsync("trial-inviter@exceptionless.test", password, isEmailAddressVerified: true);
        var organization = await CreateTrialOrganizationAsync(user);
        int dailyLimit = _options.BillingOptions.FreeInviteDailyLimit;
        var statusCodes = new List<HttpStatusCode>();

        // Act
        await WithBillingEnabledAsync(async () =>
        {
            for (int index = 0; index < dailyLimit; index++)
            {
                using var response = await SendRequestAsync(r => r
                    .BasicAuthorization(user.EmailAddress, password)
                    .Post()
                    .AppendPaths("organizations", organization.Id, "users", $"invitee-{index}@exceptionless.test")
                    .StatusCodeShouldBeOk()
                );
                statusCodes.Add(response.StatusCode);
            }

            using var rejected = await SendRequestAsync(r => r
                .BasicAuthorization(user.EmailAddress, password)
                .Post()
                .AppendPaths("organizations", organization.Id, "users", "one-too-many@exceptionless.test")
                .ExpectedStatus(HttpStatusCode.TooManyRequests)
            );
            statusCodes.Add(rejected.StatusCode);
        });

        // Assert
        Assert.Equal(dailyLimit, statusCodes.Count(status => status is HttpStatusCode.OK));
        Assert.Equal(HttpStatusCode.TooManyRequests, statusCodes[^1]);
    }

    [Theory]
    [InlineData("alias-owner@exceptionless.test", "alias-owner+second@exceptionless.test")]
    [InlineData("alias.owner@gmail.com", "aliasowner+trial@googlemail.com")]
    public async Task PostAsync_AliasOfMailboxThatStartedTrial_GetsFreePlan(string firstEmail, string aliasEmail)
    {
        // Arrange
        const string password = "Alias password";
        var first = await CreateUserAsync(firstEmail, password, isEmailAddressVerified: true);
        var alias = await CreateUserAsync(aliasEmail, password, isEmailAddressVerified: true);

        // Act
        var (firstOrganization, aliasOrganization) = await WithBillingEnabledAsync(async () =>
        {
            var created = await CreateOrganizationAsync(first, password, "First Organization");
            var aliased = await CreateOrganizationAsync(alias, password, "Alias Organization");
            return (created, aliased);
        });

        // Assert
        Assert.Equal(_plans.TrialPlan.Id, firstOrganization?.PlanId);
        Assert.Equal(_plans.FreePlan.Id, aliasOrganization?.PlanId);

        var aliasUser = await _userRepository.GetByIdAsync(alias.Id);
        Assert.NotNull(aliasUser);
        Assert.Null(aliasUser.TrialStartedUtc);
    }

    [Theory]
    [InlineData(364, "EX_FREE")]
    [InlineData(365, "EX_TRIAL")]
    public async Task PostAsync_MailboxRegisteredAgainAfterDeletingTrialAccount_GetsTrialOnlyAfterRetention(int daysLater, string expectedPlanId)
    {
        // Arrange
        const string password = "Returning password";
        var original = await CreateUserAsync("returning@exceptionless.test", password, isEmailAddressVerified: true);
        var trialOrganization = await WithBillingEnabledAsync(() => CreateOrganizationAsync(original, password, "Original Organization"));
        Assert.Equal(_plans.TrialPlan.Id, trialOrganization?.PlanId);

        await SendRequestAsync(request => request.BasicAuthorization(original.EmailAddress, password).Delete()
            .AppendPaths("organizations", trialOrganization!.Id).StatusCodeShouldBeAccepted());
        await SendRequestAsync(request => request.BasicAuthorization(original.EmailAddress, password).Delete()
            .AppendPaths("users", "me").StatusCodeShouldBeAccepted());
        TimeProvider.Advance(TimeSpan.FromDays(daysLater));
        var returning = await CreateUserAsync("returning@exceptionless.test", password, isEmailAddressVerified: true);

        // Act
        var organization = await WithBillingEnabledAsync(() => CreateOrganizationAsync(returning, password, "Returning Organization"));

        // Assert
        Assert.Equal(expectedPlanId, organization?.PlanId);
    }

    [Fact]
    public async Task PostAsync_ConcurrentAliasesOfOneMailbox_StartsOnlyOneTrial()
    {
        // Arrange
        const string password = "Alias password";
        var users = new List<User>();
        foreach (string email in new[] { "burst@exceptionless.test", "burst+one@exceptionless.test", "burst+two@exceptionless.test" })
        {
            var user = await CreateUserAsync(email, password, isEmailAddressVerified: true);
            users.Add(user);
        }

        // Act
        var organizations = await WithBillingEnabledAsync(() => Task.WhenAll(users.Select((user, index) => CreateOrganizationAsync(user, password, $"Burst Organization {index}"))));

        // Assert
        Assert.All(organizations, Assert.NotNull);
        Assert.Single(organizations, organization => String.Equals(organization!.PlanId, _plans.TrialPlan.Id, StringComparison.Ordinal));
        Assert.Equal(2, organizations.Count(organization => String.Equals(organization!.PlanId, _plans.FreePlan.Id, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task PostAsync_DisposableEmailDomain_GetsFreePlan()
    {
        // Arrange
        const string password = "Disposable password";
        var user = await CreateUserAsync("throwaway@mailinator.com", password, isEmailAddressVerified: true);

        // Act
        var organization = await WithBillingEnabledAsync(() => CreateOrganizationAsync(user, password, "Disposable Organization"));

        // Assert
        Assert.Equal(_plans.FreePlan.Id, organization?.PlanId);
    }

    [Fact]
    public async Task PostAsync_AdminBlockedEmailDomain_BlocksSubdomainsAndReplacesDefaults()
    {
        // Arrange
        var settingsService = GetService<SystemSettingsService>();
        await settingsService.UpdateAsync(TestConstants.UserId, settings => settings.TrialBlockedEmailDomains = ["blocked.test"]);
        const string password = "Blocked password";
        var blocked = await CreateUserAsync("someone@mail.blocked.test", password, isEmailAddressVerified: true);
        var previouslyBlocked = await CreateUserAsync("allowed@mailinator.com", password, isEmailAddressVerified: true);

        // Act
        var (blockedOrganization, allowedOrganization) = await WithBillingEnabledAsync(async () =>
        {
            var blockedCreated = await CreateOrganizationAsync(blocked, password, "Blocked Organization");
            var allowedCreated = await CreateOrganizationAsync(previouslyBlocked, password, "Allowed Organization");
            return (blockedCreated, allowedCreated);
        });

        // Assert
        Assert.Equal(_plans.FreePlan.Id, blockedOrganization?.PlanId);
        Assert.Equal(_plans.TrialPlan.Id, allowedOrganization?.PlanId);
    }

    [Fact]
    public async Task PostAsync_MemberOfLegacyFreeOrganization_CannotCreateAnotherFreeOrganization()
    {
        // Arrange
        const string password = "Legacy password";
        var user = await CreateUserAsync("legacy-member@exceptionless.test", password, isEmailAddressVerified: true);
        var legacy = new Organization { Name = "Legacy Free Organization", BillingChangedByUserId = TestConstants.UserId };
        _billingManager.ApplyBillingPlan(legacy, _plans.FreePlan);
        await AddMemberOrganizationAsync(user, legacy);

        // Act
        using var response = await WithBillingEnabledAsync(() => SendRequestAsync(r => r
            .BasicAuthorization(user.EmailAddress, password)
            .Post()
            .AppendPath("organizations")
            .Content(new NewOrganization { Name = "Second Free Organization" })
            .StatusCodeShouldBeUpgradeRequired()
        ));

        // Assert
        Assert.Equal(HttpStatusCode.UpgradeRequired, response.StatusCode);
    }

    [Fact]
    public async Task ChangePlanAsync_LegacyOrganizationToFreeWhileMemberOfAnotherLegacyFree_ReturnsFailure()
    {
        // Arrange
        const string password = "Legacy password";
        var user = await CreateUserAsync("legacy-downgrader@exceptionless.test", password, isEmailAddressVerified: true);
        var legacyFree = new Organization { Name = "Legacy Free Organization" };
        _billingManager.ApplyBillingPlan(legacyFree, _plans.FreePlan);
        await AddMemberOrganizationAsync(user, legacyFree);
        var legacyPaid = CreatePaidOrganization("Legacy Paid Organization");
        legacyPaid = await AddMemberOrganizationAsync(user, legacyPaid);

        // Act
        var result = await WithBillingEnabledAsync(() => SendRequestAsAsync<ChangePlanResult>(r => r
            .BasicAuthorization(user.EmailAddress, password)
            .Post()
            .AppendPaths("organizations", legacyPaid.Id, "change-plan")
            .Content(new ChangePlanRequest { PlanId = _plans.FreePlan.Id })
            .StatusCodeShouldBeOk()
        ));

        // Assert
        Assert.NotNull(result);
        Assert.False(result.Success);
        var unchanged = await _organizationRepository.GetByIdAsync(legacyPaid.Id);
        Assert.Equal(_plans.SmallPlan.Id, unchanged?.PlanId);
    }

    [Fact]
    public async Task AddUserAsync_PaidOrganizationWithUnverifiedInviter_AddsInvitesWithoutDailyLimit()
    {
        // Arrange
        const string password = "Paid password";
        var user = await CreateUserAsync("paid-inviter@exceptionless.test", password, isEmailAddressVerified: false);
        var organization = CreatePaidOrganization("Paid Organization");
        organization.CreatedByUserId = user.Id;
        organization = await AddMemberOrganizationAsync(user, organization);
        int freeDailyLimit = _options.BillingOptions.FreeInviteDailyLimit;
        var statusCodes = new List<HttpStatusCode>();

        // Act
        await WithBillingEnabledAsync(async () =>
        {
            for (int index = 0; index <= freeDailyLimit; index++)
            {
                using var response = await SendRequestAsync(r => r
                    .BasicAuthorization(user.EmailAddress, password)
                    .Post()
                    .AppendPaths("organizations", organization.Id, "users", $"paid-invitee-{index}@exceptionless.test")
                    .StatusCodeShouldBeOk()
                );
                statusCodes.Add(response.StatusCode);
            }
        });

        // Assert
        Assert.Equal(freeDailyLimit + 1, statusCodes.Count);
        Assert.All(statusCodes, status => Assert.Equal(HttpStatusCode.OK, status));
    }

    private Organization CreatePaidOrganization(string name)
    {
        var organization = new Organization
        {
            Name = name,
            StripeCustomerId = "cus_test",
            CardLast4 = "4242",
            SubscribeDate = TimeProvider.GetUtcNow().UtcDateTime,
            BillingChangedByUserId = TestConstants.UserId
        };
        _billingManager.ApplyBillingPlan(organization, _plans.SmallPlan);
        return organization;
    }

    private Task<ViewOrganization?> CreateOrganizationAsync(User user, string password, string name)
        => SendRequestAsAsync<ViewOrganization>(r => r
            .BasicAuthorization(user.EmailAddress, password)
            .Post()
            .AppendPath("organizations")
            .Content(new NewOrganization { Name = name })
            .StatusCodeShouldBeCreated()
        );

    private Task<User> CreateUserAsync(string email, string password, bool isEmailAddressVerified, DateTime? trialStartedUtc = null)
    {
        string salt = StringExtensions.GetRandomString(16);
        var user = new User
        {
            EmailAddress = email,
            FullName = "Trial User",
            Password = password.ToSaltedHash(salt),
            Salt = salt,
            TrialStartedUtc = trialStartedUtc
        };
        user.Roles.Add(AuthorizationRoles.Client);
        user.Roles.Add(AuthorizationRoles.User);
        if (isEmailAddressVerified)
            user.MarkEmailAddressVerified();
        else
            user.ResetVerifyEmailAddressTokenAndExpiration(TimeProvider);

        return _userRepository.AddAsync(user, o => o.ImmediateConsistency());
    }

    [Fact]
    public async Task PostAsync_TrialClaimWriteFails_DoesNotCreateOrganizationAndAllowsRetry()
    {
        // Arrange
        const string password = "Trial password";
        var user = await CreateUserAsync("claim-failure@example.test", password, isEmailAddressVerified: true);
        var claims = GetService<ITrialClaimRepository>();
        bool failClaim = true;
        using var handler = claims.DocumentsAdding.AddHandler((_, _) => failClaim
            ? Task.FromException(new IOException("Trial claim store is unavailable"))
            : Task.CompletedTask);

        // Act
        using var failed = await WithBillingEnabledAsync(() => SendRequestAsync(request => request
            .BasicAuthorization(user.EmailAddress, password).Post().AppendPath("organizations")
            .Content(new NewOrganization { Name = "Trial after recovery" }).ExpectedStatus(HttpStatusCode.InternalServerError)));
        var afterFailure = await _userRepository.GetByIdAsync(user.Id);
        var organizationsAfterFailure = await _organizationRepository.CountAsync(query => query.FieldEquals(value => value.CreatedByUserId, user.Id));
        failClaim = false;
        var retried = await WithBillingEnabledAsync(() => SendRequestAsAsync<ViewOrganization>(request => request
            .BasicAuthorization(user.EmailAddress, password).Post().AppendPath("organizations")
            .Content(new NewOrganization { Name = "Trial after recovery" }).StatusCodeShouldBeCreated()));
        var afterRetry = await _userRepository.GetByIdAsync(user.Id);

        // Assert
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.NotNull(afterFailure);
        Assert.Empty(afterFailure.OrganizationIds);
        Assert.Null(afterFailure.TrialStartedUtc);
        Assert.Equal(0, organizationsAfterFailure.Total);
        Assert.Equal(_plans.TrialPlan.Id, retried?.PlanId);
        Assert.NotNull(afterRetry?.TrialStartedUtc);
        Assert.Equal(retried?.Id, Assert.Single(afterRetry!.OrganizationIds));
    }

    private Task<Organization> CreateTrialOrganizationAsync(User user)
    {
        var organization = new Organization { Name = "Trial Organization", CreatedByUserId = user.Id };
        _billingManager.StartTrial(organization, user);
        return AddMemberOrganizationAsync(user, organization);
    }

    private async Task<Organization> AddMemberOrganizationAsync(User user, Organization organization)
    {
        organization = await _organizationRepository.AddAsync(organization, o => o.ImmediateConsistency());

        user.OrganizationIds.Add(organization.Id);
        await _userRepository.SaveAsync(user, o => o.ImmediateConsistency());
        return organization;
    }

    private static MultipartFormDataContent CreateProfileImageContent()
    {
        byte[] bytes = new byte[256 * 1024];
        byte[] pngHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        Array.Copy(pngHeader, bytes, pngHeader.Length);
        Assert.True(bytes.Length < ProfileImageStorage.MaxFileSize);

        var fileContent = new ByteArrayContent(bytes);
        fileContent.Headers.ContentType = new("image/png");

        var content = new MultipartFormDataContent();
        content.Add(fileContent, "file", "icon.png");
        return content;
    }
}
