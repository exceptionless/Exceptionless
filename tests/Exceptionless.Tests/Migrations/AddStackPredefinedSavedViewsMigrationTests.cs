using Exceptionless.Core.Billing;
using Exceptionless.Core.Migrations;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Seed;
using Foundatio.Lock;
using Foundatio.Repositories;
using Foundatio.Repositories.Migrations;
using Foundatio.Utility;
using Xunit;
using DataDictionary = Exceptionless.Core.Models.DataDictionary;

namespace Exceptionless.Tests.Migrations;

public sealed class AddStackPredefinedSavedViewsMigrationTests : IntegrationTestsBase
{
    private readonly IOrganizationRepository _organizationRepository;
    private readonly ISavedViewRepository _savedViewRepository;

    public AddStackPredefinedSavedViewsMigrationTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _organizationRepository = GetService<IOrganizationRepository>();
        _savedViewRepository = GetService<ISavedViewRepository>();
    }

    protected override void RegisterServices(IServiceCollection services)
    {
        services.AddTransient<AddStackPredefinedSavedViews>();
        services.AddSingleton<ILock>(EmptyLock.Empty);
        base.RegisterServices(services);
    }

    [Fact]
    public async Task RunAsync_OrganizationWithItsOwnView_AddsTheNewViewsOnceAndKeepsIt()
    {
        // Arrange
        var plans = GetService<BillingPlans>();
        var organization = await _organizationRepository.AddAsync(new Organization
        {
            Name = "Saved views migration",
            PlanId = plans.FreePlan.Id,
            Data = new DataDictionary { [PredefinedSavedViewsDataSeed.PredefinedSavedViewsContentHashDataKey] = "earlier-definitions" }
        }, o => o.ImmediateConsistency());
        var own = await _savedViewRepository.AddAsync(new SavedView
        {
            OrganizationId = organization.Id,
            CreatedByUserId = PredefinedSavedViewsDataSeed.SystemUserId,
            Name = "Our New Errors",
            Slug = "new-errors",
            ViewType = "stacks",
            Version = 1
        }, o => o.ImmediateConsistency());
        var definitions = await PredefinedSavedViewsDataSeed.ReadDefaultSavedViewsAsync(TestCancellationToken);
        await _savedViewRepository.RemoveAllAsync(q => q.Organization(PredefinedSavedViewsDataSeed.SystemOrganizationId), o => o.ImmediateConsistency());
        await _savedViewRepository.AddAsync(PredefinedSavedViewsDataSeed.CreateSavedView(definitions.Single(d => String.Equals(d.Key, "stacks:all", StringComparison.Ordinal))), o => o.ImmediateConsistency());
        var migration = GetService<AddStackPredefinedSavedViews>();
        var migrationLock = GetService<ILock>();
        var context = new MigrationContext(migrationLock, _logger, TestCancellationToken);

        // Act
        await migration.RunAsync(context);
        await migration.RunAsync(context);

        // Assert
        var systemViews = await _savedViewRepository.GetByOrganizationIdAsync(PredefinedSavedViewsDataSeed.SystemOrganizationId, o => o.PageLimit(1000).ImmediateConsistency());
        Assert.Equal(["stacks:all", "stacks:most-frequent-logs", "stacks:new-errors"], systemViews.Documents.Select(v => v.PredefinedKey).Order(StringComparer.Ordinal));
        var views = await _savedViewRepository.GetByViewAsync(organization.Id, "stacks", o => o.PageLimit(1000).ImmediateConsistency());
        Assert.Equal(3, views.Documents.Count);
        Assert.Equal("Our New Errors", views.Documents.Single(v => String.Equals(v.Id, own.Id, StringComparison.Ordinal)).Name);
        var added = views.Documents.Single(v => String.Equals(v.PredefinedKey, "stacks:new-errors", StringComparison.Ordinal));
        Assert.Equal("new-errors-2", added.Slug);
        Assert.Equal(PredefinedSavedViewContentHasher.GetContentHash(added), added.PredefinedContentHash);
    }
}
