using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Billing;
using Exceptionless.Core.Repositories.Queries;
using Foundatio.Repositories;
using Foundatio.Repositories.Models;

namespace Exceptionless.Core.Repositories;

public interface IOrganizationRepository : ISearchableRepository<Organization>
{
    Task<Organization?> GetByInviteTokenAsync(string token);
    Task<Organization?> GetByStripeCustomerIdAsync(string customerId);
    Task<FindResults<Organization>> GetByFilterAsync(AppFilter systemFilter, string? userFilter, string? sort, CommandOptionsDescriptor<Organization>? options = null);
    Task<FindResults<Organization>> GetByCriteriaAsync(string? criteria, CommandOptionsDescriptor<Organization> options, OrganizationSortBy sortBy, bool? paid = null, bool? suspended = null);
    Task<BillingPlanStats> GetBillingPlanStatsAsync();

    /// <summary>
    /// Sets one data key without saving the rest of the organization. A null value removes the key. Keys ignore case.
    /// The passed organization is not updated. Hold the organization lock so overlapping writes can't cache an older version.
    /// </summary>
    Task SetDataAsync(Organization organization, string key, string? value);
    Task<bool> SetDefaultSavedViewAsync(Organization organization, string? savedViewId);
    Task<bool> ClearDefaultSavedViewAsync(Organization organization, IReadOnlyCollection<string> savedViewIds);
}
