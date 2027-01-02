using Exceptionless.Core.Jobs.WorkItemHandlers;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Seed;
using Foundatio.Repositories;
using Foundatio.Repositories.Migrations;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Migrations;

/// <summary>
/// Adds predefined saved views to an installation that already has others. The data seed only updates views it finds, so that
/// a view someone deleted doesn't come back.
/// </summary>
public abstract class AddPredefinedSavedViewsMigration : MigrationBase
{
    private const int PageLimit = 500;
    private readonly IReadOnlyCollection<string> _predefinedKeys;
    private readonly IOrganizationRepository _organizationRepository;
    private readonly ISavedViewRepository _savedViewRepository;

    protected AddPredefinedSavedViewsMigration(
        int version,
        IReadOnlyCollection<string> predefinedKeys,
        IOrganizationRepository organizationRepository,
        ISavedViewRepository savedViewRepository,
        ILoggerFactory loggerFactory) : base(loggerFactory)
    {
        _predefinedKeys = predefinedKeys;
        _organizationRepository = organizationRepository;
        _savedViewRepository = savedViewRepository;

        MigrationType = MigrationType.VersionedAndResumable;
        Version = version;
    }

    public override async Task RunAsync(MigrationContext context)
    {
        var existingResults = await _savedViewRepository.GetByOrganizationIdAsync(
            PredefinedSavedViewsDataSeed.SystemOrganizationId,
            options => options.PageLimit(1000).ImmediateConsistency());

        // A fresh installation has no system definitions yet; the data seed creates the complete
        // set after migrations finish. This migration only upgrades an existing nonempty seed.
        if (existingResults.Total == 0)
            return;

        var allDefinitions = await PredefinedSavedViewsDataSeed.ReadDefaultSavedViewsAsync(context.CancellationToken);
        var definitions = _predefinedKeys.Select(key => allDefinitions.Single(view => IsView(view.Key, key))).ToList();
        foreach (var definition in definitions.Where(definition => !existingResults.Documents.Any(view => IsView(view.PredefinedKey, definition.Key))))
        {
            var savedView = PredefinedSavedViewsDataSeed.CreateSavedView(definition);
            await _savedViewRepository.AddAsync(savedView, options => options.Cache().ImmediateConsistency());
        }

        int organizationsUpdated = 0;
        var organizations = await _organizationRepository.FindAsync(
            query => query.SortAscending(organization => organization.Id),
            options => options.SearchAfterPaging().PageLimit(PageLimit));
        do
        {
            context.CancellationToken.ThrowIfCancellationRequested();

            foreach (var organization in organizations.Documents.Where(PredefinedSavedViewsDataSeed.HasCreatedPredefinedSavedViews))
            {
                if (await AddMissingViewsAsync(organization.Id, definitions))
                    organizationsUpdated++;
            }

            await context.Lock.RenewAsync();
        } while (!context.CancellationToken.IsCancellationRequested && await organizations.NextPageAsync());

        context.CancellationToken.ThrowIfCancellationRequested();
        _logger.LogInformation(
            "Added the predefined saved views {PredefinedKeys} to the system definitions and {OrganizationCount} existing organizations",
            _predefinedKeys,
            organizationsUpdated);
    }

    private async Task<bool> AddMissingViewsAsync(string organizationId, IReadOnlyCollection<PredefinedSavedViewDefinition> definitions)
    {
        bool isUpdated = false;
        foreach (var viewDefinitions in definitions.GroupBy(definition => definition.ViewType))
        {
            var existingViews = await _savedViewRepository.GetByViewAsync(organizationId, viewDefinitions.Key, options => options.PageLimit(1000));
            foreach (var definition in viewDefinitions)
            {
                if (existingViews.Documents.Any(view => view.UserId is null && IsView(view.PredefinedKey, definition.Key)))
                    continue;

                string slug = ForcePredefinedSavedViewsWorkItemHandler.GetUniqueSlug(definition.Slug, existingViews.Documents, null);
                var savedView = PredefinedSavedViewsDataSeed.CreateSavedView(definition, organizationId, PredefinedSavedViewsDataSeed.SystemUserId, slug);
                await _savedViewRepository.AddAsync(savedView, options => options.Cache().ImmediateConsistency());
                isUpdated = true;
            }
        }

        return isUpdated;
    }

    private static bool IsView(string? key, string predefinedKey) => String.Equals(key, predefinedKey, StringComparison.OrdinalIgnoreCase);
}
