using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Seed;
using Exceptionless.Tests.Utility;
using Foundatio.Repositories;
using Xunit;

namespace Exceptionless.Tests.Repositories;

public sealed class SavedViewRepositoryTests : IntegrationTestsBase
{
    private readonly ISavedViewRepository _repository;

    public SavedViewRepositoryTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _repository = GetService<ISavedViewRepository>();
    }

    [Fact]
    public async Task GetSystemPredefinedAsync_AllViewTypes_ReturnsSharedSystemViewsInOrder()
    {
        // Arrange
        await AddSavedViewsAsync();

        // Act
        var savedViews = await _repository.GetSystemPredefinedAsync();

        // Assert
        Assert.Equal(["events-a", "events-b", "stacks-a"], savedViews.Select(v => v.Slug));
    }

    [Fact]
    public async Task GetSystemPredefinedAsync_OneViewType_ReturnsOnlyThatViewType()
    {
        // Arrange
        await AddSavedViewsAsync();

        // Act
        var savedViews = await _repository.GetSystemPredefinedAsync("events");

        // Assert
        Assert.Equal(["events-a", "events-b"], savedViews.Select(v => v.Slug));
    }

    private Task AddSavedViewsAsync()
    {
        return _repository.AddAsync([
            CreateSavedView("stacks", "a"),
            CreateSavedView("events", "b"),
            CreateSavedView("events", "a"),
            CreateSavedView("events", "private") with { UserId = TestConstants.UserId },
            CreateSavedView("events", "other") with { OrganizationId = TestConstants.OrganizationId }
        ], o => o.ImmediateConsistency());
    }

    private static SavedView CreateSavedView(string viewType, string name)
    {
        return new SavedView
        {
            OrganizationId = PredefinedSavedViewsDataSeed.SystemOrganizationId,
            CreatedByUserId = TestConstants.UserId,
            ViewType = viewType,
            Name = name,
            Slug = $"{viewType}-{name}"
        };
    }
}
